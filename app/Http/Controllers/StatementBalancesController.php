<?php

namespace App\Http\Controllers;

use App\Models\Customer;
use App\Models\Pos;
use App\Models\Vender;
use Illuminate\Http\Request;
use Illuminate\Support\Facades\Auth;

/**
 * Client point 8c (28 Dec): one page with every client (what they owe us)
 * and every supplier (what we owe), from the same movements as the two
 * statements, up to a date.
 */
class StatementBalancesController extends Controller
{
    public function index(Request $request)
    {
        $u = Auth::user();
        $canClients = $u->can('manage invoice') || $u->can('manage customer');
        $canSuppliers = SupplierStatementController::allowed();
        if (! $canClients && ! $canSuppliers) {
            return redirect()->back()->with('error', __('Permission denied.'));
        }
        $creatorId = (int) $u->creatorId();
        $to = $request->filled('to') ? $request->get('to') : date('Y-m-d');
        $showAll = $request->boolean('all');

        $sum = function (array $entries, string $in, string $out) use ($to): array {
            $a = 0.0;
            $b = 0.0;
            $n = 0;
            foreach ($entries as $e) {
                if ($e['date'] > $to) {
                    continue;
                }
                $a += $e[$in];
                $b += $e[$out];
                $n++;
            }

            return [round($a, 2), round($b, 2), round($a - $b, 2), $n];
        };

        $clients = collect();
        $walkIn = ['count' => 0, 'due' => 0.0];
        if ($canClients) {
            $cs = app(CustomerStatementController::class);
            foreach (Customer::where('created_by', $creatorId)->orderBy('name')->get(['id', 'name']) as $c) {
                [$in, $out, $bal, $n] = $sum($cs->entries($creatorId, (int) $c->id), 'debit', 'credit');
                if ($n === 0 || (! $showAll && abs($bal) < 0.005)) {
                    continue;
                }
                $clients->push((object) ['id' => $c->id, 'name' => $c->name, 'in' => $in, 'out' => $out, 'balance' => $bal]);
            }
            $walkInSales = Pos::where('created_by', $creatorId)
                ->where(fn ($q) => $q->whereNull('customer_id')->orWhere('customer_id', 0))
                ->whereHas('posPayments', fn ($q) => $q->where('payment_method', 'credit'))
                ->whereDate('pos_date', '<=', $to)
                ->with('invoice')->get()
                // Paid ones ("Receive payment" on the walk-in list) are settled: leave them out.
                ->filter(fn ($p) => ! $p->invoice || (float) $p->invoice->getDue() > 0.004);
            $walkIn = ['count' => $walkInSales->count(), 'due' => round($walkInSales->sum(fn ($p) => $p->invoice ? (float) $p->invoice->getDue() : 0), 2)];
        }

        $suppliers = collect();
        if ($canSuppliers) {
            $ss = app(SupplierStatementController::class);
            foreach (Vender::where('created_by', $creatorId)->orderBy('name')->get(['id', 'name']) as $v) {
                [$in, $out, $bal, $n] = $sum($ss->entries($creatorId, (int) $v->id), 'billed', 'paid');
                if ($n === 0 || (! $showAll && abs($bal) < 0.005)) {
                    continue;
                }
                $suppliers->push((object) ['id' => $v->id, 'name' => $v->name, 'in' => $in, 'out' => $out, 'balance' => $bal]);
            }
        }

        $toReceive = round($clients->sum('balance') + $walkIn['due'], 2);
        $toPay = round($suppliers->sum('balance'), 2);

        return view('statement_balances.index', compact('clients', 'suppliers', 'walkIn', 'toReceive', 'toPay', 'to', 'showAll', 'canClients', 'canSuppliers'));
    }
}