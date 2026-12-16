<?php

namespace App\Services;

use App\Models\Pos;
use App\Models\PosShift;
use App\Models\PosTableAssignment;
use App\Models\User;
use Illuminate\Support\Facades\Auth;
use Illuminate\Support\Facades\Schema;

/**
 * Which shift a restaurant sale belongs to.
 *
 * Client rule (Hoya Hoya, 2026-12-16): the money counts on the shift of the
 * person who receives it, not on the shift that opened the table. Table 07
 * (7,175) had been handed to Jorge but was paid to Elca and counted as his
 * sale, while his own 560 sale was opened on her shift.
 */
class PosPaymentShiftService
{
    /** The open shift of the person signed in on the POS, on this branch. */
    public function ownOpenShift(?int $branchId): ?PosShift
    {
        if (! Auth::check()) {
            return null;
        }

        return PosShift::where('created_by', Auth::user()->creatorId())
            ->where('user_id', PosActorService::posActorId())
            ->where('status', PosShift::STATUS_OPEN)
            ->when((int) $branchId > 0, fn ($q) => $q->where('branch_id', (int) $branchId))
            ->orderByDesc('opened_at')
            ->orderByDesc('id')
            ->first();
    }

    /**
     * Shift for a table/order that has nothing saved yet: the actor's own.
     * Unsent items already waiting on the requested shift keep it, so they
     * stay on the screen (sending or paying them moves the order anyway).
     */
    public function shiftForNewOrder(int $requestedShiftId, ?int $branchId, string $cartPrefix): int
    {
        if ($requestedShiftId > 0) {
            $carts = session()->get('pos_restaurant_cart', []);
            if (is_array($carts) && ! empty($carts[$cartPrefix . '_' . $requestedShiftId])) {
                return $requestedShiftId;
            }
        }

        $own = $this->ownOpenShift($branchId);

        return $own ? (int) $own->id : $requestedShiftId;
    }

    /** Restaurant sale = it has a table or a restaurant order type. */
    public static function isRestaurantSale(int $tableId, ?string $orderType): bool
    {
        return $tableId > 0 || in_array((string) $orderType, [
            Pos::ORDER_TYPE_DINE_IN,
            Pos::ORDER_TYPE_DELIVERY,
            Pos::ORDER_TYPE_TAKEAWAY,
        ], true);
    }

    public static function shiftRequiredMessage(): string
    {
        return __('Open your own shift before receiving a payment: the money is counted on the shift of the person who receives it.');
    }

    /** Move a just-paid order to the shift of the person who received the money. */
    public function moveToReceiver(Pos $pos, PosShift $receiverShift): void
    {
        $from = (int) $pos->shift_id;
        if ($from === (int) $receiverShift->id) {
            return;
        }

        $pos->shift_id = $receiverShift->id;
        $pos->save();

        PosAuditLogService::log('payment_shift', 'pos', (int) $pos->id, __('Payment counted on the receiver\'s shift'), [
            'from_shift_id' => $from ?: null,
            'to_shift_id' => (int) $receiverShift->id,
            'received_by' => PosActorService::posActorId(),
            'table_id' => $pos->table_id,
        ]);
    }

    /**
     * A table handed over with Transfer Tables leaves the shift once it is
     * paid. Waiters who only see their assigned tables keep it.
     */
    public function releaseTransferredTable(int $tableId, int $creatorId): void
    {
        if (! Schema::hasColumn('pos_table_assignments', 'via_transfer')) {
            return;
        }

        $assignments = PosTableAssignment::where('table_id', $tableId)
            ->where('created_by', $creatorId)
            ->where('via_transfer', 1)
            ->whereNull('unassigned_at')
            ->get();
        foreach ($assignments as $assignment) {
            $holder = User::find($assignment->user_id);
            if ($holder && $holder->can('pos restaurant waiter')
                && ! $holder->can('pos restaurant full')
                && ! $holder->can('pos restaurant manager')) {
                continue;
            }
            $assignment->unassigned_at = now();
            $assignment->save();
        }
    }
}
