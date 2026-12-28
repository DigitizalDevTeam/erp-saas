<?php

namespace App\Http\Controllers;

use App\Models\Customer;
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
        });

        return view('pos.walk_in_credits', [
            'rows' => $rows,
            'customers' => $customers,
            'totalDue' => $rows->sum('due'),
        ]);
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