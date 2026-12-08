<?php

namespace App\Http\Controllers\Api\PosSync;

use App\Http\Controllers\Controller;
use App\Models\PosHub;
use App\Models\PosHubDevice;
use App\Models\PosHubPairingCode;
use App\Models\User;
use App\Services\PosSync\PosSyncEntities;
use App\Services\PosSync\PosSyncRejected;
use App\Services\PosSync\PosSyncSaleApplier;
use Carbon\Carbon;
use Illuminate\Http\JsonResponse;
use Illuminate\Http\Request;
use Illuminate\Support\Facades\DB;
use Illuminate\Support\Facades\Hash;
use Illuminate\Support\Facades\Schema;

/**
 * api/pos-sync/v1 — the ERP SAAS CASHIER APP Server PC ("hub").
 *
 * pair → token; heartbeat (with its PCs) → revocations; bootstrap / changes / ids → master data;
 * stock → quantities; auth/verify → online password check for a first login.
 */
class PosSyncController extends Controller
{
    // ---- pairing --------------------------------------------------------------------------------

    public function pair(Request $request): JsonResponse
    {
        $data = $request->validate([
            'code' => 'required|string|max:20',
            'machine_name' => 'nullable|string|max:120',
            'app_version' => 'nullable|string|max:50',
        ]);

        $result = DB::transaction(function () use ($data) {
            $code = PosHubPairingCode::where('code_hash', PosHubPairingCode::hashCode($data['code']))->lockForUpdate()->first();
            if (! $code || ! $code->isUsable()) {
                return null;
            }

            $hub = $code->pos_hub_id ? PosHub::where('id', $code->pos_hub_id)->where('created_by', $code->created_by)->first() : null;
            if ($hub) {
                // Replace server: the old PC's token stops working, the new one takes over the same hub.
                $hub->tokens()->delete();
                $hub->fill(['revoked_at' => null]);
            } else {
                $hub = new PosHub(['created_by' => $code->created_by]);
            }
            $hub->fill([
                'name' => $code->name,
                'branch_ids' => $code->branch_ids,
                'machine_name' => $data['machine_name'] ?? null,
                'app_version' => $data['app_version'] ?? null,
                'paired_at' => now(),
                'last_heartbeat_at' => now(),
                'paired_by' => $code->issued_by,
            ])->save();

            $code->update(['used_at' => now(), 'pos_hub_id' => $hub->id]);
            $token = $hub->createToken('pos-hub '.$hub->name, [PosHub::ABILITY])->plainTextToken;

            return [$hub, $token];
        });

        if ($result === null) {
            return response()->json(['error' => 'pair.invalid_code', 'message' => 'The pairing code is wrong, already used or expired.'], 422);
        }

        [$hub, $token] = $result;

        return response()->json([
            'hub_id' => $hub->id,
            'token' => $token,
            'company' => $this->company($hub),
            'branches' => DB::table('branches')->where('created_by', $hub->created_by)->whereIn('id', $hub->branchIds() ?: [0])->get(['id', 'name']),
            'entities' => PosSyncEntities::names(),
            'server_time' => now()->toIso8601String(),
        ]);
    }

    /**
     * First connection from the cashier app's login screen: the company owner (or a user who can manage the POS)
     * signs in with their ERP SaaS e-mail and password instead of a pairing code. The server gets all the
     * company's branches; a manager can narrow or revoke it later on POS → LAN servers.
     */
    public function pairLogin(Request $request): JsonResponse
    {
        $data = $request->validate([
            'email' => 'required|string|max:255',
            'password' => 'required|string|max:255',
            'machine_name' => 'nullable|string|max:120',
            'app_version' => 'nullable|string|max:50',
        ]);

        $user = User::where('email', $data['email'])->first();
        $ok = $user && (int) ($user->is_active ?? 1) === 1 && (int) ($user->is_enable_login ?? 1) === 1
            && (int) ($user->delete_status ?? 1) === 1
            && ! empty($user->password) && Hash::check($data['password'], $user->password);
        if (! $ok) {
            return response()->json(['error' => 'auth.failed', 'message' => 'Wrong email or password.'], 422);
        }

        if ($user->type !== 'company' && ! $user->can('manage pos')) {
            return response()->json(['error' => 'pair.forbidden', 'message' => 'Only the company owner or a user who can manage the POS can connect a server.'], 403);
        }

        $companyId = (int) $user->creatorId();
        $branchIds = DB::table('branches')->where('created_by', $companyId)->pluck('id')->all();
        [, $code] = PosHubPairingCode::issue($companyId, $data['machine_name'] ?? 'Server PC', $branchIds, $user->id);
        $request->merge(['code' => $code]);
        $response = $this->pair($request);

        // Who connected it: the server makes this person its first admin.
        return $response->setData(array_merge((array) $response->getData(true), [
            'user' => ['id' => $user->id, 'name' => $user->name, 'email' => $user->email, 'lang' => $user->lang],
        ]));
    }

    public function heartbeat(Request $request): JsonResponse
    {
        $hub = $this->hub($request);
        $data = $request->validate([
            'app_version' => 'nullable|string|max:50',
            'queue_size' => 'nullable|integer|min:0',
            'last_error' => 'nullable|string|max:2000',
            'devices' => 'nullable|array|max:500',
            'devices.*.device_uid' => 'required|string|max:64',
            'devices.*.app_id' => 'nullable|string|max:16',
            'devices.*.name' => 'required|string|max:120',
            'devices.*.type' => 'required|string|in:'.implode(',', PosHubDevice::TYPES),
            'devices.*.branch_id' => 'nullable|integer',
            'devices.*.zones' => 'nullable|array',
            'devices.*.status' => 'nullable|string|in:online,offline',
            'devices.*.app_version' => 'nullable|string|max:50',
            'devices.*.last_seen_at' => 'nullable|date',
        ]);

        $hub->fill([
            'app_version' => $data['app_version'] ?? $hub->app_version,
            'queue_size' => $data['queue_size'] ?? 0,
            'last_error' => $data['last_error'] ?? null,
            'last_heartbeat_at' => now(),
        ])->save();

        foreach ($data['devices'] ?? [] as $d) {
            $branchId = isset($d['branch_id']) && in_array((int) $d['branch_id'], $hub->branchIds(), true) ? (int) $d['branch_id'] : null;
            PosHubDevice::updateOrCreate(
                ['pos_hub_id' => $hub->id, 'device_uid' => $d['device_uid']],
                [
                    'created_by' => $hub->created_by,
                    'app_id' => $d['app_id'] ?? null,
                    'name' => $d['name'],
                    'type' => $d['type'],
                    'branch_id' => $branchId,
                    'zones' => $d['zones'] ?? null,
                    'status' => $d['status'] ?? 'online',
                    'app_version' => $d['app_version'] ?? null,
                    'last_seen_at' => isset($d['last_seen_at']) ? Carbon::parse($d['last_seen_at']) : now(),
                ]
            );
        }

        $devices = PosHubDevice::where('pos_hub_id', $hub->id)->get(['device_uid', 'name', 'revoked_at']);

        return response()->json([
            'server_time' => now()->toIso8601String(),
            'branches' => $hub->branchIds(),
            // Revoked in ERP SaaS → the hub logs that PC out at once. Renames come down too.
            'revoked_devices' => $devices->whereNotNull('revoked_at')->pluck('device_uid')->values(),
            'device_names' => $devices->whereNull('revoked_at')->mapWithKeys(fn ($d) => [$d->device_uid => $d->name]),
        ]);
    }

    // ---- master data ----------------------------------------------------------------------------

    public function bootstrap(Request $request): JsonResponse
    {
        $hub = $this->hub($request);
        [$entity, $q] = $this->entityQuery($request, $hub);
        if ($q === null) {
            return $this->unknownEntity($entity);
        }

        $perPage = $this->perPage($request);
        $afterId = (int) $request->query('after_id', 0);
        $table = PosSyncEntities::table($entity);
        if ($soft = PosSyncEntities::softDeleteColumn($entity)) {
            $q->whereNull($table.'.'.$soft);
        }

        $rows = $q->where($table.'.id', '>', $afterId)->orderBy($table.'.id')->limit($perPage + 1)->get();
        $more = $rows->count() > $perPage;
        $rows = $rows->take($perPage)->values();

        return response()->json([
            'entity' => $entity,
            'rows' => PosSyncEntities::enrich($entity, $rows),
            'has_more' => $more,
            'next_after_id' => $rows->last()->id ?? $afterId,
            // Start /changes from here once the snapshot is complete.
            'cursor' => $this->cursor(now()->subSeconds(PosSyncEntities::LAG_SECONDS), 0),
        ]);
    }

    public function changes(Request $request): JsonResponse
    {
        $hub = $this->hub($request);
        [$entity, $q] = $this->entityQuery($request, $hub);
        if ($q === null) {
            return $this->unknownEntity($entity);
        }
        if (! PosSyncEntities::hasTimestamps($entity)) {
            return response()->json(['error' => 'sync.no_cursor', 'message' => "Entity {$entity} has no updated_at: use bootstrap."], 422);
        }

        [$since, $sinceId] = $this->parseCursor((string) $request->query('cursor', ''));
        $table = PosSyncEntities::table($entity);
        $perPage = $this->perPage($request);

        $rows = $q->where(function ($w) use ($table, $since, $sinceId) {
            $w->where($table.'.updated_at', '>', $since)
                ->orWhere(fn ($e) => $e->where($table.'.updated_at', '=', $since)->where($table.'.id', '>', $sinceId));
        })->orderBy($table.'.updated_at')->orderBy($table.'.id')->limit($perPage + 1)->get();

        $more = $rows->count() > $perPage;
        $rows = $rows->take($perPage)->values();
        $last = $rows->last();

        if ($more) {
            $next = $this->cursor(Carbon::parse($last->updated_at), (int) $last->id);
        } else {
            // Caught up: never move past now − lag, so late commits are sent next time (the hub upserts by id).
            $safe = now()->subSeconds(PosSyncEntities::LAG_SECONDS);
            $lastAt = $last ? Carbon::parse($last->updated_at) : $since;
            $next = $lastAt->lt($safe) ? $this->cursor($lastAt, (int) ($last->id ?? $sinceId)) : $this->cursor($safe->max($since), $safe->gt($since) ? 0 : $sinceId);
        }

        return response()->json([
            'entity' => $entity,
            'rows' => PosSyncEntities::enrich($entity, $rows),
            'has_more' => $more,
            'cursor' => $next,
        ]);
    }

    public function ids(Request $request): JsonResponse
    {
        $hub = $this->hub($request);
        [$entity, $q] = $this->entityQuery($request, $hub);
        if ($q === null) {
            return $this->unknownEntity($entity);
        }
        $table = PosSyncEntities::table($entity);
        if ($soft = PosSyncEntities::softDeleteColumn($entity)) {
            $q->whereNull($table.'.'.$soft);
        }

        return response()->json(['entity' => $entity, 'ids' => $q->orderBy($table.'.id')->pluck($table.'.id')]);
    }

    public function stock(Request $request): JsonResponse
    {
        $hub = $this->hub($request);
        $branchId = $request->query('branch_id');
        $branches = $branchId !== null ? array_values(array_intersect([(int) $branchId], $hub->branchIds())) : $hub->branchIds();
        $warehouses = DB::table('warehouses')->where('created_by', $hub->created_by)->whereIn('branch_id', $branches ?: [0])->pluck('id');

        $rows = DB::table('warehouse_products')->where('created_by', $hub->created_by)->whereIn('warehouse_id', $warehouses)
            ->orderBy('id')->get(['warehouse_id', 'product_id', 'product_variant_id', 'quantity', 'updated_at']);

        return response()->json(['server_time' => now()->toIso8601String(), 'rows' => $rows]);
    }

    public function verify(Request $request): JsonResponse
    {
        $hub = $this->hub($request);
        $data = $request->validate(['email' => 'required|string|max:255', 'password' => 'required|string|max:255']);

        $user = User::where('email', $data['email'])
            ->where(fn ($w) => $w->where('created_by', $hub->created_by)->orWhere('id', $hub->created_by))
            ->first();
        $ok = $user && (int) ($user->is_active ?? 1) === 1 && (int) ($user->is_enable_login ?? 1) === 1
            && ! empty($user->password) && Hash::check($data['password'], $user->password);

        if (! $ok) {
            return response()->json(['error' => 'auth.failed', 'message' => 'Wrong email or password.'], 422);
        }

        $row = DB::table('users')->where('id', $user->id)->get(['id', 'name', 'email', 'type', 'password', ...(Schema::hasColumn('users', 'pos_pin_hash') ? ['pos_pin_hash'] : [])]);

        return response()->json(['user' => PosSyncEntities::enrich('users', $row)->first()]);
    }

    /**
     * Events from the Hub (P4): each one is stored first (pos_sync_inbox, event_id unique), then applied in its own
     * DB transaction through the same code as the web POS. Result per event: applied (with the cloud id),
     * duplicate (already applied — treated as success), or rejected (with the reason; the Hub quarantines it).
     */
    public function push(Request $request): JsonResponse
    {
        $hub = $this->hub($request);
        $data = $request->validate([
            'events' => 'required|array|max:200',
            'events.*.event_id' => 'required|uuid',
            'events.*.seq' => 'nullable|integer|min:0',
            'events.*.type' => 'required|string|max:60',
            'events.*.payload' => 'required|array',
        ]);

        $results = [];
        foreach ($data['events'] as $event) {
            $results[] = $this->applyEvent($hub, $event);
        }

        return response()->json(['results' => $results, 'server_time' => now()->toIso8601String()]);
    }

    private function applyEvent(PosHub $hub, array $event): array
    {
        $id = strtolower($event['event_id']);
        $answer = fn (string $status, ?int $ref = null, ?string $error = null) => ['event_id' => $id, 'status' => $status, 'cloud_ref' => $ref, 'error' => $error];

        $existing = DB::table('pos_sync_inbox')->where('event_id', $id)->first();
        if ($existing && (int) $existing->pos_hub_id !== (int) $hub->id) {
            return $answer('rejected', null, 'This event id belongs to another server.');
        }
        if ($existing && $existing->status === 'applied') {
            return $answer('duplicate', $existing->cloud_ref ? (int) $existing->cloud_ref : null);
        }

        $row = [
            'seq' => (int) ($event['seq'] ?? 0),
            'type' => $event['type'],
            'payload' => json_encode($event['payload']),
            'status' => 'received',
            'error' => null,
            'updated_at' => now(),
        ];
        if ($existing) {
            DB::table('pos_sync_inbox')->where('id', $existing->id)->update($row); // a rejected event sent again (fixed)
        } else {
            DB::table('pos_sync_inbox')->insertOrIgnore($row + [
                'pos_hub_id' => $hub->id, 'event_id' => $id, 'created_by' => $hub->created_by, 'created_at' => now(),
            ]);
        }

        try {
            $ref = DB::transaction(fn () => match ($event['type']) {
                'sale.completed' => app(PosSyncSaleApplier::class)->apply($hub, $event['payload']),
                default => throw new PosSyncRejected("Event type {$event['type']} is not supported yet."),
            });
        } catch (PosSyncRejected $e) {
            DB::table('pos_sync_inbox')->where('event_id', $id)->update(['status' => 'rejected', 'error' => $e->getMessage(), 'updated_at' => now()]);

            return $answer('rejected', null, $e->getMessage());
        } catch (\Throwable $e) {
            report($e);
            $message = mb_substr($e->getMessage(), 0, 1000);
            DB::table('pos_sync_inbox')->where('event_id', $id)->update(['status' => 'rejected', 'error' => $message, 'updated_at' => now()]);

            return $answer('rejected', null, $message);
        }

        DB::table('pos_sync_inbox')->where('event_id', $id)->update(['status' => 'applied', 'cloud_ref' => $ref, 'applied_at' => now(), 'updated_at' => now()]);

        return $answer('applied', $ref);
    }

    // ---- helpers --------------------------------------------------------------------------------

    private function hub(Request $request): PosHub
    {
        return $request->attributes->get('posHub');
    }

    /** @return array{0: string, 1: ?\Illuminate\Database\Query\Builder} */
    private function entityQuery(Request $request, PosHub $hub): array
    {
        $entity = (string) $request->query('entity', '');

        return [$entity, PosSyncEntities::exists($entity) ? PosSyncEntities::query($entity, $hub) : null];
    }

    private function unknownEntity(string $entity): JsonResponse
    {
        return response()->json(['error' => 'sync.unknown_entity', 'message' => "Unknown entity [{$entity}].", 'entities' => PosSyncEntities::names()], 422);
    }

    private function perPage(Request $request): int
    {
        return max(1, min(PosSyncEntities::MAX_PAGE, (int) $request->query('per_page', 200)));
    }

    private function cursor(Carbon $at, int $id): string
    {
        // Same time zone as the stored updated_at values (config app.timezone).
        return $at->copy()->setTimezone(config('app.timezone'))->format('Y-m-d H:i:s').'|'.$id;
    }

    /** @return array{0: Carbon, 1: int} */
    private function parseCursor(string $cursor): array
    {
        if ($cursor === '' || ! str_contains($cursor, '|')) {
            return [Carbon::createFromTimestampUTC(0), 0];
        }
        [$at, $id] = explode('|', $cursor, 2);
        try {
            return [Carbon::parse($at, config('app.timezone')), (int) $id];
        } catch (\Throwable) {
            return [Carbon::createFromTimestampUTC(0), 0];
        }
    }

    private function company(PosHub $hub): array
    {
        $owner = DB::table('users')->where('id', $hub->created_by)->first(['id', 'name', 'email']);
        $name = Schema::hasTable('settings')
            ? DB::table('settings')->where('created_by', $hub->created_by)->where('name', 'company_name')->value('value')
            : null;

        return ['id' => (int) $hub->created_by, 'name' => $name ?: ($owner->name ?? ''), 'email' => $owner->email ?? null];
    }
}
