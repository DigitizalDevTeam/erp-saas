<?php

namespace App\Models;

use Illuminate\Database\Eloquent\Model;

/** Printers chosen for one POS PC (browser), on top of the branch setup. */
class PosDevicePrintConfig extends Model
{
    protected $fillable = [
        'branch_id',
        'created_by',
        'device_key',
        'device_name',
        'use_own_printers',
        'kitchen_printer_id',
        'bar_printer_id',
        'default_printer_id',
        'last_seen_at',
    ];

    protected $casts = [
        'use_own_printers' => 'boolean',
        'last_seen_at' => 'datetime',
    ];
}
