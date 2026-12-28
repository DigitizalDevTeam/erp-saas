<?php

namespace Tests\Unit;

use App\Models\PosAgentPrinter;
use App\Models\PosBranchPrintConfig;
use App\Services\PosPrinterAgentService;
use Illuminate\Http\Request;
use Illuminate\Support\Facades\Schema;
use Tests\TestCase;

/**
 * Danilo: "changing the printer on one PC changes it on all PCs".
 * 1) Each POS PC (browser, cookie pos_device_key) may have its own printers
 *    on top of the branch setup; other PCs keep the branch printers.
 * 2) The agent heartbeat offers the latest agent (version, url, sha256,
 *    size) for the 1.4.0 update popup.
 */
class PosDevicePrintersAndAgentUpdateTest extends TestCase
{
    private const KEY_A = 'aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa';
    private const KEY_B = 'bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb';

    protected function setUp(): void
    {
        parent::setUp();
        Schema::create('pos_agent_printers', function ($t) {
            $t->bigIncrements('id');
            $t->integer('branch_id');
            $t->integer('created_by')->nullable();
            $t->string('system_name');
            $t->string('display_name')->nullable();
            $t->timestamp('last_seen_at')->nullable();
            $t->timestamps();
        });
        Schema::create('pos_branch_print_configs', function ($t) {
            $t->bigIncrements('id');
            $t->integer('branch_id');
            $t->integer('created_by');
            $t->integer('kitchen_printer_id')->nullable();
            $t->integer('bar_printer_id')->nullable();
            $t->integer('default_printer_id')->nullable();
            $t->boolean('use_print_agent_for_invoice')->default(true);
            $t->boolean('save_image_when_offline')->default(false);
            $t->timestamps();
        });
        (include database_path('migrations/2026_12_29_100000_create_pos_device_print_configs_table.php'))->up();

        foreach ([1 => 'COZINHA', 2 => 'XP-80', 3 => 'POS-80C', 4 => 'XP-80 BAR PC'] as $id => $name) {
            PosAgentPrinter::create(['branch_id' => 41, 'created_by' => 79, 'system_name' => $name, 'display_name' => $name]);
        }
        PosBranchPrintConfig::create([
            'branch_id' => 41, 'created_by' => 79,
            'kitchen_printer_id' => 1, 'bar_printer_id' => 2, 'default_printer_id' => 2,
        ]);
    }

    private function onDevice(?string $key): void
    {
        $req = Request::create('/pos-restaurant', 'GET', [], $key ? [PosPrinterAgentService::DEVICE_COOKIE => $key] : []);
        $this->app->instance('request', $req);
    }

    public function test_pc_with_own_printers_uses_them_other_pcs_keep_branch_printers(): void
    {
        // PC A: its own receipt printer only.
        PosPrinterAgentService::saveDeviceConfig(41, 79, self::KEY_A, 'Bar PC', null, null, 3);

        $this->onDevice(self::KEY_A);
        $a = PosPrinterAgentService::getConfig(41, 79);
        $this->assertSame(3, (int) $a->default_printer_id, 'PC A receipt printer');
        $this->assertSame(1, (int) $a->kitchen_printer_id, 'kitchen stays the branch one');
        $this->assertSame(2, (int) $a->bar_printer_id);

        $this->onDevice(self::KEY_B);
        $this->assertSame(2, (int) PosPrinterAgentService::getConfig(41, 79)->default_printer_id, 'PC B unchanged');

        $this->onDevice(null);
        $this->assertSame(2, (int) PosPrinterAgentService::getConfig(41, 79)->default_printer_id, 'no cookie: branch');

        // The branch setup itself was not touched.
        $this->assertSame(2, (int) PosBranchPrintConfig::first()->default_printer_id);
        $this->assertSame(2, (int) PosPrinterAgentService::getBranchConfig(41, 79)->default_printer_id);
    }

    public function test_receipt_job_goes_to_this_pcs_printer(): void
    {
        Schema::create('pos_print_jobs', function ($t) {
            $t->bigIncrements('id');
            $t->integer('branch_id');
            $t->integer('created_by');
            $t->integer('pos_id')->nullable();
            $t->string('zone')->nullable();
            $t->string('system_printer_name')->nullable();
            $t->string('title')->nullable();
            $t->text('payload')->nullable();
            $t->string('status')->default('pending');
            $t->text('error_message')->nullable();
            $t->timestamp('claimed_at')->nullable();
            $t->timestamp('printed_at')->nullable();
            $t->timestamps();
        });
        PosPrinterAgentService::saveDeviceConfig(41, 79, self::KEY_A, 'Bar PC', null, null, 4);

        $this->onDevice(self::KEY_A);
        $job = PosPrinterAgentService::enqueueReceiptJob(41, 79, null, ['lines' => []], 'Receipt');
        $this->assertSame('XP-80 BAR PC', $job->system_printer_name);

        $this->onDevice(self::KEY_B);
        $job = PosPrinterAgentService::enqueueReceiptJob(41, 79, null, ['lines' => []], 'Receipt');
        $this->assertSame('XP-80', $job->system_printer_name);
    }

    public function test_job_records_which_pc_took_it(): void
    {
        Schema::create('pos_print_jobs', function ($t) {
            $t->bigIncrements('id');
            $t->integer('branch_id');
            $t->integer('created_by');
            $t->integer('pos_id')->nullable();
            $t->string('zone')->nullable();
            $t->string('system_printer_name')->nullable();
            $t->string('title')->nullable();
            $t->text('payload')->nullable();
            $t->string('status')->default('pending');
            $t->text('error_message')->nullable();
            $t->timestamp('claimed_at')->nullable();
            $t->timestamp('printed_at')->nullable();
            $t->timestamps();
        });
        (include database_path('migrations/2026_12_29_110000_add_claimed_by_machine_to_pos_print_jobs.php'))->up();
        (new \ReflectionProperty(PosPrinterAgentService::class, 'hasClaimedBy'))->setValue(null, null);

        $this->onDevice(null);
        $job = PosPrinterAgentService::enqueueReceiptJob(41, 79, null, ['lines' => []], 'Bill');
        PosPrinterAgentService::claimPendingJobs(41, 79, 20, 'POS01');
        $this->assertSame('POS01', $job->fresh()->claimed_by_machine);
    }
    public function test_no_printer_chosen_means_back_to_branch_printers(): void
    {
        PosPrinterAgentService::saveDeviceConfig(41, 79, self::KEY_A, 'POS01', null, null, 3);
        $d = PosPrinterAgentService::saveDeviceConfig(41, 79, self::KEY_A, 'POS01', null, null, null);
        $this->assertFalse($d->use_own_printers);

        $this->onDevice(self::KEY_A);
        $this->assertSame(2, (int) PosPrinterAgentService::getConfig(41, 79)->default_printer_id);
    }

    public function test_printer_of_another_branch_is_refused(): void
    {
        $other = PosAgentPrinter::create(['branch_id' => 99, 'created_by' => 79, 'system_name' => 'OTHER']);
        $d = PosPrinterAgentService::saveDeviceConfig(41, 79, self::KEY_A, 'PC', $other->id, null, null);
        $this->assertNull($d->kitchen_printer_id);
        $this->assertFalse($d->use_own_printers);
    }

    public function test_device_key_is_created_once_and_must_look_valid(): void
    {
        $this->onDevice('not-a-key');
        $this->assertNull(PosPrinterAgentService::currentDeviceKey());
        $key = PosPrinterAgentService::currentDeviceKey(true);
        $this->assertMatchesRegularExpression('/^[a-f0-9]{32}$/', $key);
        $this->assertSame($key, PosPrinterAgentService::currentDeviceKey(true), 'same key in the same request');
    }

    public function test_settings_window_has_this_pc_option(): void
    {
        $view = file_get_contents(resource_path('views/partials/printer-settings-modal.blade.php'));
        $this->assertStringContainsString('printer-settings-scope-device', $view);
        $this->assertStringContainsString("scope: printerScope()", $view);
        $ctl = file_get_contents(app_path('Http/Controllers/PosPrinterAgentController.php'));
        $this->assertStringContainsString("input('scope') === 'device'", $ctl);
        $this->assertStringContainsString('getBranchConfig($branchId, $creatorId)', $ctl);
    }

    public function test_heartbeat_offers_the_update_with_checksum(): void
    {
        $dir = public_path('downloads/print-agent-test');
        @mkdir($dir, 0777, true);
        file_put_contents($dir . '/Agent.msi', 'fake-msi-bytes');
        config(['printer_agent.version' => '9.9.9', 'printer_agent.file' => 'downloads/print-agent-test/Agent.msi']);
        try {
            $info = PosPrinterAgentService::agentUpdateInfo();
            $this->assertSame('9.9.9', $info['version']);
            $this->assertSame(hash('sha256', 'fake-msi-bytes'), $info['sha256']);
            $this->assertSame(14, $info['size']);
            $this->assertStringContainsString('Agent.msi?v=9.9.9', $info['url']);
        } finally {
            @unlink($dir . '/Agent.msi');
            @rmdir($dir);
        }

        config(['printer_agent.file' => 'downloads/missing.msi']);
        $this->assertNull(PosPrinterAgentService::agentUpdateInfo());

        $api = file_get_contents(app_path('Http/Controllers/PosPrinterAgentApiController.php'));
        $this->assertStringContainsString("'update' => PosPrinterAgentService::agentUpdateInfo()", $api);
    }

    public function test_agent_source_has_update_popup_and_check(): void
    {
        $upd = file_get_contents(base_path('printer-agent/AgentUpdater.cs'));
        $this->assertStringContainsString('SHA256.HashDataAsync', $upd);
        $this->assertStringContainsString('msiexec /i', $upd);
        $this->assertStringContainsString('--tray', $upd);
        $main = file_get_contents(base_path('printer-agent/MainForm.cs'));
        $this->assertStringContainsString('HandleUpdateOffer(info.Update)', $main);
        $this->assertStringContainsString('AddHours(4)', $main);
        $this->assertStringContainsString('while (_busy', $main);
        $api = file_get_contents(base_path('printer-agent/ApiClient.cs'));
        $this->assertStringContainsString('public AgentUpdateInfo? Update', $api);
    }
}
