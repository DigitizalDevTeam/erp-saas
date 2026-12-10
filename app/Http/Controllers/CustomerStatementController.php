<?php

namespace App\Http\Controllers;

use App\Models\CreditNote;
use App\Models\Customer;
use App\Models\Invoice;
use App\Models\Utility;
use Illuminate\Http\Request;
use Illuminate\Support\Facades\Auth;
use Illuminate\Support\Facades\DB;

/**
 * Customer statement: a customer's invoices against their receipts for a period.
 *  - running statement: opening balance, invoices (debit), receipts and credit notes (credit), debit notes (debit),
 *    in date order with the running balance — invoice numbers and receipt numbers are separate series;
 *  - invoices vs receipts: each invoice with the receipts paid against it and what is still owed.
 * Internal consumption invoices and voided invoices / receipts are left out.
 */
class CustomerStatementController extends Controller
{
    public function index(Request $request)
    {
        if (! Auth::user()->can('manage invoice') && ! Auth::user()->can('manage customer')) {
            return redirect()->back()->with('error', __('Permission denied.'));
        }

        $creatorId = Auth::user()->creatorId();
        $customers = Customer::where('created_by', $creatorId)->orderBy('name')->pluck('name', 'id');
        $customerId = (int) $request->get('customer', 0);
        $from = $request->filled('from') ? $request->get('from') : date('Y-01-01');
        $to = $request->filled('to') ? $request->get('to') : date('Y-m-d');

        $data = [
            'customers' => $customers->prepend(__('Select customer'), ''),
            'customer' => null, 'from' => $from, 'to' => $to,
            'opening' => 0.0, 'lines' => [], 'invoices' => [], 'closing' => 0.0,
            'totals' => ['debit' => 0.0, 'credit' => 0.0], 'settings' => Utility::settings(),
            'print' => $request->boolean('print'),
        ];

        $customer = $customerId ? Customer::where('id', $customerId)->where('created_by', $creatorId)->first() : null;
        if (! $customer) {
            return view('customer_statement.index', $data);
        }

        $entries = $this->entries($creatorId, (int) $customer->id);
        $opening = 0.0;
        $lines = [];
        $balance = 0.0;
        foreach ($entries as $e) {
            if ($e['date'] < $from) {
                $opening += $e['debit'] - $e['credit'];
            }
        }
        $balance = $opening;
        $totals = ['debit' => 0.0, 'credit' => 0.0];
        foreach ($entries as $e) {
            if ($e['date'] < $from || $e['date'] > $to) {
                continue;
            }
            $balance += $e['debit'] - $e['credit'];
            $totals['debit'] += $e['debit'];
            $totals['credit'] += $e['credit'];
            $lines[] = $e + ['balance' => $balance];
        }

        return view($data['print'] ? 'customer_statement.print' : 'customer_statement.index', array_merge($data, [
            'customer' => $customer,
            'opening' => $opening,
            'lines' => $lines,
            'closing' => $balance,
            'totals' => $totals,
            'invoices' => $this->invoicesWithReceipts($creatorId, (int) $customer->id, $from, $to),
        ]));
    }

    /** Every movement of the customer, oldest first. */
    private function entries(int $creatorId, int $customerId): array
    {
        $entries = [];
        $invoices = $this->customerInvoices($creatorId, $customerId)->get();
        foreach ($invoices as $invoice) {
            $entries[] = [
                'date' => (string) $invoice->issue_date, 'sort' => 1, 'type' => 'invoice',
                'number' => $invoice->displayNumber(), 'detail' => __('Due').' '.Auth::user()->dateFormat($invoice->due_date),
                'debit' => round((float) $invoice->getTotal(), 2), 'credit' => 0.0, 'invoice_id' => $invoice->id,
            ];
        }

        $invoiceIds = $invoices->pluck('id')->all();
        foreach ($this->receipts($invoiceIds) as $p) {
            $entries[] = [
                'date' => (string) $p->date, 'sort' => 2, 'type' => 'receipt',
                'number' => $this->receiptNumber($p), 'detail' => __('Invoice').' '.($invoices->firstWhere('id', $p->invoice_id)?->displayNumber() ?? ''),
                'debit' => 0.0, 'credit' => round((float) $p->amount, 2), 'invoice_id' => (int) $p->invoice_id,
            ];
        }

        // Notes of a voided invoice are left out, like the invoice and its
        // voided receipts: voiding a paid invoice issues a credit note as
        // its reversal, and counting only that note put the customer
        // in credit by the whole invoice (e.g. -50.610 instead of 40.000).
        $voidedInvoiceIds = Invoice::where('created_by', $creatorId)->where('customer_id', $customerId)
            ->whereNotNull('voided_at')->pluck('id')->map(fn ($id) => (int) $id)->all();
        foreach (CreditNote::where('created_by', $creatorId)->where('customer', $customerId)->where('status', CreditNote::STATUS_APPROVED)->get() as $note) {
            if (in_array((int) $note->invoice, $voidedInvoiceIds, true)) {
                continue;
            }
            $isDebit = (bool) $note->is_debit;
            $entries[] = [
                'date' => (string) $note->date, 'sort' => 3, 'type' => $isDebit ? 'debit_note' : 'credit_note',
                'number' => ($isDebit ? __('Debit Note') : __('Credit Note')).' #'.$note->id,
                'detail' => trim((string) $note->description) ?: (__('Invoice').' '.($invoices->firstWhere('id', $note->invoice)?->displayNumber() ?? '')),
                'debit' => $isDebit ? round((float) $note->amount, 2) : 0.0,
                'credit' => $isDebit ? 0.0 : round((float) $note->amount, 2),
                'invoice_id' => (int) $note->invoice,
            ];
        }

        usort($entries, fn ($a, $b) => [$a['date'], $a['sort']] <=> [$b['date'], $b['sort']]);

        return $entries;
    }

    /** Invoices issued in the period, each with the receipts paid against it (any date) and what is still owed. */
    private function invoicesWithReceipts(int $creatorId, int $customerId, string $from, string $to): array
    {
        $invoices = $this->customerInvoices($creatorId, $customerId)->whereBetween('issue_date', [$from, $to])->get();
        $receipts = collect($this->receipts($invoices->pluck('id')->all()))->groupBy('invoice_id');
        $notes = CreditNote::where('created_by', $creatorId)->where('customer', $customerId)->where('status', CreditNote::STATUS_APPROVED)
            ->whereIn('invoice', $invoices->pluck('id'))->get()->groupBy('invoice');

        return $invoices->map(function ($invoice) use ($receipts, $notes) {
            $total = round((float) $invoice->getTotal(), 2);
            $paid = collect($receipts->get($invoice->id, []));
            $credited = collect($notes->get($invoice->id, []))->sum(fn ($n) => $n->is_debit ? -(float) $n->amount : (float) $n->amount);
            $settled = round($paid->sum('amount') + $credited, 2);

            return [
                'id' => $invoice->id, 'number' => $invoice->displayNumber(), 'date' => $invoice->issue_date, 'due' => $invoice->due_date,
                'total' => $total,
                'receipts' => $paid->map(fn ($p) => ['id' => (int) $p->id, 'number' => $this->receiptNumber($p), 'date' => $p->date, 'amount' => (float) $p->amount])->values()->all(),
                'credited' => round($credited, 2),
                'balance' => round($total - $settled, 2),
            ];
        })->all();
    }

    private function customerInvoices(int $creatorId, int $customerId)
    {
        return Invoice::with('items')
            ->where('created_by', $creatorId)->where('customer_id', $customerId)
            ->whereNull('voided_at')
            ->where(fn ($q) => $q->whereNull('document_type')->orWhere('document_type', '!=', 'internal_consumption'))
            ->orderBy('issue_date')->orderBy('id');
    }

    private function receipts(array $invoiceIds): array
    {
        if ($invoiceIds === []) {
            return [];
        }

        return DB::table('invoice_payments')->whereIn('invoice_id', $invoiceIds)->whereNull('voided_at')
            ->orderBy('date')->orderBy('id')->get(['id', 'invoice_id', 'date', 'amount', 'description'])->all();
    }

    /** Same numbering as the Receipts list: Treasury receipts keep their number, others RC + payment id. */
    private function receiptNumber(object $payment): string
    {
        $description = (string) ($payment->description ?? '');
        if (str_starts_with($description, 'Treasury receipt')) {
            $number = trim(substr($description, strlen('Treasury receipt')));
            if ($number !== '') {
                return $number;
            }
        }

        return 'RC'.str_pad((string) $payment->id, 6, '0', STR_PAD_LEFT);
    }
}
