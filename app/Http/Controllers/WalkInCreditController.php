<?php

namespace App\Http\Controllers;

use App\Models\BankAccount;
use App\Models\Customer;
use App\Models\InvoicePayment;
use App\Models\Transaction;
use App\Models\Utility;
use App\Services\Accounting\DocumentLedgerService;
use App\Models\Invoice;
use App\Models\Pos;
use App\Services\PosAuditLogService;
use Illuminate\Http\Request;
use Illuminate\Support\Facades\Auth;
use Illuminate\Support\Facades\DB;

/**
 * Client point 5 (28 Dec): POS credit sales saved on walk-in (customer 0)
 * appear on no client statement. This page lists them and moves one to the
 * right client: the sale, its credit payment and its invoice. The debt is
 * worked out from the client's invoices and the ledger is keyed by invoice,
 * so nothing else has to change.
 */
class WalkInCreditController extends Controller
{
    protected function allowed(): bool
    {
        $u = Auth::user();

        return $u->can('manage invoice') || $u->can('manage customer') || $u->can('manage pos')
            || $u->can('pos restaurant manager') || $u->can('pos restaurant full');
    }

    protected function query(int $creatorId)
    {
        return Pos::where('created_by', $creatorId)
            ->where(function ($q) {
                $q->whereNull('customer_id')->orWhere('customer_id', 0);
            })
            ->whereHas('posPayments', function ($q) {
                $q->where('payment_method', 'credit');
            });
    }

    public function index(Request $request)
    {
        if (! $this->allowed()) {
            return redirect()->back()->with('error', __('Permission denied.'));
        }
        $creatorId = (int) Auth::user()->creatorId();
        $sales = $this->query($creatorId)
            ->with(['table', 'posUser', 'invoice', 'posPayments'])
            ->orderByDesc('pos_date')->orderByDesc('id')
            ->get();
        $customers = Customer::where('created_by', $creatorId)->orderBy('name')->pluck('name', 'id');

        $rows = $sales->map(function ($pos) {
            $credit = (float) $pos->posPayments->where('payment_method', 'credit')->sum('amount');
            $due = $pos->invoice ? (float) $pos->invoice->getDue() : $credit;

            return (object) [
                'pos' => $pos,
                'credit' => $credit,
                'due' => $due,
            ];
        })
            // Settled ones (paid in full) leave the list.
            ->filter(fn ($r) => $r->due > 0.004)->values();
        $accounts = BankAccount::where('created_by', $creatorId)->get()
            ->mapWithKeys(fn ($a) => [$a->id => trim($a->bank_name.' '.$a->holder_name)]);

        return view('pos.walk_in_credits', [
            'rows' => $rows,
            'customers' => $customers,
            'accounts' => $accounts,
            'totalDue' => $rows->sum('due'),
        ]);
    }

    /**
     * Danilo (29 Dec): walk-in credit sales that were in fact paid. Receive
     * the payment on the invoice (receipt, bank/cash balance, ledger) so the
     * bill is cleared. One sale with an amount, or several in full.
     */
    public function receive(Request $request)
    {
        if (! $this->allowed() || ! Auth::user()->can('create payment invoice')) {
            return redirect()->back()->with('error', __('Permission denied.'));
        }
        $request->validate([
            'pos_ids' => 'required|array|min:1',
            'pos_ids.*' => 'integer',
            'date' => 'required|date',
            'account_id' => 'required|integer',
            'method' => 'required|in:cash,card,visa,mpesa,transfer',
            'amount' => 'nullable|numeric|min:0.01',
        ]);
        $creatorId = (int) Auth::user()->creatorId();
        $account = BankAccount::where('id', (int) $request->account_id)->where('created_by', $creatorId)->first();
        if (! $account) {
            return redirect()->route('walk-in-credits.index')->with('error', __('Invalid account.'));
        }
        $ids = array_values(array_unique(array_map('intval', $request->pos_ids)));
        $single = count($ids) === 1 && $request->filled('amount');
        $methods = ['cash' => [0, 'Cash'], 'card' => [1, 'Card'], 'visa' => [2, 'Visa'], 'mpesa' => [0, 'M-Pesa'], 'transfer' => [0, 'Transfer']];
        [$methodId, $methodLabel] = $methods[$request->method];
        $date = (string) $request->date;
        $chartId = $account->chart_account_id ? (int) $account->chart_account_id : null;

        $done = DB::transaction(function () use ($ids, $creatorId, $single, $request, $account, $methodId, $methodLabel, $date, $chartId) {
            $done = [];
            $sales = $this->query($creatorId)->whereIn('id', $ids)->with('invoice')->lockForUpdate()->get();
            foreach ($sales as $pos) {
                $invoice = $pos->invoice;
                if (! $invoice || (int) $invoice->created_by !== $creatorId || $invoice->isInternal()) {
                    continue;
                }
                $due = round((float) $invoice->getDue(), 2);
                if ($due <= 0) {
                    continue;
                }
                $amount = $single ? min(round((float) $request->amount, 2), $due) : $due;

                $payment = new InvoicePayment();
                $payment->invoice_id = $invoice->id;
                $payment->date = $date;
                $payment->amount = $amount;
                $payment->account_id = $account->id;
                $payment->payment_method = $methodId;
                $payment->reference = 'POS-'.$pos->pos_id;
                $payment->description = __('Walk-in credit paid').' ('.$methodLabel.')';
                $payment->save();

                $payment->user_id = 0;
                $payment->user_type = 'Customer';
                $payment->type = 'Partial';
                $payment->created_by = Auth::id();
                $payment->payment_id = $payment->id;
                $payment->category = 'Invoice';
                $payment->account = $account->id;
                Transaction::addTransaction($payment);
                Utility::bankAccountBalance($account->id, $amount, 'credit');
                app(DocumentLedgerService::class)->postInvoicePayment($creatorId, (int) $invoice->id, (int) $payment->id, (float) $amount, $date, $chartId);

                $invoice->load('payments');
                $invoice->status = $invoice->getDue() <= 0 ? 4 : 3;
                $invoice->save();
                $done[] = ['pos_id' => $pos->id, 'pos_number' => $pos->pos_id, 'invoice_id' => $invoice->id, 'amount' => $amount, 'payment_id' => $payment->id];
            }

            return $done;
        });

        foreach ($done as $d) {
            PosAuditLogService::log('walk_in_credit_paid', 'pos', (int) $d['pos_id'], __('Walk-in credit paid').': '.$d['amount'].' ('.$methodLabel.')', $d + ['account_id' => $account->id, 'date' => $date]);
        }
        if ($done === []) {
            return redirect()->route('walk-in-credits.index')->with('error', __('Nothing to receive.'));
        }

        return redirect()->route('walk-in-credits.index')->with('success', __('Payment received for :n sale(s), total :total.', [
            'n' => count($done),
            'total' => Auth::user()->priceFormat(array_sum(array_column($done, 'amount'))),
        ]));
    }

    public function assign(Request $request, $posId)
    {
        if (! $this->allowed()) {
            return redirect()->back()->with('error', __('Permission denied.'));
        }
        $creatorId = (int) Auth::user()->creatorId();
        $pos = $this->query($creatorId)->where('id', (int) $posId)->first();
        if (! $pos) {
            return redirect()->route('walk-in-credits.index')->with('error', __('Sale not found.'));
        }
        $customer = Customer::where('id', (int) $request->input('customer_id'))->where('created_by', $creatorId)->first();
        if (! $customer) {
            return redirect()->route('walk-in-credits.index')->with('error', __('Client not found.'));
        }

        $changed = DB::transaction(function () use ($pos, $customer) {
            $pos->customer_id = $customer->id;
            $pos->save();
            $payments = DB::table('pos_payments')->where('pos_id', $pos->id)->where('payment_method', 'credit')
                ->where(function ($q) {
                    $q->whereNull('customer_id')->orWhere('customer_id', 0);
                })
                ->update(['customer_id' => $customer->id]);
            $invoiceIds = Invoice::where('pos_id', $pos->id)->where('created_by', $pos->created_by)
                ->where(function ($q) {
                    $q->whereNull('customer_id')->orWhere('customer_id', 0);
                })
                ->pluck('id')->all();
            if ($invoiceIds !== []) {
                Invoice::whereIn('id', $invoiceIds)->update(['customer_id' => $customer->id]);
                // Payments already taken on the invoice (part paid at the till).
                $paymentIds = DB::table('invoice_payments')->whereIn('invoice_id', $invoiceIds)->pluck('id')->all();
                if ($paymentIds !== []) {
                    DB::table('transactions')->where('category', 'Invoice')->where('user_type', 'Customer')
                        ->whereIn('payment_id', $paymentIds)
                        ->where(function ($q) {
                            $q->whereNull('user_id')->orWhere('user_id', 0);
                        })
                        ->update(['user_id' => $customer->id]);
                }
            }

            return ['payments' => $payments, 'invoice_ids' => $invoiceIds];
        });

        PosAuditLogService::log('assign_client', 'pos', (int) $pos->id, __('Credit sale assigned to :client.', ['client' => $customer->name]), [
            'pos_number' => $pos->pos_id,
            'customer_id' => $customer->id,
            'customer_name' => $customer->name,
            'invoice_ids' => $changed['invoice_ids'],
            'credit_payments' => $changed['payments'],
        ]);

        return redirect()->route('walk-in-credits.index')->with('success', __('Credit sale assigned to :client.', ['client' => $customer->name]));
    }
}