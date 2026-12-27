<?php

namespace App\Services;

use Illuminate\Support\Facades\DB;
use Illuminate\Support\Facades\Schema;

/**
 * Which warehouse a stock movement (stock_reports row) belongs to, so the
 * Product transactions report can be filtered by warehouse.
 *
 * New movements: the movement's own document (transfer, store check,
 * purchase, loss, stock introduction), else the warehouse whose stock was
 * just changed for that product in this request (remember()).
 * Old movements (backfill): the same documents; POS sales use the sale
 * line's warehouse, else the sale's warehouse.
 */
class StockReportWarehouseResolver
{
    /** @var array{product_id:int, warehouse_id:int}|null */
    private static ?array $last = null;

    /** Called wherever a product's warehouse stock changes. */
    public static function remember($productId, $warehouseId): void
    {
        if ((int) $warehouseId > 0 && (int) $productId > 0) {
            self::$last = ['product_id' => (int) $productId, 'warehouse_id' => (int) $warehouseId];
        }
    }

    public static function forget(): void
    {
        self::$last = null;
    }

    public static function resolve(?string $type, $typeId, $productId, $warehouseLossId = null): ?int
    {
        $byDocument = self::fromDocument((string) $type, (int) $typeId, (int) $warehouseLossId);
        if ($byDocument) {
            return $byDocument;
        }
        if (self::$last !== null && self::$last['product_id'] === (int) $productId) {
            return self::$last['warehouse_id'];
        }

        return null;
    }

    private static function fromDocument(string $type, int $typeId, int $lossId): ?int
    {
        try {
            switch ($type) {
                case 'transfer_in':
                case 'transfer_reversal_in': // the "in" undone: leaves the destination
                    return $typeId > 0 ? self::id(DB::table('warehouse_transfers')->where('id', $typeId)->value('to_warehouse')) : null;
                case 'transfer_out':
                case 'transfer_reversal_out': // the "out" undone: back into the source
                    return $typeId > 0 ? self::id(DB::table('warehouse_transfers')->where('id', $typeId)->value('from_warehouse')) : null;
                case 'stock_adjustment':
                    return $typeId > 0 && Schema::hasTable('stock_audits')
                        ? self::id(DB::table('stock_audits')->where('id', $typeId)->value('warehouse_id')) : null;
                case 'purchase':
                    return $typeId > 0 ? self::id(DB::table('purchases')->where('id', $typeId)->value('warehouse_id')) : null;
                case 'warehouse_loss':
                    $id = $lossId > 0 ? $lossId : $typeId;

                    return $id > 0 && Schema::hasTable('warehouse_losses')
                        ? self::id(DB::table('warehouse_losses')->where('id', $id)->value('warehouse_id')) : null;
                case 'stock_introduction':
                    return $typeId > 0 && Schema::hasTable('stock_introductions')
                        ? self::id(DB::table('stock_introductions')->where('id', $typeId)->value('warehouse_id')) : null;
            }
        } catch (\Throwable $e) {
            return null;
        }

        return null;
    }

    private static function id($v): ?int
    {
        return (int) $v > 0 ? (int) $v : null;
    }

    /**
     * Fill warehouse_id on old movements. Returns rows updated.
     */
    public static function backfill(): int
    {
        $n = 0;
        $pairs = [
            ['transfer_in', 'warehouse_transfers', 'to_warehouse'],
            ['transfer_reversal_in', 'warehouse_transfers', 'to_warehouse'],
            ['transfer_out', 'warehouse_transfers', 'from_warehouse'],
            ['transfer_reversal_out', 'warehouse_transfers', 'from_warehouse'],
            ['stock_adjustment', 'stock_audits', 'warehouse_id'],
            ['purchase', 'purchases', 'warehouse_id'],
            ['stock_introduction', 'stock_introductions', 'warehouse_id'],
            ['warehouse_loss', 'warehouse_losses', 'warehouse_id'],
        ];
        foreach ($pairs as [$type, $table, $col]) {
            if (! Schema::hasTable($table) || ! Schema::hasColumn($table, $col)) {
                continue;
            }
            $n += DB::update(
                "UPDATE stock_reports sr JOIN {$table} d ON d.id = sr.type_id
                 SET sr.warehouse_id = d.{$col}
                 WHERE sr.warehouse_id IS NULL AND sr.type = ? AND sr.type_id > 0 AND d.{$col} > 0",
                [$type]
            );
        }
        // POS sales: the sale line's warehouse when there is exactly one for
        // that product on the sale, else the sale's warehouse.
        if (Schema::hasTable('pos_products') && Schema::hasColumn('pos_products', 'warehouse_id')) {
            $n += DB::update(
                "UPDATE stock_reports sr
                 JOIN (SELECT pos_id, product_id, MIN(warehouse_id) w FROM pos_products
                       WHERE warehouse_id IS NOT NULL GROUP BY pos_id, product_id HAVING COUNT(DISTINCT warehouse_id) = 1) l
                   ON l.pos_id = sr.type_id AND l.product_id = sr.product_id
                 SET sr.warehouse_id = l.w
                 WHERE sr.warehouse_id IS NULL AND sr.type = 'pos' AND sr.type_id > 0"
            );
        }
        if (Schema::hasTable('pos') && Schema::hasColumn('pos', 'warehouse_id')) {
            $n += DB::update(
                "UPDATE stock_reports sr JOIN pos p ON p.id = sr.type_id
                 SET sr.warehouse_id = p.warehouse_id
                 WHERE sr.warehouse_id IS NULL AND sr.type = 'pos' AND sr.type_id > 0 AND p.warehouse_id > 0"
            );
        }

        return $n;
    }
}
