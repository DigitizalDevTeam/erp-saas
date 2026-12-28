<?php

namespace App\Http\Controllers;

use App\Models\Bill;
use App\Models\DebitNote;
use App\Models\Utility;
use App\Models\Vender;
use Illuminate\Http\Request;
use Illuminate\Support\Facades\Auth;
use Illuminate\Support\Facades\DB;

/**
 * Client point 8b (28 Dec): supplier statement, the mirror of the customer
 * statement. Bills (not drafts, not voided) and debit notes raise what we
 * owe; payments and credit notes lower it, as in Bill::getDue().
 */
class SupplierStatementController extends Controller
{
    public static function allowed(): bool
    {
        $u = Auth::user();

        return $u->can('manage bill') || $u->can('manage vender');
    }

    public function index(Request $request)
    {
        if (! self::allowed()) {
            return redirect()->back()->with('error', __('Permission denied.'));
        }
        $creatorId = (int) Auth::user()->creatorId();
        $vendors = Vender::where('created_by', $creatorId)->orderBy('name')->pluck('name', 'id');
        $vendorId = (int) $request->get('supplier', 0);
        $from = $request->filled('from') ? $request->get('from') : date('Y-01-01');
        $to = $request->filled('to') ? $request->get('to') : date('Y-m-d');

        $data = [
            'vendors' => $vendors->prepend(__('Select supplier'), ''),
            'vendor' => null, 'from' => $from, 'to' => $to,
            'opening' => 0.0, 'lines' => [], 'bills' => [], 'closing' => 0.0,
            'totals' => ['billed' => 0.0, 'paid' => 0.0], 'settings' => Utility::settings(),
            'print' => $request->boolean('print'),
        ];
        $vendor = $vendorId ? Vender::where('id', $vendorId)->where('created_by', $creatorId)->first() : null;
        if (! $vendor) {
            return view('supplier_statement.index', $data);
        }

        $opening = 0.0;
        $lines = [];
        $totals = ['billed' => 0.0, 'paid' => 0.0];
        $entries = $this->entries($creatorId, (int) $vendor->id);
        foreach ($entries as $e) {
            if ($e['date'] < $from) {
                $opening += $e['billed'] - $e['paid'];
            }
        }
        $balance = $opening;
        foreach ($entries as $e) {
            if ($e['date'] < $from || $e['date'] > $to) {
                continue;
            }
            $balance += $e['billed'] - $e['paid'];
            $totals['billed'] += $e['billed'];
            $totals['paid'] += $e['paid'];
            $lines[] = $e + ['balance' => $balance];
        }

        return view($data['print'] ? 'supplier_statement.print' : 'supplier_statement.index', array_merge($data, [
            'vendor' => $vendor,
            'opening' => $opening,
            'lines' => $lines,
            'closing' => $balance,
            'totals' => $totals,
            'bills' => $this->billsWithPayments($creatorId, (int) $vendor->id, $from, $to),
        ]));
    }

    /** Every movement with the supplier, oldest first: billed = we owe more, paid = we owe less. */
    public function entries(int $creatorId, int $vendorId): array
    {
        $entries = [];
        $bills = $this->vendorBills($creatorId, $vendorId)->get();
        $user = Auth::user();
        foreach ($bills as $bill) {
            $entries[] = [
                'date' => (string) $bill->bill_date, 'sort' => 1, 'type' => 'bill',
                'number' => $user->billNumberFormat($bill->bill_id),
                'detail' => trim(($bill->supplier_invoice_number ? __('Supplier invoice').' '.$bill->supplier_invoice_number.' · ' : '').__('Due').' '.$user->dateFormat($bill->due_date)),
                'billed' => round((float) $bill->getTotal(), 2), 'paid' => 0.0, 'bill_id' => $bill->id,
            ];
        }
        $billIds = $bills->pluck('id')->all();
        $numbers = $bills->mapWithKeys(fn ($b) => [$b->id => $user->billNumberFormat($b->bill_id)]);
        foreach ($this->payments($billIds) as $p) {
            $entries[] = [
                'date' => (string) $p->date, 'sort' => 2, 'type' => 'payment',
                'number' => __('Payment').' #'.$p->id,
                'detail' => trim(__('Bill').' '.($numbers[$p->bill_id] ?? '').($p->reference ? ' · '.$p->reference : '')),
                'billed' => 0.0, 'paid' => round((float) $p->amount, 2), 'bill_id' => (int) $p->bill_id,
            ];
        }
        if ($billIds !== []) {
            foreach (DebitNote::whereIn('bill', $billIds)->get() as $note) {
                $isCredit = (int) $note->is_credit === 1;
                $entries[] = [
                    'date' => (string) $note->date, 'sort' => 3, 'type' => $isCredit ? 'credit_note' : 'debit_note',
                    'number' => ($isCredit ? __('Credit Note') : __('Debit Note')).' #'.$note->id,
                    'detail' => trim((string) $note->description) ?: (__('Bill').' '.($numbers[$note->bill] ?? '')),
                    'billed' => $isCredit ? 0.0 : round((float) $note->amount, 2),
                    'paid' => $isCredit ? round((float) $note->amount, 2) : 0.0,
                    'bill_id' => (int) $note->bill,
                ];
            }
        }
        usort($entries, fn ($a, $b) => [$a['date'], $a['sort']] <=> [$b['date'], $b['sort']]);

        return $entries;
    }

    private function billsWithPayments(int $creatorId, int $vendorId, string $from, string $to): array
    {
        $user = Auth::user();
        $bills = $this->vendorBills($creatorId, $vendorId)->whereBetween('bill_date', [$from, $to])->get();
        $payments = collect($this->payments($bills->pluck('id')->all()))->groupBy('bill_id');

        return $bills->map(function ($bill) use ($payments, $user) {
            $paid = collect($payments->get($bill->id, []));

            return [
                'id' => $bill->id, 'number' => $user->billNumberFormat($bill->bill_id), 'date' => $bill->bill_date, 'due' => $bill->due_date,
                'status' => (int) $bill->status,
                'total' => round((float) $bill->getTotal(), 2),
                'payments' => $paid->map(fn ($p) => ['id' => (int) $p->id, 'date' => $p->date, 'amount' => (float) $p->amount])->values()->all(),
                'balance' => round((float) $bill->getDue(), 2),
            ];
        })->all();
    }

    private function vendorBills(int $creatorId, int $vendorId)
    {
        return Bill::where('created_by', $creatorId)->where('vender_id', $vendorId)
            ->whereNull('voided_at')->where('status', '!=', 0)
            ->orderBy('bill_date')->orderBy('id');
    }

    private function payments(array $billIds): array
    {
        if ($billIds === []) {
            return [];
        }

        return DB::table('bill_payments')->whereIn('bill_id', $billIds)
            ->orderBy('date')->orderBy('id')->get(['id', 'bill_id', 'date', 'amount', 'reference'])->all();
    }
}