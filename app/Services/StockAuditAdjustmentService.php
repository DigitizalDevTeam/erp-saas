<?php

namespace App\Services;

use App\Models\ProductService;
use App\Models\StockAudit;
use App\Models\StockAuditLine;
use App\Models\User;
use App\Models\Utility;
use Illuminate\Support\Facades\DB;

/**
 * Applies a saved Store Check to the stock: each counted difference is
 * added to or taken from the store check's warehouse (and the product's
 * total stock), and written to the stock history as a stock adjustment.
 *
 * The recorded difference is applied, not the counted figure, so sales
 * and receipts made after the count are kept. A store check can be
 * applied once only.
 */
class StockAuditAdjustmentService
{
    public const STOCK_REPORT_TYPE = 'stock_adjustment';

    /** A count older than this is flagged out of date (warn before applying). */
    public const STALE_AFTER_DAYS = 2;

    /**
     * A newer store check of the same warehouse that is already applied.
     * Applying an older count after it would undo the newer, correct figures.
     */
    public static function newerAppliedCheck(StockAudit $audit): ?StockAudit
    {
        return StockAudit::where('created_by', $audit->created_by)
            ->where('warehouse_id', $audit->warehouse_id)
            ->whereNotNull('applied_at')
            ->where('id', '!=', $audit->id)
            ->where('created_at', '>', $audit->created_at)
            ->orderByDesc('created_at')
            ->first();
    }

    /**
     * Not applied, and either older than STALE_AFTER_DAYS or overtaken by a
     * newer applied count: applying it now would likely make stock wrong.
     */
    public static function isOutOfDate(StockAudit $audit): bool
    {
        if ($audit->applied_at !== null) {
            return false;
        }
        if ($audit->created_at && $audit->created_at->lt(now()->subDays(self::STALE_AFTER_DAYS))) {
            return true;
        }

        return self::newerAppliedCheck($audit) !== null;
    }

    /**
     * Who may apply a store check to the stock.
     */
    public static function canApply(User $user): bool
    {
        return in_array($user->type, ['company', 'super admin'], true)
            || $user->can('edit product & service')
            || $user->can('create warehouse')
            || SidebarMenuPermissionCatalog::userCanPermission('menu.products_system.warehouse_loss', $user);
    }

    /**
     * @return array{adjusted: int, skipped: array<int, string>}
     *
     * @throws \RuntimeException when the store check was already applied.
     */
    public function apply(StockAudit $audit, User $user): array
    {
        return DB::transaction(function () use ($audit, $user) {
            $audit = StockAudit::whereKey($audit->id)->lockForUpdate()->firstOrFail();
            if ($audit->applied_at !== null) {
                throw new \RuntimeException(__('This store check was already applied to the stock.'));
            }
            if (self::newerAppliedCheck($audit) !== null) {
                throw new \RuntimeException(__('A newer store check of this warehouse is already applied. This count is out of date: count again instead.'));
            }

            $creatorId = (int) $audit->created_by;
            $warehouseName = optional($audit->warehouse)->name ?? ('#' . $audit->warehouse_id);
            $checkDate = optional($audit->check_date)->format('Y-m-d') ?? optional($audit->created_at)->format('Y-m-d');

            $adjusted = 0;
            $skipped = [];

            $lines = StockAuditLine::where('stock_audit_id', $audit->id)
                ->whereNotNull('difference')
                ->where('difference', '!=', 0)
                ->get();

            foreach ($lines as $line) {
                $product = ProductService::where('created_by', $creatorId)->find($line->product_id);
                if (! $product) {
                    $skipped[] = (string) $line->product_name;
                    continue;
                }
                // Variant, batch and serial-tracked stock lives in its own
                // records; a plain warehouse adjustment would leave them out of step.
                if ($product->variants_enabled || $product->batch_tracking || $product->identifier_tracking) {
                    $skipped[] = (string) $product->name;
                    continue;
                }

                $delta = round((float) $line->difference, 4);
                $direction = $delta > 0 ? 'plus' : 'minus';
                $qty = abs($delta);

                Utility::warehouse_quantity($direction, $qty, (int) $product->id, (int) $audit->warehouse_id);
                Utility::total_quantity($direction, $qty, (int) $product->id);
                Utility::addProductStock(
                    (int) $product->id,
                    $delta,
                    self::STOCK_REPORT_TYPE,
                    __('Store Check #:id (:date) :warehouse: counted :counted, system :system, adjusted :delta', [
                        'id' => $audit->id,
                        'date' => $checkDate,
                        'warehouse' => $warehouseName,
                        'counted' => rtrim(rtrim(number_format((float) $line->physical_quantity, 4, '.', ''), '0'), '.'),
                        'system' => rtrim(rtrim(number_format((float) $line->system_quantity, 4, '.', ''), '0'), '.'),
                        'delta' => ($delta > 0 ? '+' : '') . rtrim(rtrim(number_format($delta, 4, '.', ''), '0'), '.'),
                    ]),
                    (int) $audit->id
                );

                $line->adjusted_quantity = $delta;
                $line->save();
                $adjusted++;
            }

            $audit->applied_at = now();
            $audit->applied_by = $user->id;
            $audit->save();

            return ['adjusted' => $adjusted, 'skipped' => $skipped];
        });
    }
}
