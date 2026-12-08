<?php

namespace App\Models;

use Illuminate\Database\Eloquent\Model;
use Illuminate\Support\Str;

/**
 * One-time code to pair a Server PC (8 characters, 15 minutes). Only a SHA-256 hash is stored.
 */
class PosHubPairingCode extends Model
{
    public const VALID_MINUTES = 15;

    /** No 0/O/1/I so a code read aloud or typed is not mistaken. */
    private const ALPHABET = 'ABCDEFGHJKLMNPQRSTUVWXYZ23456789';

    protected $fillable = ['created_by', 'pos_hub_id', 'name', 'branch_ids', 'code_hash', 'expires_at', 'used_at', 'issued_by'];

    protected $casts = [
        'branch_ids' => 'array',
        'expires_at' => 'datetime',
        'used_at' => 'datetime',
    ];

    public static function hashCode(string $code): string
    {
        return hash('sha256', strtoupper(preg_replace('/[^A-Za-z0-9]/', '', $code)));
    }

    /**
     * @param  int[]  $branchIds
     * @return array{0: self, 1: string} the record and the plain code (shown once)
     */
    public static function issue(int $companyId, string $name, array $branchIds, ?int $issuedBy, ?int $hubId = null): array
    {
        do {
            $code = '';
            for ($i = 0; $i < 8; $i++) {
                $code .= self::ALPHABET[random_int(0, strlen(self::ALPHABET) - 1)];
            }
        } while (self::where('code_hash', self::hashCode($code))->exists());

        $record = self::create([
            'created_by' => $companyId,
            'pos_hub_id' => $hubId,
            'name' => Str::limit(trim($name), 120, ''),
            'branch_ids' => array_values(array_map('intval', $branchIds)),
            'code_hash' => self::hashCode($code),
            'expires_at' => now()->addMinutes(self::VALID_MINUTES),
            'issued_by' => $issuedBy,
        ]);

        return [$record, $code];
    }

    public static function display(string $code): string
    {
        return substr($code, 0, 4).'-'.substr($code, 4);
    }

    public function isUsable(): bool
    {
        return $this->used_at === null && $this->expires_at->isFuture();
    }
}
