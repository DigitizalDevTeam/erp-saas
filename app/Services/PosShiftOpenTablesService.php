<?php

namespace App\Services;

use App\Models\Pos;
use App\Models\PosProduct;
use App\Models\PosShift;
use App\Models\PosTable;
use App\Models\PosTableAssignment;
use Illuminate\Support\Collection;
use Illuminate\Support\Facades\DB;

/**
 * Open (unpaid) table orders of a POS shift, and moving tables between shifts.
 *
 * Client feedback (Hoya Hoya, 2026-12-15): a shift was closed while three
 * of its tables still had unpaid orders. Closing freed the tables, and the
 * table screen only shows orders of open shifts, so the orders vanished
 * from the screen although they were still saved. Transfer Tables only
 * listed "assigned" tables, so open orders could not be handed over.
 */
class PosShiftOpenTablesService
{
    /**
     * Unpaid, not cancelled table orders of the shift that still have billable lines.
     *
     * @return Collection<int, Pos>
     */
    public function unpaidTableOrders(PosShift $shift): Collection
    {
        return Pos::where('shift_id', $shift->id)
            ->where('created_by', (int) $shift->created_by)
            ->whereNotNull('table_id')
            ->where('table_id', '>', 0)
            ->whereNull('cancelled_at')
            ->whereDoesntHave('posPayments')
            ->whereHas('items', function ($q) {
                $q->whereNull('voided_at')
                    ->whereNull('removed_from_cart_at')
                    ->where(function ($s) {
                        $s->whereNull('status')->orWhere('status', '!=', PosProduct::STATUS_CANCELLED);
                    });
            })
            ->get();
    }

    /**
     * Table ids holding unsent (draft) items for this shift.
     *
     * @return array<int, int>
     */
    public function tablesWithUnsentItems(PosShift $shift): array
    {
        if (! RestaurantCartDraftStore::available()) {
            return [];
        }

        $suffix = '_' . $shift->id;

        return DB::table(RestaurantCartDraftStore::TABLE)
            ->where('created_by', (int) $shift->created_by)
            ->where('cart_key', 'like', '%' . $suffix)
            ->get(['cart_key', 'items'])
            ->map(function ($row) use ($suffix) {
                // An empty draft holds nothing to send: it must not block.
                $items = json_decode((string) $row->items, true);
                if (! is_array($items) || $items === []) {
                    return null;
                }
                $key = (string) $row->cart_key;
                if (substr($key, -strlen($suffix)) !== $suffix) {
                    return null;
                }
                $tableId = substr($key, 0, -strlen($suffix));

                return ctype_digit($tableId) ? (int) $tableId : null;
            })
            ->filter()
            ->unique()
            ->values()
            ->all();
    }

    /**
     * Why the shift cannot be closed yet, or null when it can.
     */
    public function closeBlockedReason(PosShift $shift): ?string
    {
        $tableIds = $this->unpaidTableOrders($shift)->pluck('table_id')
            ->merge($this->tablesWithUnsentItems($shift))
            ->map(fn ($id) => (int) $id)
            ->unique()
            ->values();

        if ($tableIds->isEmpty()) {
            return null;
        }

        $names = PosTable::whereIn('id', $tableIds)->orderBy('name')->pluck('name')->implode(', ');

        return __('This shift still has open tables with unpaid or unsent orders (:tables). Receive payment or use Transfer Tables to hand them to another open shift before closing.', ['tables' => $names]);
    }

    /**
     * Tables this shift can hand over: assigned tables plus tables with an
     * unpaid order on this shift.
     *
     * @return Collection<int, array{id: int, name: string, open_order: bool}>
     */
    public function transferableTables(PosShift $shift): Collection
    {
        $assigned = PosTableAssignment::where('shift_id', $shift->id)
            ->whereNull('unassigned_at')
            ->pluck('table_id')
            ->map(fn ($id) => (int) $id);

        $withOrders = $this->unpaidTableOrders($shift)->pluck('table_id')
            ->merge($this->tablesWithUnsentItems($shift))
            ->map(fn ($id) => (int) $id)
            ->unique();

        $ids = $assigned->merge($withOrders)->unique()->values();
        if ($ids->isEmpty()) {
            return collect();
        }

        return PosTable::whereIn('id', $ids)
            ->where('created_by', (int) $shift->created_by)
            ->orderBy('name')
            ->get(['id', 'name'])
            ->map(fn ($t) => [
                'id' => (int) $t->id,
                'name' => (string) $t->name,
                'open_order' => $withOrders->contains((int) $t->id),
            ])
            ->values();
    }

    /**
     * Move tables from one open shift to another: the assignment, the
     * unpaid orders on those tables and their unsent drafts.
     *
     * @param  array<int, int>  $tableIds
     * @return int number of orders moved
     */
    public function transfer(PosShift $from, PosShift $to, array $tableIds): int
    {
        $tableIds = array_values(array_unique(array_map('intval', $tableIds)));

        // Both shifts holding unsent items for the same table cannot be
        // merged safely (items are keyed by product), and leaving the old
        // draft behind would block the old shift from ever closing.
        $conflicts = array_values(array_intersect($tableIds, $this->tablesWithUnsentItems($from), $this->tablesWithUnsentItems($to)));
        if ($conflicts !== []) {
            $names = PosTable::whereIn('id', $conflicts)->orderBy('name')->pluck('name')->implode(', ');
            throw new \RuntimeException(__('Both waiters have unsent items on table(s) :tables. Send or remove them on one side first, then transfer.', ['tables' => $names]));
        }

        return DB::transaction(function () use ($from, $to, $tableIds) {
            $movedOrders = 0;
            $openOrderIds = $this->unpaidTableOrders($from)->pluck('id', 'id');

            foreach ($tableIds as $tableId) {
                PosTableAssignment::where('shift_id', $from->id)
                    ->where('table_id', $tableId)
                    ->whereNull('unassigned_at')
                    ->update(['unassigned_at' => now()]);

                $exists = PosTableAssignment::where('shift_id', $to->id)
                    ->where('table_id', $tableId)
                    ->whereNull('unassigned_at')
                    ->exists();
                if (! $exists) {
                    $a = new PosTableAssignment();
                    $a->shift_id = $to->id;
                    $a->table_id = $tableId;
                    $a->user_id = $to->user_id;
                    $a->assigned_at = now();
                    $a->created_by = (int) $to->created_by;
                    if (\Illuminate\Support\Facades\Schema::hasColumn('pos_table_assignments', 'via_transfer')) {
                        $a->via_transfer = 1; // released again once the table is paid
                    }
                    $a->save();
                }

                // The unpaid bill follows the table, so the receiving
                // shift can take the payment and it counts in its cash-up.
                $tableOrderIds = Pos::whereIn('id', $openOrderIds->values())
                    ->where('table_id', $tableId)
                    ->pluck('id')
                    ->all();
                $movedOrders += Pos::whereIn('id', $tableOrderIds)
                    ->update(['shift_id' => $to->id]);

                // Danilo point 9: the order and the table now belong to the
                // receiving waiter; the waiter who opened it is kept so both
                // names can be shown ("Opener → Current").
                $newWaiterId = (int) ($to->user_id ?? 0);
                if ($newWaiterId > 0 && $tableOrderIds !== [] && \Illuminate\Support\Facades\Schema::hasColumn('pos', 'opened_by_user_id')) {
                    Pos::whereIn('id', $tableOrderIds)
                        ->whereNull('opened_by_user_id')
                        ->whereNotNull('pos_user_id')
                        ->where('pos_user_id', '!=', $newWaiterId)
                        ->update(['opened_by_user_id' => DB::raw('pos_user_id')]);
                    Pos::whereIn('id', $tableOrderIds)->update(['pos_user_id' => $newWaiterId]);
                }
                if ($newWaiterId > 0) {
                    PosTable::where('id', $tableId)
                        ->where('created_by', (int) $to->created_by)
                        ->update(['waiter_user_id' => $newWaiterId]);
                }

                if (RestaurantCartDraftStore::available()) {
                    $fromKey = $tableId . '_' . $from->id;
                    $toKey = $tableId . '_' . $to->id;
                    $targetHasDraft = DB::table(RestaurantCartDraftStore::TABLE)
                        ->where('created_by', (int) $from->created_by)
                        ->where('cart_key', $toKey)
                        ->exists();
                    if (! $targetHasDraft) {
                        DB::table(RestaurantCartDraftStore::TABLE)
                            ->where('created_by', (int) $from->created_by)
                            ->where('cart_key', $fromKey)
                            ->update(['cart_key' => $toKey]);
                    }
                }
            }

            return $movedOrders;
        });
    }
}
