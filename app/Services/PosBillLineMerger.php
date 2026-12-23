<?php

namespace App\Services;

/**
 * Printed bills and receipts show one line per identical item.
 *
 * A table that ordered Coca-Cola in three rounds (1 + 3 + 3) keeps three
 * lines on the POS screen, on the kitchen/bar tickets and in the database
 * (each round has its own time, void and stock movement), but the printed
 * bill and receipt show "Coca-cola 7".
 *
 * Lines merge only when everything that is printed or charged per unit is
 * the same: product, variant, price, VAT, VAT-inclusive unit, chosen
 * options, note, serial numbers and measurements. Totals are the sum of the
 * merged lines, so the bill total and VAT never change.
 *
 * Used by every builder of printed bill/receipt lines: PosController
 * (printView, billModalContent, receiptLink) and PosPrinterAgentService
 * (receipt view data and the Print Agent payload).
 */
class PosBillLineMerger
{
    /**
     * Merge key for a saved POS line (PosProduct).
     */
    public static function keyForItem($item, float $taxRate, array $amounts): string
    {
        return self::hash([
            'product' => (int) ($item->product_id ?? 0),
            'variant' => (int) ($item->product_variant_id ?? 0),
            'price' => round((float) ($item->price ?? 0), 4),
            'tax' => round($taxRate, 4),
            'unit' => round((float) ($amounts['unit'] ?? 0), 4),
            'options' => ProductOptionService::normalizeSelectedOptions($item->selected_options_json ?? null),
            'note' => trim((string) ($item->description ?? '')),
            'identifiers' => (string) ($item->identifiers ?? ''),
            'measurement' => (string) ($item->measurement_json ?? ''),
        ]);
    }

    /**
     * Merge key for a session cart row (bill printed before payment).
     */
    public static function keyForSessionRow(array $row): string
    {
        $qty = (float) ($row['quantity'] ?? 0);
        $unit = isset($row['unit_subtotal']) && (float) $row['unit_subtotal'] > 0
            ? (float) $row['unit_subtotal']
            : ($qty > 0 ? (float) ($row['subtotal'] ?? 0) / $qty : 0.0);

        return self::hash([
            'product' => (int) ($row['id'] ?? 0),
            'variant' => (int) ($row['product_variant_id'] ?? 0),
            'name' => (string) ($row['name'] ?? ''),
            'price' => round((float) ($row['price'] ?? 0), 4),
            'tax' => round((float) ($row['tax'] ?? 0), 4),
            'price_type' => (string) ($row['price_type'] ?? 'exclusive'),
            'includes_tax' => ! empty($row['subtotal_includes_tax']),
            'unit' => round($unit, 4),
            'options' => ProductOptionService::normalizeSelectedOptions($row['selected_options_json'] ?? ($row['selected_options'] ?? null)),
            'note' => trim((string) ($row['description'] ?? '')),
        ]);
    }

    /**
     * Add a printed row, or fold it into an earlier identical one.
     *
     * @param  mixed  $rows   the printed rows (created as an array if missing)
     * @param  mixed  $state  merge state kept by the caller across one bill
     * @param  array<string, float|int>  $nums  amounts to add up (qty, tax, total...)
     * @param  callable(array, array): array  $render  rewrites a row from the summed amounts
     */
    public static function add(&$rows, &$state, string $key, array $row, array $nums, callable $render): void
    {
        if (! is_array($rows)) {
            $rows = [];
        }
        if (! is_array($state)) {
            $state = [];
        }

        if (isset($state[$key]) && array_key_exists($state[$key]['index'], $rows)) {
            foreach ($nums as $name => $value) {
                $state[$key]['sums'][$name] = ($state[$key]['sums'][$name] ?? 0.0) + (float) $value;
            }
            $index = $state[$key]['index'];
            $rows[$index] = $render($rows[$index], $state[$key]['sums']);

            return;
        }

        $rows[] = $row;
        $index = array_key_last($rows);
        $state[$key] = [
            'index' => $index,
            'sums' => array_map(static fn ($v) => (float) $v, $nums),
        ];
    }

    /**
     * Quantity for printing: whole numbers stay integers (7, not 7.0).
     */
    public static function qty(float $qty)
    {
        $rounded = round($qty, 4);

        return abs($rounded - round($rounded)) < 0.00001 ? (int) round($rounded) : $rounded;
    }

    protected static function hash(array $parts): string
    {
        return md5(json_encode($parts, JSON_UNESCAPED_UNICODE | JSON_PRESERVE_ZERO_FRACTION));
    }
}
