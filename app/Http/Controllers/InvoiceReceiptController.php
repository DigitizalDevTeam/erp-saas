<?php

namespace App\Http\Controllers;

use App\Models\BankAccount;
use App\Models\Customer;
use App\Models\Invoice;
use App\Models\InvoicePayment;
use App\Models\Utility;
use Illuminate\Http\Request;
use Illuminate\Support\Facades\Auth;
use Illuminate\Support\Facades\DB;

/**
 * Receipts issued: every payment received on an invoice, whatever recorded it (the invoice's Add payment,
 * the POS, a confirmed Treasury receipt, an online payment), with filters, totals and a printable receipt.
 */
class InvoiceReceiptController extends Controller
{
    public const SOURCE_POS = 'pos';
    public const SOURCE_TREASURY = 'treasury';
    public const SOURCE_INVOICE = 'invoice';

    public function index(Request $request)
    {
        if (! Auth::user()->can('manage invoice')) {
            return redirect()->back()->with('error', __('Permission denied.'));
        }

        $creatorId = Auth::user()->creatorId();
        $from = $request->filled('from') ? $request->get('from') : date('Y-m-01');
        $to = $request->filled('to') ? $request->get('to') : date('Y-m-d');

        $query = $this->baseQuery($creatorId)
            ->whereBetween('p.date', [$from, $to])
            ->when($request->filled('customer'), fn ($q) => $q->where('i.customer_id', (int) $request->get('customer')))
            ->when($request->filled('account'), fn ($q) => $q->where('p.account_id', (int) $request->get('account')))
            ->when($request->filled('source'), function ($q) use ($request) {
                match ($request->get('source')) {
                    self::SOURCE_POS => $q->whereNotNull('i.pos_id'),
                    self::SOURCE_TREASURY => $q->whereNull('i.pos_id')->where('p.description', 'like', 'Treasury receipt%'),
                    self::SOURCE_INVOICE => $q->whereNull('i.pos_id')->where(fn ($w) => $w->whereNull('p.description')->orWhere('p.description', 'not like', 'Treasury receipt%')),
                    default => null,
                };
            })
            ->when($request->filled('search'), function ($q) use ($request) {
                $s = trim((string) $request->get('search'));
                $number = (int) preg_replace('/\D/', '', $s);
                $q->where(function ($w) use ($s, $number) {
                    $w->where('p.reference', 'like', "%{$s}%")->orWhere('p.description', 'like', "%{$s}%")->orWhere('c.name', 'like', "%{$s}%");
                    if ($number > 0) {
                        $w->orWhere('p.id', $number)->orWhere('i.invoice_id', $number);
                    }
                });
            })
            ->orderByDesc('p.date')->orderByDesc('p.id');

        $receipts = $query->get()->map(fn ($row) => $this->present($row));
        $active = $receipts->where('voided', false);

        $customers = Customer::where('created_by', $creatorId)->orderBy('name')->pluck('name', 'id')->prepend(__('All customers'), '');
        $accounts = BankAccount::where('created_by', $creatorId)->get()
            ->mapWithKeys(fn ($a) => [$a->id => trim($a->bank_name.' '.$a->holder_name)])->prepend(__('All accounts'), '');
        $sources = [
            '' => __('All sources'),
            self::SOURCE_INVOICE => __('Invoice payment'),
            self::SOURCE_POS => __('POS'),
            self::SOURCE_TREASURY => __('Treasury receipt'),
        ];

        return view('invoice_receipt.index', [
            'receipts' => $receipts,
            'total' => $active->sum('amount'),
            'count' => $active->count(),
            'byAccount' => $active->groupBy('account')->map->sum('amount')->sortDesc(),
            'customers' => $customers,
            'accounts' => $accounts,
            'sources' => $sources,
            'from' => $from,
            'to' => $to,
        ]);
    }

    /** One receipt, ready to print. */
    public function show($id)
    {
        if (! Auth::user()->can('manage invoice')) {
            return redirect()->back()->with('error', __('Permission denied.'));
        }

        $creatorId = Auth::user()->creatorId();
        $row = $this->baseQuery($creatorId)->where('p.id', (int) $id)->first();
        if (! $row) {
            return redirect()->route('invoice-receipts.index')->with('error', __('Receipt not found.'));
        }

        $receipt = $this->present($row);
        $invoice = Invoice::where('id', $row->invoice_row_id)->where('created_by', $creatorId)->first();
        $settings = Utility::settings();

        return view('invoice_receipt.print', [
            'receipt' => $receipt,
            'invoice' => $invoice,
            'invoiceDue' => $invoice ? (float) $invoice->getDue() : 0.0,
            'customer' => $invoice && $invoice->customer_id ? Customer::find($invoice->customer_id) : null,
            'settings' => $settings,
        ]);
    }

    private function baseQuery(int $creatorId)
    {
        return DB::table('invoice_payments as p')
            ->join('invoices as i', 'i.id', '=', 'p.invoice_id')
            ->leftJoin('customers as c', 'c.id', '=', 'i.customer_id')
            ->leftJoin('bank_accounts as b', 'b.id', '=', 'p.account_id')
            ->where('i.created_by', $creatorId)
            ->select([
                'p.id', 'p.date', 'p.amount', 'p.reference', 'p.description', 'p.voided_at', 'p.created_at', 'p.payment_type',
                'i.id as invoice_row_id', 'i.invoice_id as invoice_number', 'i.pos_id', 'i.document_type',
                'c.id as customer_id', 'c.name as customer_name',
                'b.bank_name', 'b.holder_name',
            ]);
    }

    private function present(object $row): array
    {
        $isTreasury = $row->pos_id === null && str_starts_with((string) $row->description, 'Treasury receipt');
        $source = $row->pos_id !== null ? self::SOURCE_POS : ($isTreasury ? self::SOURCE_TREASURY : self::SOURCE_INVOICE);
        $treasuryNumber = $isTreasury ? trim(substr((string) $row->description, strlen('Treasury receipt'))) : '';

        return [
            'id' => (int) $row->id,
            // Treasury receipts keep their own number; every other payment is numbered by its payment id.
            'number' => $treasuryNumber !== '' ? $treasuryNumber : 'RC'.str_pad((string) $row->id, 6, '0', STR_PAD_LEFT),
            'date' => $row->date,
            'amount' => (float) $row->amount,
            'invoice_row_id' => (int) $row->invoice_row_id,
            'invoice_number' => Auth::user()->invoiceNumberFormat($row->invoice_number),
            'customer' => $row->customer_name ?: __('Walk-in Customer'),
            'account' => trim(($row->bank_name ?? '').' '.($row->holder_name ?? '')) ?: '—',
            'reference' => $row->reference,
            'source' => $source,
            'voided' => $row->voided_at !== null,
        ];
    }
}
