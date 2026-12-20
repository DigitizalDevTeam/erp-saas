<?php

namespace App\Services;

use App\Models\KitchenPosBatchConsumption;
use App\Models\PosLineIngredientSubstitution;
use App\Models\PosProduct;
use App\Models\ProductIdentifier;
use Illuminate\Support\Facades\DB;
use InvalidArgumentException;

/**
 * Part of a POS line: "Margarita x2" -> move or bill 1 of the 2.
 *
 * The units taken become a new line on the same order with the same state
 * (sent, stock deducted, kitchen status, options, printer). Stock is not
 * touched: it was deducted for the whole line, and each line restores
 * its own quantity if it is later voided or deleted (PosLineStockRestoreService
 * works from the line's quantity). Kitchen batch use and ingredient swaps
 * recorded for the line are shared out in the same proportion.
 */
class PosLineSplitService
{
    /**
     * The line that now holds exactly $qty units: the line itself when $qty
     * is all of it, otherwise a new line split off from it.
     */
    public static function takeQuantity(PosProduct $line, int $qty): PosProduct
    {
        $lineQty = (int) $line->quantity;
        if ($qty < 1 || $qty > $lineQty) {
            throw new InvalidArgumentException('pos.invalid_split_quantity');
        }
        if ($qty === $lineQty) {
            return $line;
        }
        if (! self::canSplit($line)) {
            throw new InvalidArgumentException('pos.line_cannot_be_split');
        }

        return DB::transaction(function () use ($line, $qty, $lineQty) {
            $ratio = $qty / $lineQty;

            $new = $line->replicate();
            $new->quantity = $qty;
            $lineDiscount = (float) ($line->discount ?? 0);
            if ($lineDiscount != 0.0) {
                $new->discount = round($lineDiscount * $ratio, 2);
                $line->discount = round($lineDiscount - (float) $new->discount, 2);
            }
            $new->created_at = $line->created_at;
            $new->save();

            $line->quantity = $lineQty - $qty;
            $line->save();

            foreach (KitchenPosBatchConsumption::where('pos_product_id', (int) $line->id)->get() as $row) {
                $part = $row->replicate();
                $part->pos_product_id = $new->id;
                $part->quantity = round((float) $row->quantity * $ratio, 4);
                $part->quantity_restored = round((float) $row->quantity_restored * $ratio, 4);
                $part->save();
                $row->quantity = round((float) $row->quantity - (float) $part->quantity, 4);
                $row->quantity_restored = round((float) $row->quantity_restored - (float) $part->quantity_restored, 4);
                $row->save();
            }

            foreach (PosLineIngredientSubstitution::where('pos_product_id', (int) $line->id)->get() as $row) {
                $part = $row->replicate();
                $part->pos_product_id = $new->id;
                $part->quantity = round((float) $row->quantity * $ratio, 4);
                $part->save();
                $row->quantity = round((float) $row->quantity - (float) $part->quantity, 4);
                $row->save();
            }

            return $new;
        });
    }

    /**
     * Split bill by items: who gets how many units of which line.
     *
     * $splits: [i => ['line_ids' => [...], 'quantities' => [line_id => units]]]
     * (no quantity = the whole line). $lineQty: active lines of the table,
     * id => quantity. A line may go to several guests when each takes part
     * of it; "whole" only when it goes to one guest; the parts may not add
     * up to more than the line has.
     *
     * @return array{plan: array<int|string, array<int, int>>, assigned: array<int, int>}
     */
    public static function planSplits(array $splits, array $lineQty): array
    {
        $plan = [];
        $parts = [];
        foreach ($splits as $i => $split) {
            $quantities = (array) ($split['quantities'] ?? []);
            $plan[$i] = [];
            foreach ((array) ($split['line_ids'] ?? []) as $lineId) {
                $lineId = (int) $lineId;
                if (array_key_exists($lineId, $plan[$i])) {
                    throw new InvalidArgumentException('pos.split_line_assigned_twice');
                }
                if (! isset($lineQty[$lineId])) {
                    throw new InvalidArgumentException('pos.split_invalid_line');
                }
                $qty = $quantities[$lineId] ?? $quantities[(string) $lineId] ?? null;
                if ($qty === '' || $qty === null) {
                    $qty = null;
                } else {
                    $qty = (int) $qty;
                    if ($qty < 1) {
                        throw new InvalidArgumentException('pos.invalid_split_quantity');
                    }
                }
                $plan[$i][$lineId] = $qty;
                $parts[$lineId][] = $qty;
            }
        }

        $assigned = [];
        foreach ($parts as $lineId => $list) {
            if (count($list) > 1 && in_array(null, $list, true)) {
                throw new InvalidArgumentException('pos.split_line_assigned_twice_qty');
            }
            $total = 0;
            foreach ($list as $qty) {
                $total += $qty ?? $lineQty[$lineId];
            }
            if ($total > $lineQty[$lineId]) {
                throw new InvalidArgumentException('pos.split_quantity_too_high');
            }
            $assigned[$lineId] = $total;
        }

        foreach ($plan as $i => $lines) {
            foreach ($lines as $lineId => $qty) {
                $plan[$i][$lineId] = $qty ?? $lineQty[$lineId];
            }
        }

        return ['plan' => $plan, 'assigned' => $assigned];
    }

    /**
     * Weighed items and items with serial numbers stay whole.
     */
    public static function canSplit(PosProduct $line): bool
    {
        if ((int) $line->quantity < 2) {
            return false;
        }
        if (! empty($line->measurement_json) || ! empty($line->identifiers)) {
            return false;
        }

        return ! ProductIdentifier::where('pos_product_id', (int) $line->id)->exists();
    }
}
