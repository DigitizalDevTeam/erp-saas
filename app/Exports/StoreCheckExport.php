<?php

namespace App\Exports;

use App\Models\StockAudit;
use Illuminate\Support\Collection;
use Maatwebsite\Excel\Concerns\FromArray;
use Maatwebsite\Excel\Concerns\WithColumnWidths;
use Maatwebsite\Excel\Concerns\WithStrictNullComparison;
use Maatwebsite\Excel\Concerns\WithStyles;
use Maatwebsite\Excel\Concerns\WithTitle;
use PhpOffice\PhpSpreadsheet\Worksheet\Worksheet;

/**
 * One store check (stock count) as an Excel sheet: a short header with the
 * warehouse and date, then the same lines and columns the screen shows
 * for the chosen filter (counted, differences only, or all products).
 */
class StoreCheckExport implements FromArray, WithColumnWidths, WithStrictNullComparison, WithStyles, WithTitle
{
    private int $headerRow = 6;

    public function __construct(
        public StockAudit $audit,
        public Collection $lines,
        public string $show,
    ) {}

    public function title(): string
    {
        return 'Store check ' . $this->audit->id;
    }

    public function columnWidths(): array
    {
        return ['A' => 40, 'B' => 14, 'C' => 8, 'D' => 8, 'E' => 16, 'F' => 16, 'G' => 14, 'H' => 14];
    }

    public function array(): array
    {
        $audit = $this->audit;
        $applied = (bool) $audit->applied_at;
        $showLabel = match ($this->show) {
            'diff' => __('Only differences'),
            'all' => __('All products'),
            default => __('Counted'),
        };

        $rows = [
            [__('Store Check') . ' #' . $audit->id],
            [__('Warehouse'), $audit->warehouse->name ?? '-', __('Count date'), optional($audit->check_date ?? $audit->created_at)->format('Y-m-d')],
            [__('Show'), $showLabel, __('Applied'), $applied ? $audit->applied_at->format('Y-m-d H:i') : '-'],
            [__('Notes'), (string) ($audit->notes ?? '')],
            [''],
        ];

        $head = [__('Product'), __('SKU'), __('Row'), __('Column'), __('System quantity'), __('Physical quantity'), __('Difference')];
        if ($applied) {
            $head[] = __('Adjusted');
        }
        $rows[] = $head;

        foreach ($this->lines as $line) {
            $row = [
                (string) $line->product_name,
                (string) ($line->sku ?? ''),
                (string) ($line->row_no ?? ''),
                (string) ($line->shelf_no ?? ''),
                round((float) $line->system_quantity, 2),
                $line->physical_quantity !== null ? round((float) $line->physical_quantity, 2) : null,
                $line->difference !== null ? round((float) $line->difference, 2) : null,
            ];
            if ($applied) {
                $row[] = $line->adjusted_quantity !== null ? round((float) $line->adjusted_quantity, 2) : null;
            }
            $rows[] = $row;
        }

        return $rows;
    }

    public function styles(Worksheet $sheet)
    {
        $last = $this->headerRow + max(1, $this->lines->count());
        $sheet->getStyle('E' . ($this->headerRow + 1) . ':H' . $last)->getNumberFormat()->setFormatCode('#,##0.00');
        $sheet->getStyle('B' . ($this->headerRow + 1) . ':B' . $last)->getNumberFormat()->setFormatCode('@');

        return [
            1 => ['font' => ['bold' => true, 'size' => 14]],
            $this->headerRow => ['font' => ['bold' => true]],
        ];
    }
}
