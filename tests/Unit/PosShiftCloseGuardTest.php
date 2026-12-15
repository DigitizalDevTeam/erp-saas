<?php

namespace Tests\Unit;

use Tests\TestCase;

/**
 * Hoya Hoya, 2026-12-15: a shift was closed with three unpaid tables and
 * their orders vanished from the table screen. Every code path that closes
 * a POS shift must ask PosShiftOpenTablesService::closeBlockedReason()
 * first. This test finds those paths in app/, so a new close button that
 * forgets the check fails here.
 */
class PosShiftCloseGuardTest extends TestCase
{
    public function test_every_pos_shift_close_checks_for_open_tables(): void
    {
        $found = 0;
        $iterator = new \RecursiveIteratorIterator(new \RecursiveDirectoryIterator(app_path()));
        foreach ($iterator as $file) {
            if (! $file->isFile() || $file->getExtension() !== 'php') {
                continue;
            }
            $code = str_replace("\r\n", "\n", file_get_contents($file->getPathname()));
            if (! preg_match_all('/->status\s*=\s*\\\\?(?:App\\\\Models\\\\)?PosShift::STATUS_CLOSED\s*;/', $code, $m, PREG_OFFSET_CAPTURE)) {
                continue;
            }
            foreach ($m[0] as [$text, $offset]) {
                $found++;
                $before = substr($code, 0, $offset);
                // Start of the enclosing named method (skip closures).
                preg_match_all('/function\s+[A-Za-z_]\w*\s*\(/', $before, $fns, PREG_OFFSET_CAPTURE);
                $this->assertNotEmpty($fns[0]);
                $body = substr($before, end($fns[0])[1]);
                $this->assertStringContainsString(
                    'closeBlockedReason(',
                    $body,
                    basename($file->getPathname()) . ' closes a POS shift without checking for open tables: ' . strtok(substr($body, 0, 120), "\n")
                );
            }
        }

        // PosShiftController close + close-all, POS screen closing balance, night audit.
        $this->assertGreaterThanOrEqual(4, $found);
    }

    public function test_closing_balance_form_on_pos_screen_is_also_blocked(): void
    {
        $code = file_get_contents(app_path('Http/Controllers/PosController.php'));
        $start = strpos($code, 'public function add_closing_balance(');
        $end = strpos($code, 'public function save_closing_balance(');
        $this->assertStringContainsString('closeBlockedReason(', substr($code, $start, $end - $start));

        $shiftCtl = file_get_contents(app_path('Http/Controllers/PosShiftController.php'));
        $s = strpos($shiftCtl, 'public function closeForm(');
        $this->assertStringContainsString('closeBlockedReason(', substr($shiftCtl, $s, 1500));
    }

    public function test_table_bill_refuses_unsent_items(): void
    {
        $code = file_get_contents(app_path('Http/Controllers/PosController.php'));
        $s = strpos($code, 'public function billView(');
        $body = substr($code, $s, 12000);
        $this->assertStringContainsString("empty(\$entry['pos_line_id'])", $body);
        $this->assertStringContainsString('These items were not sent yet', $body);
    }

    public function test_transfer_uses_the_source_shift_tables_and_reports_errors(): void
    {
        $view = file_get_contents(resource_path('views/pos_shift/show.blade.php'));
        $this->assertStringContainsString('transferableTables($pos_shift)', $view);

        $ctl = file_get_contents(app_path('Http/Controllers/PosShiftController.php'));
        $s = strpos($ctl, 'public function transferTables(');
        $body = substr($ctl, $s, 3000);
        $this->assertStringContainsString('->transfer($fromShift, $toShift, $tableIds)', $body);
        $this->assertStringContainsString('catch (\RuntimeException $e)', $body);
        $this->assertStringContainsString('STATUS_OPEN', $body, 'both shifts must be open');
    }
}
