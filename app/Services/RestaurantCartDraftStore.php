<?php

namespace App\Services;

use Illuminate\Support\Facades\DB;
use Illuminate\Support\Facades\Schema;

/**
 * Database copy of the restaurant POS session cart (`pos_restaurant_cart`).
 *
 * Unsent items are stored per company and cart key, so they survive a
 * session timeout, logout, Switch User or a different terminal. Only the
 * keys a request actually changed are written back, so two terminals that
 * work on different tables never overwrite each other.
 */
class RestaurantCartDraftStore
{
    public const TABLE = 'pos_restaurant_cart_drafts';

    /** Drafts untouched for this long (closed shifts, abandoned tables) are dropped. */
    public const PRUNE_AFTER_HOURS = 72;

    private static ?bool $tableExists = null;

    public static function available(): bool
    {
        return self::$tableExists ??= Schema::hasTable(self::TABLE);
    }

    /**
     * @return array<string, array> cart_key => items
     */
    public function load(int $companyId): array
    {
        if ($companyId <= 0 || ! self::available()) {
            return [];
        }

        if (random_int(1, 50) === 1) {
            DB::table(self::TABLE)
                ->where('created_by', $companyId)
                ->where('updated_at', '<', now()->subHours(self::PRUNE_AFTER_HOURS))
                ->delete();
        }

        $carts = [];
        foreach (DB::table(self::TABLE)->where('created_by', $companyId)->get(['cart_key', 'items']) as $row) {
            $items = json_decode((string) $row->items, true);
            if (is_array($items) && $items !== []) {
                $carts[(string) $row->cart_key] = $items;
            }
        }

        return $carts;
    }

    /**
     * Persist what changed between the cart at the start of the request
     * ($before) and at its end ($after).
     */
    public function applyDiff(int $companyId, array $before, array $after, ?int $userId = null): void
    {
        if ($companyId <= 0 || ! self::available()) {
            return;
        }

        $now = now();
        foreach ($after as $key => $items) {
            $key = (string) $key;
            if (strlen($key) > 64) {
                continue;
            }
            $items = is_array($items) ? $items : (array) $items;
            if (array_key_exists($key, $before) && $this->encode($before[$key]) === $this->encode($items)) {
                continue;
            }
            if ($items === []) {
                DB::table(self::TABLE)->where('created_by', $companyId)->where('cart_key', $key)->delete();
                continue;
            }
            DB::table(self::TABLE)->updateOrInsert(
                ['created_by' => $companyId, 'cart_key' => $key],
                ['items' => $this->encode($items), 'updated_by' => $userId, 'updated_at' => $now, 'created_at' => $now]
            );
        }

        $removed = array_diff(array_map('strval', array_keys($before)), array_map('strval', array_keys($after)));
        if ($removed !== []) {
            DB::table(self::TABLE)->where('created_by', $companyId)->whereIn('cart_key', array_values($removed))->delete();
        }
    }

    private function encode($items): string
    {
        return (string) json_encode($items, JSON_UNESCAPED_UNICODE | JSON_PRESERVE_ZERO_FRACTION);
    }
}
