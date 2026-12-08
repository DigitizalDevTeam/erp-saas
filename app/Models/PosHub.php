<?php

namespace App\Models;

use Illuminate\Database\Eloquent\Model;
use Illuminate\Database\Eloquent\Relations\HasMany;
use Laravel\Sanctum\HasApiTokens;

/**
 * A shop's Server PC running the ERP SAAS CASHIER APP. It holds a Sanctum token with the
 * "pos-hub" ability, limited to its company (created_by) and branches (branch_ids).
 */
class PosHub extends Model
{
    use HasApiTokens;

    public const ABILITY = 'pos-hub';

    /** A hub with no heartbeat for this long shows as offline. */
    public const ONLINE_SECONDS = 180;

    protected $fillable = [
        'created_by', 'name', 'branch_ids', 'machine_name', 'app_version', 'paired_at',
        'last_heartbeat_at', 'queue_size', 'last_error', 'revoked_at', 'paired_by',
    ];

    protected $casts = [
        'branch_ids' => 'array',
        'paired_at' => 'datetime',
        'last_heartbeat_at' => 'datetime',
        'revoked_at' => 'datetime',
        'queue_size' => 'integer',
    ];

    public function devices(): HasMany
    {
        return $this->hasMany(PosHubDevice::class);
    }

    /** @return int[] */
    public function branchIds(): array
    {
        return array_values(array_map('intval', (array) ($this->branch_ids ?? [])));
    }

    public function isRevoked(): bool
    {
        return $this->revoked_at !== null;
    }

    public function isOnline(): bool
    {
        return ! $this->isRevoked()
            && $this->last_heartbeat_at !== null
            && $this->last_heartbeat_at->gt(now()->subSeconds(self::ONLINE_SECONDS));
    }

    /** Cuts the hub off at once: tokens deleted, devices revoked. */
    public function revoke(): void
    {
        $this->tokens()->delete();
        $this->revoked_at = now();
        $this->save();
        $this->devices()->whereNull('revoked_at')->update(['revoked_at' => now()]);
    }
}
