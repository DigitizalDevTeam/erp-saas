<?php

namespace App\Services\PosSync;

use App\Http\Controllers\PosController;
use App\Models\Pos;
use App\Models\PosHub;
use App\Models\PosPayment;
use App\Models\User;
use Illuminate\Http\Request;
use Illuminate\Support\Facades\Auth;
use Illuminate\Support\Facades\DB;

/**
 * Applies a sale made at a LAN till (event sale.completed) through the same code as the web POS
 * (PosController::processOneSale), so stock, the invoice, journal entries, cash/bank balances,
 * customer balances and every report update exactly as for a web sale — under the sale's real date.
 */
class PosSyncSaleApplier
{
    private const METHODS = [
        'cash' => PosPayment::METHOD_CASH,
        'card' => PosPayment::METHOD_CARD,
        'mpesa' => PosPayment::METHOD_MPESA,
        'bank_transfer' => PosPayment::METHOD_BANK_TRANSFER,
        'credit' => PosPayment::METHOD_CREDIT,
    ];

    /**
     * @return int the pos.id of the sale (new, or the one already applied for this client_order_id)
     *
     * @throws PosSyncRejected when the sale can't be applied (the Hub keeps it in quarantine)
     */
    public function apply(PosHub $hub, array $p): int
    {
        $companyId = (int) $hub->created_by;
        $clientOrderId = (string) ($p['client_order_id'] ?? '');
        if ($clientOrderId === '' || empty($p['lines'])) {
            throw new PosSyncRejected('The sale has no id or no lines.');
        }

        // Applied before (second guard after the inbox event id).
        if ($existing = Pos::where('created_by', $companyId)->where('client_order_id', $clientOrderId)->value('id')) {
            return (int) $existing;
        }

        $branchId = (int) ($p['branch_id'] ?? 0);
        if ($branchId <= 0 || ! in_array($branchId, $hub->branchIds(), true)) {
            throw new PosSyncRejected('The sale\'s branch is not one of this server\'s branches.');
        }

        $warehouseId = (int) ($p['warehouse_id'] ?? 0);
        if ($warehouseId <= 0 || ! DB::table('warehouses')->where('id', $warehouseId)->where('created_by', $companyId)->exists()) {
            throw new PosSyncRejected('The sale\'s warehouse is not in ERP SaaS.');
        }

        // Act as the cashier who made the sale (falls back to the company owner).
        $owner = User::find($companyId);
        $cashier = ! empty($p['user_id'])
            ? User::where('id', (int) $p['user_id'])->where(fn ($q) => $q->where('created_by', $companyId)->orWhere('id', $companyId))->first()
            : null;
        $actor = $cashier ?? $owner;
        if (! $actor) {
            throw new PosSyncRejected('The company owner was not found.');
        }

        $cart = [];
        foreach ($p['lines'] as $line) {
            $productId = (int) ($line['product_id'] ?? 0);
            if ($productId <= 0 || ! DB::table('product_services')->where('id', $productId)->where('created_by', $companyId)->exists()) {
                throw new PosSyncRejected('A product of the sale is not in ERP SaaS ('.($line['description'] ?? $productId).').');
            }

            $cart[] = [
                'id' => $productId,
                'product_variant_id' => $line['variant_id'] ?? null,
                'quantity' => (float) $line['qty'],
                'price' => (float) $line['unit_price'],
                'price_type' => ! empty($line['price_includes_tax']) ? 'inclusive' : 'exclusive',
                'tax' => (float) ($line['tax_rate'] ?? 0),
                'subtotal' => (float) $line['total'], // what the customer paid for the line, tax included
                'description' => $line['description'] ?? null,
                'negative_stock_authorized_by' => null,
            ];
        }

        $payments = [];
        foreach ($p['payments'] ?? [] as $payment) {
            $method = self::METHODS[$payment['method'] ?? ''] ?? null;
            if ($method === null) {
                throw new PosSyncRejected('Unknown payment method: '.($payment['method'] ?? '?'));
            }
            $payments[] = [
                'payment_method' => $method,
                'amount' => (float) $payment['amount'],
                'transaction_id' => $payment['reference'] ?? null,
                'customer_id' => $method === PosPayment::METHOD_CREDIT ? ($p['customer_id'] ?? null) : null,
                'credit_terms' => $p['credit_terms'] ?? null,
            ];
        }

        $request = new Request([
            'cart' => $cart,
            'document_type' => $p['document_type'] ?? Pos::DOCUMENT_TYPE_CASH_SALE,
            'payment_method' => count($payments) === 1 ? $payments[0]['payment_method'] : PosPayment::METHOD_MIXED,
            'payments' => $payments,
            'discount' => (float) ($p['discount'] ?? 0),
            'tip' => (float) ($p['tip'] ?? 0),
            'notes' => $p['note'] ?? null,
            'date' => $p['business_date'],
            'branch_id' => $branchId,
            'client_order_id' => $clientOrderId,
            'pos_order_type' => $p['order_type'] ?? null,
            'credit_terms' => $p['credit_terms'] ?? null,
        ]);
        $request->attributes->set('pos_sync', [
            'hub_id' => $hub->id,
            'date' => $p['business_date'],
            // Sent in UTC; stored like every other timestamp here (app timezone).
            'sold_at' => ! empty($p['sold_at'])
                ? \Carbon\Carbon::parse($p['sold_at'])->setTimezone(config('app.timezone'))->format('Y-m-d H:i:s')
                : null,
            'customer_id' => $p['customer_id'] ?? null,
            'warehouse_id' => $warehouseId,
            'document_no' => $p['document_no'] ?? null,
            'user_id' => $cashier?->id,
        ]);
        $request->setUserResolver(fn () => $actor);

        $previousUser = Auth::user();
        $previousRequest = app('request');
        Auth::setUser($actor);
        app()->instance('request', $request);
        try {
            $response = app(PosController::class)->applySyncedSale($request);
        } finally {
            app()->instance('request', $previousRequest);
            $previousUser ? Auth::setUser($previousUser) : Auth::forgetUser();
            session()->forget('pos');
        }

        $data = $response->getData(true);
        if ((int) ($data['code'] ?? 0) !== 200) {
            throw new PosSyncRejected((string) ($data['error'] ?? $data['success'] ?? 'The sale was refused.'));
        }

        $posId = Pos::where('created_by', $companyId)->where('client_order_id', $clientOrderId)->value('id');
        if (! $posId) {
            throw new PosSyncRejected('The sale was not saved.');
        }

        return (int) $posId;
    }
}
