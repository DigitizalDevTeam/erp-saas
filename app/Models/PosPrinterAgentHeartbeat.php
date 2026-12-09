<?php

namespace App\Models;

use Carbon\Carbon;
use Illuminate\Database\Eloquent\Model;

class PosPrinterAgentHeartbeat extends Model
{
    /** Seconds without heartbeat before status is Offline (UTC comparison). */
    public const ONLINE_THRESHOLD_SECONDS = 30;

    protected $fillable = [
        'branch_id',
        'created_by',
        'last_heartbeat_at',
        'machine_name',
        'agent_version',
    ];

    protected $casts = [
        'last_heartbeat_at' => 'datetime',
    ];

    /**
     * The stored heartbeat time, read as UTC. recordHeartbeat() writes a UTC wall-clock time, but on
     * web requests the XSS middleware switches PHP to the company timezone, and the datetime cast
     * would then read that UTC time as company-local (Africa/Maputo: two hours stale, so "Offline").
     */
    public function lastHeartbeatUtc(): ?Carbon
    {
        $raw = $this->getRawOriginal('last_heartbeat_at') ?? $this->getAttributes()['last_heartbeat_at'] ?? null;
        if (! $raw) {
            return null;
        }
        if ($raw instanceof \DateTimeInterface) {
            return Carbon::parse($raw->format('Y-m-d H:i:s'), 'UTC');
        }

        return Carbon::parse((string) $raw, 'UTC');
    }

    public function secondsSinceHeartbeat(): ?int
    {
        $last = $this->lastHeartbeatUtc();

        return $last ? max(0, Carbon::now('UTC')->getTimestamp() - $last->getTimestamp()) : null;
    }

    public function isOnline(): bool
    {
        $seconds = $this->secondsSinceHeartbeat();

        return $seconds !== null && $seconds <= self::ONLINE_THRESHOLD_SECONDS;
    }

    public function branch()
    {
        return $this->belongsTo(Branch::class, 'branch_id');
    }
}
