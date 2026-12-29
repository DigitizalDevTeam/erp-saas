<?php

namespace App\Http\Controllers;

use App\Models\Branch;
use App\Models\PosArea;
use App\Models\Pos;
use App\Models\PosAuditLog;
use App\Models\PosProduct;
use App\Models\PosShift;
use App\Models\PosTable;
use App\Services\PosActorService;
use App\Services\PosAuditLogService;
use App\Services\RestaurantCartDraftStore;
use Illuminate\Http\JsonResponse;
use Illuminate\Http\Request;

class PosTableController extends Controller
{
    public function index()
    {
        if (\Auth::user()->canManagePos()) {
            $tables = PosTable::where('created_by', \Auth::user()->creatorId())
                ->with(['area', 'branch'])
                ->orderBy('branch_id')
                ->orderBy('area_id')
                ->orderBy('name')
                ->get();
            return view('pos_table.index', compact('tables'));
        }
        return redirect()->back()->with('error', __('Permission denied.'));
    }

    public function create()
    {
        if (\Auth::user()->canManagePos()) {
            $branches = Branch::where('created_by', \Auth::user()->creatorId())
                ->where('is_active', true)
                ->where('pos_type', Branch::POS_TYPE_RESTAURANT)
                ->get()
                ->pluck('name', 'id');
            $areas = [];
            return view('pos_table.create', compact('branches', 'areas'));
        }
        return response()->json(['error' => __('Permission denied.')], 401);
    }

    public function store(Request $request)
    {
        if (\Auth::user()->canManagePos()) {
            $validator = \Validator::make($request->all(), [
                'name' => 'required',
                'area_id' => 'required|exists:pos_areas,id',
                'branch_id' => 'required|exists:branches,id',
            ]);
            if ($validator->fails()) {
                return redirect()->back()->with('error', $validator->getMessageBag()->first());
            }
            $area = PosArea::where('id', $request->area_id)
                ->where('created_by', \Auth::user()->creatorId())
                ->first();
            if (! $area || (int) $area->branch_id !== (int) $request->branch_id) {
                return redirect()->back()->with('error', __('Area must belong to the selected branch.'));
            }
            $table = new PosTable();
            $table->area_id = $request->area_id;
            $table->branch_id = $request->branch_id;
            $table->name = $request->name;
            $table->capacity = (int) ($request->capacity ?? 4);
            $table->status = $request->status ?? PosTable::STATUS_AVAILABLE;
            $table->created_by = \Auth::user()->creatorId();
            $table->save();
            return redirect()->route('pos-table.index')->with('success', __('Table created successfully.'));
        }
        return redirect()->back()->with('error', __('Permission denied.'));
    }

    public function edit(PosTable $pos_table)
    {
        if (\Auth::user()->canManagePos() && $pos_table->created_by == \Auth::user()->creatorId()) {
            $branches = Branch::where('created_by', \Auth::user()->creatorId())
                ->where('is_active', true)
                ->where('pos_type', Branch::POS_TYPE_RESTAURANT)
                ->get()
                ->pluck('name', 'id');
            $areas = PosArea::where('created_by', \Auth::user()->creatorId())
                ->where('branch_id', $pos_table->branch_id)
                ->orderBy('sort_order')
                ->orderBy('name')
                ->get()
                ->pluck('name', 'id');
            return view('pos_table.edit', compact('pos_table', 'branches', 'areas'));
        }
        return response()->json(['error' => __('Permission denied.')], 401);
    }

    public function update(Request $request, PosTable $pos_table)
    {
        if (\Auth::user()->canManagePos() && $pos_table->created_by == \Auth::user()->creatorId()) {
            $validator = \Validator::make($request->all(), [
                'name' => 'required',
                'area_id' => 'required|exists:pos_areas,id',
                'branch_id' => 'required|exists:branches,id',
            ]);
            if ($validator->fails()) {
                return redirect()->back()->with('error', $validator->getMessageBag()->first());
            }
            $area = PosArea::where('id', $request->area_id)
                ->where('created_by', \Auth::user()->creatorId())
                ->first();
            if (! $area || (int) $area->branch_id !== (int) $request->branch_id) {
                return redirect()->back()->with('error', __('Area must belong to the selected branch.'));
            }
            $pos_table->area_id = $request->area_id;
            $pos_table->branch_id = $request->branch_id;
            $pos_table->name = $request->name;
            $pos_table->capacity = (int) ($request->capacity ?? 4);
            $pos_table->status = $request->status ?? $pos_table->status;
            $pos_table->save();
            return redirect()->route('pos-table.index')->with('success', __('Table updated successfully.'));
        }
        return redirect()->back()->with('error', __('Permission denied.'));
    }

    public function destroy(PosTable $pos_table)
    {
        if (\Auth::user()->canManagePos() && $pos_table->created_by == \Auth::user()->creatorId()) {
            if ($pos_table->posSales()->count() > 0) {
                return redirect()->back()->with('error', __('Table has sales history and cannot be deleted.'));
            }
            $pos_table->delete();
            return redirect()->route('pos-table.index')->with('success', __('Table deleted successfully.'));
        }
        return redirect()->back()->with('error', __('Permission denied.'));
    }

    public function getTablesByBranch(Request $request)
    {
        $branchId = $request->branch_id;
        $tables = PosTable::where('created_by', \Auth::user()->creatorId())
            ->when($branchId, fn($q) => $q->where('branch_id', $branchId))
            ->with('area')
            ->orderBy('name')
            ->get()
            ->map(fn($t) => ['id' => $t->id, 'name' => $t->name . ($t->area ? ' (' . $t->area->name . ')' : ''), 'status' => $t->status])
            ->toArray();
        return response()->json($tables);
    }

    public function getTablesByArea(Request $request)
    {
        $areaId = $request->area_id;
        $tables = PosTable::where('created_by', \Auth::user()->creatorId())
            ->when($areaId, fn($q) => $q->where('area_id', $areaId))
            ->orderBy('name')
            ->get()
            ->map(fn($t) => ['id' => $t->id, 'name' => $t->name, 'status' => $t->status])
            ->toArray();
        return response()->json($tables);
    }

    /**
     * Update table status (available / occupied / reserved).
     * Open table (available → occupied) is allowed for any POS user (waiter/cashier/manager). No manager password needed.
     */
    public function updateStatus(Request $request, $id)
    {
        if (!\Auth::user()->canManagePos()) {
            return response()->json(['error' => __('Permission denied.')], 403);
        }
        $table = PosTable::where('id', $id)->where('created_by', \Auth::user()->creatorId())->first();
        if (!$table) {
            return response()->json(['error' => __('Table not found.')], 404);
        }
        $status = $request->input('status');
        if (!in_array($status, [PosTable::STATUS_AVAILABLE, PosTable::STATUS_OCCUPIED, PosTable::STATUS_RESERVED], true)) {
            return response()->json(['error' => __('Invalid status.')], 422);
        }
        $shift = $this->openShiftForTable($request, $table);
        if ($shift instanceof JsonResponse) {
            return $shift;
        }
        $oldStatus = $table->status;
        // Same-day reservation: only a free table can be reserved; time HH:MM.
        $reservedTime = trim((string) $request->input('reserved_time', ''));
        if ($status === PosTable::STATUS_RESERVED) {
            if ($oldStatus === PosTable::STATUS_OCCUPIED) {
                return response()->json(['error' => __('This table is in use and cannot be reserved.')], 422);
            }
            if ($reservedTime !== '' && ! preg_match('/^([01]\d|2[0-3]):[0-5]\d$/', $reservedTime)) {
                return response()->json(['error' => __('Invalid reservation time.')], 422);
            }
        }
        if ($status === PosTable::STATUS_AVAILABLE && $oldStatus !== PosTable::STATUS_AVAILABLE
            && ($blocked = $this->tableReleaseBlockedReason($table))) {
            return response()->json(['error' => $blocked], 422);
        }
        if ($status === PosTable::STATUS_AVAILABLE && $oldStatus !== PosTable::STATUS_AVAILABLE) {
            $this->cancelEmptyOpenOrders($table);
        }
        $table->status = $status;
        if (\Illuminate\Support\Facades\Schema::hasColumn('pos_tables', 'reserved_time')) {
            if ($status === PosTable::STATUS_RESERVED) {
                $table->reserved_time = $reservedTime !== '' ? $reservedTime : null;
                $note = trim((string) $request->input('reservation_note', ''));
                $table->reservation_note = $note !== '' ? mb_substr($note, 0, 255) : null;
            } else {
                $table->reserved_time = null;
                $table->reservation_note = null;
            }
        }
        if ($request->has('guests_count')) {
            $guests = $request->input('guests_count');
            $table->current_guests = ($guests !== null && $guests !== '') ? (int) $guests : null;
        }
        if ($request->has('customer_name')) {
            $table->customer_name = $request->input('customer_name') ? trim($request->input('customer_name')) : null;
        }
        if ($request->has('waiter_user_id')) {
            $waiterUserId = (int) $request->input('waiter_user_id');
            if ($waiterUserId > 0) {
                $creatorId = (int) \Auth::user()->creatorId();
                $waiter = \App\Models\User::where('id', $waiterUserId)
                    ->where(function ($q) use ($creatorId) {
                        $q->where('created_by', $creatorId)->orWhere('id', $creatorId);
                    })
                    ->first();
                if (! $waiter) {
                    return response()->json(['error' => __('Invalid waiter/user.')], 422);
                }
                $table->waiter_user_id = $waiter->id;
            } else {
                $table->waiter_user_id = null;
            }
        } elseif ($oldStatus === PosTable::STATUS_AVAILABLE && $status === PosTable::STATUS_OCCUPIED && ! $table->waiter_user_id) {
            $table->waiter_user_id = PosActorService::posActorId() ?: null;
        }
        if ($status === PosTable::STATUS_AVAILABLE) {
            $table->current_guests = null;
            $table->customer_name = null;
            $table->customer_id = null;
            $table->waiter_user_id = null;
        }
        $table->save();
        $audit = ['table_name' => $table->name, 'shift_id' => $shift->id];
        if ($oldStatus === PosTable::STATUS_AVAILABLE && $status === PosTable::STATUS_OCCUPIED) {
            PosAuditLogService::log(PosAuditLog::ACTION_OPEN_TABLE, 'pos_table', (int) $table->id, __('Table opened'), $audit + ['guests' => $table->current_guests, 'waiter_user_id' => $table->waiter_user_id]);
        } elseif ($status === PosTable::STATUS_OCCUPIED) {
            PosAuditLogService::log(PosAuditLog::ACTION_OPEN_TABLE, 'pos_table', (int) $table->id, __('Table opened'), $audit + ['guests' => $table->current_guests, 'waiter_user_id' => $table->waiter_user_id]);
        } elseif ($status === PosTable::STATUS_AVAILABLE) {
            PosAuditLogService::log(PosAuditLog::ACTION_CLOSE_TABLE, 'pos_table', (int) $table->id, __('Table closed'), $audit);
        } elseif ($status === PosTable::STATUS_RESERVED) {
            PosAuditLogService::log(PosAuditLog::ACTION_OPEN_TABLE, 'pos_table', (int) $table->id, __('Table reserved'), $audit + ['guests' => $table->current_guests, 'waiter_user_id' => $table->waiter_user_id]);
        }
        $table->loadMissing('waiterUser');
        return response()->json([
            'success' => true,
            'status' => $table->status,
            'current_guests' => $table->current_guests,
            'customer_name' => $table->customer_name,
            'waiter_user_id' => $table->waiter_user_id,
            'waiter_name' => $table->waiterUser ? $table->waiterUser->name : null,
        ]);
    }

    /**
     * Phase 4: Close table — set status to available. Only Cashier/Manager (or user with full/manager POS restaurant).
     */
    public function closeTable(Request $request, $id)
    {
        if (! \Auth::user()->canManagePos()) {
            return response()->json(['error' => __('Permission denied.')], 403);
        }
        $actor = PosActorService::restaurantActor();
        if (! $actor) {
            return response()->json(['error' => __('pos.pin_sign_in_required')], 403);
        }
        // Restrict to Cashier/Manager: must have full, manager, or global manage pos
        if (! $actor->can('pos restaurant full') && ! $actor->can('pos restaurant manager') && ! $actor->can('manage pos')) {
            return response()->json(['error' => __('Only Cashier or Manager can close tables.')], 403);
        }
        $table = PosTable::where('id', $id)->where('created_by', $actor->creatorId())->first();
        if (!$table) {
            return response()->json(['error' => __('Table not found.')], 404);
        }
        $shift = $this->openShiftForTable($request, $table);
        if ($shift instanceof JsonResponse) {
            return $shift;
        }
        if ($blocked = $this->tableReleaseBlockedReason($table)) {
            return response()->json(['error' => $blocked], 422);
        }
        $this->cancelEmptyOpenOrders($table);
        $table->status = PosTable::STATUS_AVAILABLE;
        $table->current_guests = null;
        $table->customer_name = null;
        $table->customer_id = null;
        $table->waiter_user_id = null;
        $table->save();
        PosAuditLogService::log(PosAuditLog::ACTION_CLOSE_TABLE, 'pos_table', (int) $table->id, __('Table closed (force)'), ['table_name' => $table->name, 'shift_id' => $shift->id]);
        return response()->json(['success' => true, 'status' => $table->status]);
    }

    /**
     * Hoya Hoya, 2026-12-24: every item on Table 02 was voided and the table
     * closed, but the empty order stayed open, so reopening the table picked
     * it up again with all the voided items. When a table is released, its
     * unpaid orders with no live item left are closed (cancelled_at), the
     * same way a split or transfer closes an emptied order. Stock is not
     * touched: each voided or removed item already settled its own stock.
     *
     * @return int number of orders closed
     */
    private function cancelEmptyOpenOrders(PosTable $table): int
    {
        $creatorId = (int) \Auth::user()->creatorId();
        $empty = Pos::where('table_id', $table->id)
            ->where('created_by', $creatorId)
            ->whereNull('cancelled_at')
            ->whereDoesntHave('posPayments')
            ->whereHas('shift', fn ($q) => $q->where('status', PosShift::STATUS_OPEN))
            ->whereDoesntHave('items', function ($q) {
                $q->whereNull('voided_at')
                    ->whereNull('removed_from_cart_at')
                    ->where(function ($s) {
                        $s->whereNull('status')->orWhere('status', '!=', PosProduct::STATUS_CANCELLED);
                    });
            })
            ->get();
        foreach ($empty as $pos) {
            $pos->cancelled_at = now();
            $pos->save();
        }

        return $empty->count();
    }

    /**
     * A table may only be released when nothing is left to bill on it.
     *
     * Releasing a table with an unpaid check left that check open on a "free"
     * table: the next guests' items were then added to the old bill, because
     * Send to production reuses the open check of the table. Unsent drafts of
     * the table would likewise show up for the next guests.
     */
    private function tableReleaseBlockedReason(PosTable $table): ?string
    {
        $creatorId = (int) \Auth::user()->creatorId();

        $hasUnpaid = Pos::where('table_id', $table->id)
            ->where('created_by', $creatorId)
            ->whereNull('cancelled_at')
            ->whereDoesntHave('posPayments')
            ->whereHas('shift', fn ($q) => $q->where('status', PosShift::STATUS_OPEN))
            ->whereHas('items', function ($q) {
                $q->whereNull('voided_at')
                    ->whereNull('removed_from_cart_at')
                    ->where(function ($s) {
                        $s->whereNull('status')->orWhere('status', '!=', PosProduct::STATUS_CANCELLED);
                    });
            })
            ->exists();
        if ($hasUnpaid) {
            return __('This table still has an unpaid order. Pay or cancel the order before closing the table.');
        }

        if (RestaurantCartDraftStore::available()) {
            $openShiftIds = PosShift::where('created_by', $creatorId)
                ->where('branch_id', $table->branch_id)
                ->where('status', PosShift::STATUS_OPEN)
                ->pluck('id')
                ->map(fn ($id) => $table->id . '_' . $id)
                ->all();
            if ($openShiftIds !== [] && \DB::table(RestaurantCartDraftStore::TABLE)
                ->where('created_by', $creatorId)
                ->whereIn('cart_key', $openShiftIds)
                ->exists()) {
                return __('This table still has items that were not sent. Send or remove them before closing the table.');
            }
        }

        return null;
    }

    /**
     * Table open and close must belong to an open shift for the same branch.
     */
    private function openShiftForTable(Request $request, PosTable $table): PosShift|JsonResponse
    {
        $shiftId = (int) $request->input('shift_id');
        if ($shiftId <= 0) {
            return response()->json(['error' => __('pos.open_shift_required_to_open_table')], 422);
        }

        // The person's own shift first: the screen may still hold the shift
        // of another waiter's table that was looked at before.
        $own = app(\App\Services\PosPaymentShiftService::class)->ownOpenShift((int) $table->branch_id);
        if ($own) {
            return $own;
        }

        $shift = PosShift::query()
            ->where('id', $shiftId)
            ->where('created_by', \Auth::user()->creatorId())
            ->where('status', PosShift::STATUS_OPEN)
            ->first();

        if (! $shift || (int) $shift->branch_id !== (int) $table->branch_id) {
            return response()->json(['error' => __('pos.open_shift_required_to_open_table')], 422);
        }

        return $shift;
    }
}
