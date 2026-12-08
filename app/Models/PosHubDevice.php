<?php

namespace App\Models;

use Illuminate\Database\Eloquent\Model;
use Illuminate\Database\Eloquent\Relations\BelongsTo;

/** A till or production screen paired with a hub over the LAN (reported in the hub's heartbeat). */
class PosHubDevice extends Model
{
    public const TYPES = ['server', 'backoffice', 'pos', 'retail', 'restaurant', 'production'];

    protected $fillable = [
        'pos_hub_id', 'created_by', 'device_uid', 'app_id', 'name', 'type', 'branch_id', 'zones',
        'status', 'app_version', 'last_seen_at', 'revoked_at',
    ];

    protected $casts = [
        'zones' => 'array',
        'last_seen_at' => 'datetime',
        'revoked_at' => 'datetime',
    ];

    public function hub(): BelongsTo
    {
        return $this->belongsTo(PosHub::class, 'pos_hub_id');
    }
}
