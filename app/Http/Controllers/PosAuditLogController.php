<?php

namespace App\Http\Controllers;

use App\Models\PosAuditLog;
use Illuminate\Http\Request;

/**
 * Phase 4: View POS audit log (managers).
 */
class PosAuditLogController extends Controller
{
    public function index(Request $request)
    {
        if (!\Auth::user()->canManagePos()) {
            return redirect()->route('dashboard')->with('error', __('Permission denied.'));
        }
        if (!\Auth::user()->can('pos restaurant manager') && !\Auth::user()->can('pos restaurant full') && !\Auth::user()->can('manage pos')) {
            return redirect()->route('dashboard')->with('error', __('Permission denied.'));
        }

        $query = PosAuditLog::where('created_by', \Auth::user()->creatorId())
            ->with('user')
            ->orderBy('created_at', 'desc');

        if ($request->filled('action')) {
            $query->where('action', $request->action);
        }
        if ($request->filled('date_from')) {
            $query->whereDate('created_at', '>=', $request->date_from);
        }
        if ($request->filled('date_to')) {
            $query->whereDate('created_at', '<=', $request->date_to);
        }

        $logs = $query->paginate(50);
        // Approver names: voids/deletes store approved_by_name; negative
        // stock sales store the authorizing user's id.
        $approverIds = collect($logs->items())
            ->map(fn ($l) => is_array($l->meta) ? ($l->meta['authorized_by'] ?? null) : null)
            ->filter()->unique()->values()->all();
        $approverNames = $approverIds
            ? \App\Models\User::whereIn('id', $approverIds)->pluck('name', 'id')->all()
            : [];
        $context = $this->tableAndBillContext($logs->items());

        return view('pos_audit_log.index', compact('logs', 'approverNames', 'context'));
    }

    /**
     * Table(s) and bill for each log row: table moves show "23 → 28", the
     * bill links to the sale. Built from the log's subject and meta with
     * one query per kind for the whole page.
     *
     * @return array<int, array{tables: string, bill: ?array{label: string, url: string}}>
     */
    private function tableAndBillContext(array $logs): array
    {
        $creator = \Auth::user()->creatorId();
        $metaOf = fn ($l) => is_array($l->meta) ? $l->meta : [];
        $tableIds = [];
        $posIds = [];
        $lineIds = [];
        foreach ($logs as $l) {
            $m = $metaOf($l);
            foreach (['table_id', 'source_table_id', 'target_table_id'] as $k) {
                if (! empty($m[$k]) && is_numeric($m[$k])) {
                    $tableIds[] = (int) $m[$k];
                }
            }
            foreach (['table_ids', 'source_table_ids'] as $k) {
                if (! empty($m[$k]) && is_array($m[$k])) {
                    foreach ($m[$k] as $t) {
                        $tableIds[] = (int) $t;
                    }
                }
            }
            if ($l->subject_type === 'pos_table' && $l->subject_id) {
                $tableIds[] = (int) $l->subject_id;
            } elseif ($l->subject_type === 'pos' && $l->subject_id) {
                $posIds[] = (int) $l->subject_id;
            } elseif ($l->subject_type === 'pos_product' && $l->subject_id) {
                $lineIds[] = (int) $l->subject_id;
            }
            if (! empty($m['pos_id']) && is_numeric($m['pos_id'])) {
                $posIds[] = (int) $m['pos_id'];
            }
        }

        $lineToPos = $lineIds
            ? \App\Models\PosProduct::whereIn('id', array_unique($lineIds))->pluck('pos_id', 'id')->all()
            : [];
        $posIds = array_values(array_unique(array_merge($posIds, array_map('intval', array_values($lineToPos)))));
        $posRows = $posIds
            ? \App\Models\Pos::where('created_by', $creator)->whereIn('id', $posIds)->get(['id', 'pos_id', 'document_type', 'table_id'])->keyBy('id')
            : collect();
        foreach ($posRows as $p) {
            if ($p->table_id) {
                $tableIds[] = (int) $p->table_id;
            }
        }
        $tableNames = $tableIds
            ? \App\Models\PosTable::where('created_by', $creator)->whereIn('id', array_unique($tableIds))->pluck('name', 'id')->all()
            : [];
        $name = fn ($id) => (string) ($tableNames[(int) $id] ?? ('#' . (int) $id));
        $names = fn (array $ids) => implode(', ', array_map($name, $ids));

        $user = \Auth::user();
        $out = [];
        foreach ($logs as $l) {
            $m = $metaOf($l);
            $tables = '';
            if (! empty($m['source_table_id']) && ! empty($m['target_table_id'])) {
                $tables = $name($m['source_table_id']) . ' → ' . $name($m['target_table_id']);
            } elseif (! empty($m['source_table_ids']) && is_array($m['source_table_ids']) && ! empty($m['target_table_id'])) {
                $tables = $names($m['source_table_ids']) . ' → ' . $name($m['target_table_id']);
            } elseif (! empty($m['table_ids']) && is_array($m['table_ids'])) {
                $tables = $names($m['table_ids']);
            } elseif (! empty($m['table_id'])) {
                $tables = $name($m['table_id']);
            } elseif ($l->subject_type === 'pos_table' && $l->subject_id) {
                $tables = $name($l->subject_id);
            } elseif (! empty($m['table_name'])) {
                $tables = (string) $m['table_name'];
            }

            $pid = match ($l->subject_type) {
                'pos' => (int) $l->subject_id,
                'pos_product' => (int) ($lineToPos[$l->subject_id] ?? 0),
                default => (int) ($m['pos_id'] ?? 0),
            };
            $bill = null;
            if ($pid && isset($posRows[$pid])) {
                $p = $posRows[$pid];
                if ($tables === '' && $p->table_id) {
                    $tables = $name($p->table_id);
                }
                $bill = [
                    'label' => $user->posNumberFormat($p->pos_id, $p->document_type),
                    'url' => route('pos.show', \Illuminate\Support\Facades\Crypt::encrypt($p->id)),
                ];
            }
            $out[$l->id] = ['tables' => $tables, 'bill' => $bill];
        }

        return $out;
    }
}
