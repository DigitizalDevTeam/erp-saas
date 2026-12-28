<?php

namespace Tests\Unit;

use App\Exports\StoreCheckExport;
use App\Models\StockAudit;
use App\Services\ShiftReportEmailService;
use Illuminate\Database\Eloquent\Model;
use Tests\TestCase;

/**
 * Hoya Hoya, 2026-12-24: Danilo asked for (1) an Excel export of a store
 * check and (2) the shift report by email when a shift closes, without
 * the close screen waiting for it.
 */
class StoreCheckExportShiftEmailTest extends TestCase
{
    private function line(array $a): Model
    {
        $m = new class extends Model {
            protected $guarded = [];
        };
        $m->forceFill($a);

        return $m;
    }

    private function audit(bool $applied): StockAudit
    {
        $audit = new StockAudit();
        $audit->forceFill(['id' => 27, 'check_date' => '2026-12-24', 'notes' => null, 'applied_at' => $applied ? '2026-12-24 14:49:00' : null]);
        $wh = new class extends Model {
            protected $guarded = [];
        };
        $wh->forceFill(['name' => 'Armazém | BAR']);
        $audit->setRelation('warehouse', $wh);

        return $audit;
    }

    public function test_export_has_the_same_columns_and_values_as_the_screen(): void
    {
        $lines = collect([
            $this->line(['product_name' => '1920 brandy', 'sku' => '00071', 'row_no' => '1', 'shelf_no' => 'c', 'system_quantity' => 89, 'physical_quantity' => 10, 'difference' => -79, 'adjusted_quantity' => -79]),
            $this->line(['product_name' => 'Absolute Mango', 'sku' => '0000421', 'row_no' => null, 'shelf_no' => null, 'system_quantity' => 10, 'physical_quantity' => 12, 'difference' => 2, 'adjusted_quantity' => 2]),
        ]);
        $rows = (new StoreCheckExport($this->audit(true), $lines, 'counted'))->array();

        $this->assertStringContainsString('#27', $rows[0][0]);
        $this->assertSame('Armazém | BAR', $rows[1][1]);
        $this->assertSame('2026-12-24', $rows[1][3]);
        $this->assertCount(8, $rows[5], 'header incl. Adjusted when applied');
        $this->assertSame(['1920 brandy', '00071', '1', 'c', 89.0, 10.0, -79.0, -79.0], $rows[6]);
        $this->assertSame('0000421', $rows[7][1], 'SKU keeps its leading zeros');
        $this->assertCount(8, $rows);
    }

    public function test_export_without_apply_has_no_adjusted_column_and_blank_uncounted(): void
    {
        $lines = collect([
            $this->line(['product_name' => 'Amarula', 'sku' => '00095', 'row_no' => '2', 'shelf_no' => 'C', 'system_quantity' => 128, 'physical_quantity' => null, 'difference' => null, 'adjusted_quantity' => null]),
        ]);
        $rows = (new StoreCheckExport($this->audit(false), $lines, 'all'))->array();

        $this->assertCount(7, $rows[5]);
        $this->assertSame(['Amarula', '00095', '2', 'C', 128.0, null, null], $rows[6]);
        $this->assertSame([''], $rows[4], 'spacer row is kept so the header stays on row 6');
        $this->assertInstanceOf(\Maatwebsite\Excel\Concerns\WithStrictNullComparison::class, new StoreCheckExport($this->audit(false), $lines, 'all'), 'zero stays 0, not blank');
    }

    public function test_shift_report_recipients_are_parsed_and_cleaned(): void
    {
        $this->assertSame(
            ['a@hoya.co.mz', 'b@hoya.co.mz', 'c@hoya.co.mz'],
            ShiftReportEmailService::parseRecipients(" a@hoya.co.mz, b@hoya.co.mz;c@hoya.co.mz  not-an-email a@hoya.co.mz ")
        );
        $this->assertSame([], ShiftReportEmailService::parseRecipients(''));
    }

    public function test_shift_close_sends_emails_after_the_response_not_during_it(): void
    {
        $src = str_replace("\r\n", "\n", file_get_contents(app_path('Http/Controllers/PosShiftController.php')));
        preg_match('/public function close\(Request.*?\n    }\n/s', $src, $m);
        $this->assertNotEmpty($m);
        $this->assertStringContainsString('sendShiftEndEmailsAfterResponse($pos_shift)', $m[0]);
        $this->assertStringNotContainsString('ShiftEndLowStockReportService::sendForShift', $m[0]);

        preg_match('/private function sendShiftEndEmailsAfterResponse.*?\n    }\n/s', $src, $h);
        $this->assertStringContainsString('ShiftReportEmailService::afterShiftClosed', $h[0]);

        $svc = file_get_contents(app_path('Services/ShiftReportEmailService.php'));
        $this->assertStringContainsString('app()->terminating(', $svc);
        $this->assertStringContainsString('ShiftEndLowStockReportService::sendForShift', $svc);
        $pos = file_get_contents(app_path('Http/Controllers/PosController.php'));
        $this->assertStringContainsString('ShiftReportEmailService::afterShiftClosed($shift)', $pos);
        $this->assertStringNotContainsString('ShiftEndLowStockReportService::sendForShift', $pos);
    }

    public function test_terminating_callback_runs_only_after_the_response(): void
    {
        $ran = false;
        app()->terminating(function () use (&$ran) { $ran = true; });
        $this->assertFalse($ran);
        app()->terminate();
        $this->assertTrue($ran);
    }

    public function test_setting_box_exists_and_is_saved(): void
    {
        \Illuminate\Support\Facades\Schema::create('settings', function ($t) { $t->increments('id'); $t->string('name'); $t->text('value')->nullable(); $t->integer('created_by')->default(0); });
        $this->assertArrayHasKey(ShiftReportEmailService::SETTING, \App\Models\Utility::settings());
        $view = file_get_contents(resource_path('views/settings/company.blade.php'));
        $this->assertStringContainsString("Form::text('pos_shift_report_emails'", $view);
        $show = file_get_contents(resource_path('views/reports/product/store_check_show.blade.php'));
        $this->assertStringContainsString("'export' => 'xlsx'", $show);
    }
}
