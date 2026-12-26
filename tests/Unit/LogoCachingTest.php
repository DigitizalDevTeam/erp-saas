<?php

namespace Tests\Unit;

use App\Models\Utility;
use App\Services\PosPrinterAgentService;
use Tests\TestCase;

/**
 * Live server slowness, 2026-12-26:
 * - favicon/logos had "?time()" in their URL, so every page downloaded
 *   them again (a 1.3 MB favicon on each page);
 * - the Print Agent logo was fetched from the site's own URL on every
 *   heartbeat, as storage/pos_logo was not among the local paths.
 */
class LogoCachingTest extends TestCase
{
    private array $made = [];

    protected function tearDown(): void
    {
        foreach ($this->made as $f) {
            @unlink($f);
        }

        parent::tearDown();
    }

    private function file(string $path, string $bytes): string
    {
        @mkdir(dirname($path), 0777, true);
        file_put_contents($path, $bytes);
        $this->made[] = $path;

        return $path;
    }

    public function test_logo_version_is_the_file_time_and_stays_the_same(): void
    {
        $path = $this->file(base_path('storage/uploads/logo/zz-test-favicon.png'), 'png');
        touch($path, 1798000000);
        clearstatcache();

        $this->assertSame('1798000000', Utility::logoVersion('zz-test-favicon.png'));
        sleep(1);
        $this->assertSame('1798000000', Utility::logoVersion('zz-test-favicon.png'), 'same on the next page');

        touch($path, 1798000500);
        clearstatcache();
        $this->assertSame('1798000500', Utility::logoVersion('zz-test-favicon.png'), 'new upload -> new URL');
    }

    public function test_logo_version_without_local_file_is_daily(): void
    {
        $this->assertSame(date('Ymd'), Utility::logoVersion('does-not-exist.png'));
        $this->assertSame(date('Ymd'), Utility::logoVersion('../.env'));
        $this->assertSame(date('Ymd'), Utility::logoVersion(null));
    }

    public function test_print_agent_logo_is_read_from_storage_folder(): void
    {
        $this->file(storage_path('pos_logo/zz_test_pos_logo.png'), 'LOGO-BYTES');

        $read = new \ReflectionMethod(PosPrinterAgentService::class, 'readLogoFileBytes');
        $read->setAccessible(true);

        $this->assertSame('LOGO-BYTES', $read->invoke(null, 'pos_logo/zz_test_pos_logo.png'));
    }

    public function test_layouts_no_longer_use_time_on_logo_urls(): void
    {
        foreach ([
            'resources/views/layouts/admin.blade.php',
            'resources/views/layouts/auth.blade.php',
            'resources/views/partials/admin/menu.blade.php',
            'resources/views/pos/index-restaurant.blade.php',
            'resources/views/pos/pin-entry.blade.php',
        ] as $view) {
            $this->assertStringNotContainsString("'?' . time()", file_get_contents(base_path($view)), $view);
        }
    }
}
