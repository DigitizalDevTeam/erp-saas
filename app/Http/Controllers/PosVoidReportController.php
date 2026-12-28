<?php

namespace App\Http\Controllers;

use App\Models\PosAuditLog;
use App\Models\User;
use Illuminate\Http\Request;
use Illuminate\Support\Facades\DB;

/**
 * Danilo point 10 (28 Dec 2026): report of all POS voids.
 * Voided lines plus sent lines that were deleted, with item, qty, value,
 * reason, who did it and who approved it.
 */
class PosVoidReportController extends Controller
{
    public function index(Request $request)
    {
        $user = \Auth::user();
        if (! $user->canManagePos()
            || (! $user->can('pos restaurant manager') && ! $user->can('pos restaurant full') && ! $user->can('manage pos'))) {
            return redirect()->route('dashboard')->with('error', __('Permission denied.'));
        }

        $creatorId = (int) $user->creatorId();
        $from = $request->input('date_from') ?: now()->startOfMonth()->toDateString();
        $to = $request->input('date_to') ?: now()->toDateString();
        $type = (string) $request->input('type', '');
        $userId = (int) $request->input('user_id', 0);

        $happened = 'COALESCE(pp.voided_at, pp.removed_from_cart_at)';
        $query = DB::table('pos_products as pp')
            ->join('pos as p', 'p.id', '=', 'pp.pos_id')
            ->leftJoin('product_services as ps', 'ps.id', '=', 'pp.product_id')
            ->leftJoin('pos_tables as t', 't.id', '=', 'p.table_id')
            ->where('p.created_by', $creatorId)
            ->where(function ($w) {
                $w->whereNotNull('pp.voided_at')
                    ->orWhere(function ($d) {
                        $d->whereNotNull('pp.removed_from_cart_at')->whereNotNull('pp.sent_at');
                    });
            })
            ->whereRaw("DATE($happened) >= ?", [$from])
            ->whereRaw("DATE($happened) <= ?", [$to])
            ->selectRaw("pp.id, pp.quantity, pp.price, pp.void_reason, pp.voided_by, pp.void_approved_by,
                pp.voided_at, pp.removed_from_cart_by, p.id as pos_row_id, p.pos_id as pos_no, p.document_type,
                p.pos_user_id, ps.name as product_name, t.name as table_name, $happened as happened_at");

        if ($type === 'void') {
            $query->whereNotNull('pp.voided_at');
        } elseif ($type === 'deleted') {
            $query->whereNull('pp.voided_at');
        }
        if ($userId > 0) {
            $query->where(function ($w) use ($userId) {
                $w->where('pp.voided_by', $userId)
                    ->orWhere('pp.removed_from_cart_by', $userId)
                    ->orWhere('pp.void_approved_by', $userId);
            });
        }

        $rows = $query->orderByDesc('happened_at')->get();

        // Approver and reason as written in the POS audit log at the time.
        $audit = [];
        if ($rows->isNotEmpty()) {
            PosAuditLog::where('created_by', $creatorId)
                ->whereIn('action', [PosAuditLog::ACTION_VOID_LINE, 'delete_line'])
                ->where('subject_type', 'pos_product')
                ->whereIn('subject_id', $rows->pluck('id')->all())
                ->orderBy('id')
                ->get(['subject_id', 'meta', 'description'])
                ->each(function ($log) use (&$audit) {
                    $meta = is_array($log->meta) ? $log->meta : (json_decode((string) $log->meta, true) ?: []);
                    $audit[(int) $log->subject_id] = [
                        'approved_by_name' => (string) ($meta['approved_by_name'] ?? ''),
                        'description' => (string) $log->description,
                    ];
                });
        }

        $userIds = $rows->pluck('voided_by')
            ->merge($rows->pluck('removed_from_cart_by'))
            ->merge($rows->pluck('void_approved_by'))
            ->merge($rows->pluck('pos_user_id'))
            ->filter()->unique()->values()->all();
        $names = $userIds ? User::whereIn('id', $userIds)->pluck('name', 'id')->all() : [];

        $lines = $rows->map(function ($r) use ($user, $audit, $names) {
            $isVoid = ! empty($r->voided_at);
            $byId = (int) ($isVoid ? $r->voided_by : $r->removed_from_cart_by);
            $approver = $audit[(int) $r->id]['approved_by_name'] ?? '';
            if ($approver === '' && ! empty($r->void_approved_by)) {
                $approver = (string) ($names[(int) $r->void_approved_by] ?? '');
            }
            $qty = (float) $r->quantity;
            $price = (float) $r->price;

            return (object) [
                'date' => $r->happened_at,
                'type' => $isVoid ? 'void' : 'deleted',
                'pos_number' => $user->posNumberFormat($r->pos_no, $r->document_type ?? null),
                'table' => (string) ($r->table_name ?? ''),
                'item' => (string) ($r->product_name ?? '-'),
                'qty' => $qty,
                'price' => $price,
                'value' => round($qty * $price, 2),
                'reason' => $isVoid ? (string) $r->void_reason : '',
                'by' => (string) ($names[$byId] ?? '-'),
                'approved_by' => $approver !== '' ? $approver : (string) ($names[$byId] ?? '-'),
                'waiter' => (string) ($names[(int) $r->pos_user_id] ?? '-'),
            ];
        });

        $totals = [
            'count' => $lines->count(),
            'voids' => $lines->where('type', 'void')->count(),
            'deleted' => $lines->where('type', 'deleted')->count(),
            'qty' => $lines->sum('qty'),
            'value' => round($lines->sum('value'), 2),
        ];

        $users = User::where(function ($w) use ($creatorId) {
            $w->where('created_by', $creatorId)->orWhere('id', $creatorId);
        })->where('type', '!=', 'client')->orderBy('name')->pluck('name', 'id');

        return view('pos.void_report', compact('lines', 'totals', 'users', 'from', 'to', 'type', 'userId'));
    }
}
