<?php

namespace App\Services;

use App\Models\PosAuditLog;
use App\Models\User;
use Illuminate\Http\Request;
use Illuminate\Support\Facades\Auth;
use Illuminate\Support\Facades\Hash;

class PosAuditLogService
{
    /**
     * Restaurant POS actor (PIN user on terminal, or company login).
     */
    public static function restaurantPosActor(): ?User
    {
        return PosActorService::restaurantActor();
    }

    /**
     * Manager, cashier (full), or company POS admin.
     */
    public static function canAuthorizeRestaurantSensitiveAction(User $actor): bool
    {
        return $actor->can('pos restaurant manager')
            || $actor->can('pos restaurant full')
            || $actor->can('manage pos');
    }

    /**
     * Manager / company admin may void restaurant lines without an extra password.
     */
    public static function canVoidRestaurantLineDirectly(User $actor): bool
    {
        return $actor->can('pos restaurant manager')
            || $actor->can('manage pos')
            || in_array($actor->type, ['company', 'super admin'], true);
    }

    /**
     * Who may delete sent lines from the restaurant cart: the same people who
     * may void (company login, or a role with "pos void items" and not
     * blocked on the user). "manage pos" alone is not enough: cashiers,
     * waiters and Stock Control have it, and a sent item that went to the
     * kitchen must not disappear without a manager.
     */
    public static function canDeleteSentRestaurantLines(User $actor): bool
    {
        return self::canVoidPosItems($actor);
    }

    /**
     * Whether the current POS actor may attempt to void sent restaurant lines
     * (managers/admins directly; cashier/waiter with manager password).
     */
    public static function canVoidRestaurantLine(User $actor): bool
    {
        return $actor->canManagePos();
    }

    /**
     * Who may void sent POS items, and approve a cashier's void with their
     * PIN or password: the company login, or a user whose role has
     * "pos void items" and who is not blocked from voiding on their user.
     */
    public static function canVoidPosItems(User $user): bool
    {
        if (in_array($user->type, ['company', 'super admin'], true)) {
            return true;
        }
        if ((bool) ($user->pos_void_blocked ?? false)) {
            return false;
        }

        return $user->can(PosRestaurantRoleService::PERMISSION_VOID);
    }

    /**
     * The user whose account password or POS PIN was entered as
     * manager_password, if that user may approve voids; otherwise null.
     */
    public static function findVoidApprover(Request $request, int $creatorId): ?User
    {
        $password = $request->input('manager_password');
        if ($password === null || $password === '') {
            return null;
        }

        $pinCandidate = preg_replace('/\D/', '', (string) $password);
        $authorizers = User::query()
            ->where(function ($q) use ($creatorId) {
                $q->where('created_by', $creatorId)->orWhere('id', $creatorId);
            })
            ->where('is_active', 1)
            ->where(function ($q) {
                $q->where('delete_status', 1)->orWhereNull('delete_status');
            })
            ->get();

        foreach ($authorizers as $user) {
            if (! self::canVoidPosItems($user)) {
                continue;
            }
            if ($pinCandidate !== '' && ! empty($user->pos_pin) && (string) $user->pos_pin === (string) $pinCandidate) {
                return $user;
            }
            if (! empty($user->password) && Hash::check((string) $password, (string) $user->password)) {
                return $user;
            }
        }

        return null;
    }

    /**
     * Verify the account password or POS PIN of a user who may approve voids.
     */
    public static function verifyManagerAdminOrPosPassword(Request $request, int $creatorId): bool
    {
        return self::findVoidApprover($request, $creatorId) !== null;
    }

    /**
     * Who authorizes this void: the actor when they may void, else the
     * user whose PIN/password was entered. Null means refuse.
     */
    public static function voidApprover(Request $request, User $actor): ?User
    {
        if (! self::canVoidRestaurantLine($actor)) {
            return null;
        }
        if (self::canVoidPosItems($actor)) {
            return $actor;
        }

        return self::findVoidApprover($request, (int) $actor->creatorId());
    }

    /**
     * Authorize void: users with the void permission pass immediately;
     * others need the PIN or password of a user who has it.
     */
    public static function authorizeVoidRestaurantLine(Request $request, User $actor): bool
    {
        return self::voidApprover($request, $actor) !== null;
    }

    /**
     * Phase 4: Manager authorization for sensitive actions.
     * When a supervisor/manager is already signed in via POS PIN, no extra password is required.
     */
    public static function requireManagerPassword(Request $request): bool
    {
        $sessionUser = Auth::user();
        if (! $sessionUser) {
            return false;
        }

        $actor = self::restaurantPosActor();
        if (! $actor || ! self::canAuthorizeRestaurantSensitiveAction($actor)) {
            return false;
        }

        $pinUserId = session('pos_pin_user_id');
        if ($pinUserId && (int) $pinUserId === (int) $actor->id) {
            return true;
        }

        if (! $pinUserId && Auth::id() === $actor->id) {
            return true;
        }

        $password = $request->input('manager_password');
        if ($password === null || $password === '') {
            return false;
        }

        return Hash::check($password, (string) $actor->password);
    }

    public static function log(
        string $action,
        ?string $subjectType = null,
        ?int $subjectId = null,
        ?string $description = null,
        array $meta = []
    ): ?PosAuditLog {
        // Deduction-time logging runs in tests without the table; without
        // a table there is nowhere to log, so skip instead of throwing.
        // (Checked per call, never memoized — see the schema lesson.)
        if (! \Illuminate\Support\Facades\Schema::hasTable('pos_audit_logs')) {
            return null;
        }
        $user = Auth::user();
        $actor = PosActorService::restaurantActor() ?? $user;
        return PosAuditLog::create([
            'created_by' => $user ? $user->creatorId() : 0,
            'user_id' => $actor ? $actor->id : 0,
            'action' => $action,
            'subject_type' => $subjectType,
            'subject_id' => $subjectId,
            'description' => $description,
            'meta' => $meta ?: null,
            'ip' => request()->ip(),
        ]);
    }
}
