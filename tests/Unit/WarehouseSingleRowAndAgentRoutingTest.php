<?php

namespace Tests\Unit;

use App\Models\PosPrintJob;
use App\Models\ProductService;
use App\Models\User;
use App\Models\Utility;
use App\Models\warehouse;
use App\Models\WarehouseProduct;
use App\Services\PosPrinterAgentService;
use Illuminate\Support\Facades\Auth;
use Illuminate\Support\Facades\Schema;
use Tests\TestCase;

/**
 * 1) One stock row per product per warehouse: a Row/Shelf location used to
 *    open a second row, so sales hit one row and Store Check showed the other
 *    (Mucho Mas never came down).
 * 2) Several Print Agent PCs on one branch: a PC only claims jobs for printers
 *    it has (was: "Printer not found on this PC: COZINHA").
 */
class WarehouseSingleRowAndAgentRoutingTest extends TestCase
{
    protected function setUp(): void
    {
        parent::setUp();

        Schema::create('users', function ($table) {
            $table->increments('id');
            $table->string('name')->nullable();
            $table->string('email')->nullable();
            $table->string('password')->nullable();
            $table->string('type')->nullable();
            $table->integer('created_by')->nullable();
            $table->integer('default_company_id')->nullable();
            $table->integer('is_enable_login')->default(1);
            $table->integer('is_active')->default(1);
            $table->integer('delete_status')->default(1);
            $table->timestamps();
        });
        Schema::create('warehouses', function ($table) {
            $table->bigIncrements('id');
            $table->string('name')->nullable();
            $table->integer('branch_id')->nullable();
            $table->string('address')->nullable();
            $table->string('city')->nullable();
            $table->string('city_zip')->nullable();
            $table->integer('created_by');
            $table->timestamps();
        });
        Schema::create('product_services', function ($table) {
            $table->bigIncrements('id');
            $table->string('name')->nullable();
            $table->string('sku')->nullable();
            $table->string('type')->nullable();
            $table->decimal('quantity', 12, 4)->default(0);
            $table->integer('category_id')->nullable();
            $table->integer('low_stock_threshold')->nullable();
            $table->integer('max_stock_threshold')->nullable();
            $table->integer('affect_stock')->default(1);
            $table->integer('allow_negative_stock')->default(0);
            $table->integer('batch_tracking')->default(0);
            $table->integer('identifier_tracking')->default(0);
            $table->integer('variants_enabled')->default(0);
            $table->integer('options_enabled')->default(0);
            $table->integer('created_by');
            $table->timestamps();
            $table->softDeletes();
        });
        Schema::create('warehouse_products', function ($table) {
            $table->bigIncrements('id');
            $table->integer('warehouse_id');
            $table->integer('product_id');
            $table->integer('product_variant_id')->nullable();
            $table->decimal('quantity', 12, 4)->default(0);
            $table->string('row_no')->nullable();
            $table->string('shelf_no')->nullable();
            $table->integer('created_by');
            $table->timestamps();
        });
        Schema::create('stock_reports', function ($table) {
            $table->bigIncrements('id');
            $table->integer('product_id');
            $table->decimal('quantity', 12, 4)->default(0);
            $table->string('type')->nullable();
            $table->integer('type_id')->nullable();
            $table->integer('warehouse_loss_id')->nullable();
            $table->string('description')->nullable();
            $table->integer('created_by');
            $table->timestamps();
        });
        Schema::create('product_option_items', function ($table) {
            $table->bigIncrements('id');
            $table->integer('parent_product_id')->nullable();
            $table->integer('option_product_id')->nullable();
            $table->string('option_group')->nullable();
            $table->integer('is_required')->default(0);
            $table->decimal('quantity', 12, 4)->default(0);
            $table->string('unit')->nullable();
            $table->integer('sort_order')->default(0);
            $table->integer('created_by')->nullable();
            $table->timestamps();
        });
        Schema::create('product_recipes', function ($table) {
            $table->bigIncrements('id');
            $table->integer('product_id')->nullable();
            $table->integer('ingredient_product_id')->nullable();
            $table->decimal('quantity', 12, 4)->default(0);
            $table->string('unit')->nullable();
            $table->integer('unit_id')->nullable();
            $table->integer('created_by')->nullable();
            $table->timestamps();
        });
        Schema::create('product_expiry_lots', function ($table) {
            $table->bigIncrements('id');
            $table->integer('product_id')->nullable();
            $table->integer('warehouse_id')->nullable();
            $table->decimal('quantity_remaining', 12, 4)->default(0);
            $table->integer('created_by')->nullable();
            $table->timestamps();
        });

        $user = new User();
        $user->name = 'Company';
        $user->email = 'company@example.com';
        $user->password = bcrypt('secret');
        $user->type = 'company';
        $user->save();
        Auth::login($user);

        Schema::create('pos_print_jobs', function ($table) {
            $table->bigIncrements('id');
            $table->integer('branch_id');
            $table->integer('created_by');
            $table->integer('pos_id')->nullable();
            $table->string('zone')->nullable();
            $table->string('system_printer_name')->nullable();
            $table->string('title')->nullable();
            $table->text('payload')->nullable();
            $table->string('status')->default('pending');
            $table->text('error_message')->nullable();
            $table->timestamp('claimed_at')->nullable();
            $table->string('claimed_by_machine', 100)->nullable();
            $table->timestamp('printed_at')->nullable();
            $table->timestamps();
        });
        Schema::create('pos_agent_printers', function ($table) {
            $table->bigIncrements('id');
            $table->integer('branch_id');
            $table->integer('created_by')->nullable();
            $table->string('system_name');
            $table->string('display_name')->nullable();
            $table->timestamp('last_seen_at')->nullable();
            $table->timestamps();
        });
        (include database_path('migrations/2026_12_27_190000_create_pos_agent_machine_printers_table.php'))->up();
    }

    private function product(string $name): ProductService
    {
        $p = new ProductService();
        $p->name = $name;
        $p->sku = 'SKU-' . $name;
        $p->type = 'product';
        $p->quantity = 0;
        $p->created_by = Auth::user()->creatorId();
        $p->save();

        return $p;
    }

    private function warehouseId(): int
    {
        $w = new warehouse();
        $w->name = 'BAR';
        $w->created_by = Auth::user()->creatorId();
        $w->save();

        return (int) $w->id;
    }

    /** Mucho Mas: stock added with a Row/Shelf must not open a second row. */
    public function test_adding_stock_with_a_location_keeps_one_row_per_warehouse(): void
    {
        $p = $this->product('Wine');
        $wh = $this->warehouseId();

        Utility::addWarehouseStock($p->id, 2, $wh);              // no location
        Utility::addWarehouseStock($p->id, 10, $wh, '2', 'B');   // with location
        Utility::addWarehouseStock($p->id, 3, $wh, '5', 'C');    // other location

        $rows = WarehouseProduct::where('product_id', $p->id)->where('warehouse_id', $wh)->get();
        $this->assertCount(1, $rows);
        $this->assertEquals(15.0, (float) $rows[0]->quantity);
        $this->assertSame('5', $rows[0]->row_no);
        $this->assertSame('C', $rows[0]->shelf_no);
    }

    /** Sales / Store Check adjustments now take from the stock that is shown. */
    public function test_sale_after_located_stock_add_reduces_the_same_row(): void
    {
        $p = $this->product('Wine2');
        $wh = $this->warehouseId();

        Utility::warehouse_quantity('plus', 1, $p->id, $wh);    // old row, no location
        Utility::warehouse_quantity('minus', 1, $p->id, $wh);   // sold → 0
        Utility::addWarehouseStock($p->id, 10, $wh, '2', 'B');
        Utility::warehouse_quantity('minus', 4, $p->id, $wh);   // sale

        $rows = WarehouseProduct::where('product_id', $p->id)->where('warehouse_id', $wh)->get();
        $this->assertCount(1, $rows);
        $this->assertEquals(6.0, (float) $rows[0]->quantity);
    }

    public function test_store_check_reads_warehouse_total_not_one_row(): void
    {
        $src = file_get_contents(app_path('Http/Controllers/ProductReportsController.php'));
        $this->assertSame(2, substr_count($src, "->selectRaw('product_id, SUM(quantity) as qty')"));
        $this->assertStringNotContainsString("->pluck('quantity', 'product_id')", $src);
    }

    private function job(string $printer): PosPrintJob
    {
        return PosPrintJob::create([
            'branch_id' => 41, 'created_by' => 1, 'zone' => 'kitchen',
            'system_printer_name' => $printer, 'title' => 't', 'payload' => [], 'status' => PosPrintJob::STATUS_PENDING,
        ]);
    }

    /** Several PCs run the agent: each takes only jobs for printers it has. */
    public function test_agent_pc_only_claims_jobs_for_its_own_printers(): void
    {
        PosPrinterAgentService::syncPrinters(41, 1, [['system_name' => 'COZINHA'], ['system_name' => 'XP-80']], 'POS01');
        PosPrinterAgentService::syncPrinters(41, 1, [['system_name' => 'Canon G2010 series'], ['system_name' => '\\\\Pos01\\xp-80']], 'DESKTOP-X');

        $kitchen = $this->job('COZINHA');
        $bar = $this->job('\\\\Pos01\\xp-80');
        $receipt = $this->job('XP-80');

        // "\\Pos01\xp-80" is plugged into POS01 (online): POS01 prints it directly,
        // not DESKTOP-X through the network share. DESKTOP-X has nothing else.
        $other = PosPrinterAgentService::claimPendingJobs(41, 1, 20, 'DESKTOP-X');
        $this->assertSame([], collect($other)->pluck('id')->all());
        $this->assertSame(PosPrintJob::STATUS_PENDING, $bar->fresh()->status);

        $pos01 = PosPrinterAgentService::claimPendingJobs(41, 1, 20, 'POS01');
        $this->assertEqualsCanonicalizing([$kitchen->id, $bar->id, $receipt->id], collect($pos01)->pluck('id')->all());
    }

    /** The printer's own PC went quiet for over a minute: the share PC takes over. */
    public function test_share_pc_takes_over_when_printer_pc_is_offline(): void
    {
        PosPrinterAgentService::syncPrinters(41, 1, [['system_name' => 'XP-80']], 'POS01');
        PosPrinterAgentService::syncPrinters(41, 1, [['system_name' => '\\\\Pos01\\xp-80']], 'DESKTOP-X');
        $bar = $this->job('\\\\Pos01\\xp-80');

        $this->assertSame([], PosPrinterAgentService::claimPendingJobs(41, 1, 20, 'DESKTOP-X'));

        \Illuminate\Support\Facades\DB::table('pos_agent_machine_printers')->where('machine_name', 'POS01')
            ->update(['last_seen_at' => now()->subSeconds(PosPrinterAgentService::MACHINE_ONLINE_SECONDS + 5)]);
        $got = PosPrinterAgentService::claimPendingJobs(41, 1, 20, 'DESKTOP-X');
        $this->assertSame([$bar->id], collect($got)->pluck('id')->all());
    }

    /** Asking for jobs keeps a PC online (not only the 5-minute printer sync). */
    public function test_polling_keeps_pc_online(): void
    {
        PosPrinterAgentService::syncPrinters(41, 1, [['system_name' => 'XP-80']], 'POS01');
        \Illuminate\Support\Facades\DB::table('pos_agent_machine_printers')->where('machine_name', 'POS01')->update(['last_seen_at' => now()->subMinutes(4)]);
        PosPrinterAgentService::claimPendingJobs(41, 1, 20, 'POS01');
        $seen = \Illuminate\Support\Facades\DB::table('pos_agent_machine_printers')->where('machine_name', 'POS01')->value('last_seen_at');
        $this->assertTrue(\Carbon\Carbon::parse($seen)->gt(now()->subSeconds(5)));
    }

    public function test_printer_rank(): void
    {
        $this->assertSame(3, PosPrinterAgentService::machinePrinterRank(['XP-80', 'COZINHA'], 'POS01', '\\\\Pos01\\xp-80'));
        $this->assertSame(2, PosPrinterAgentService::machinePrinterRank(['\\\\Pos01\\xp-80'], 'DESKTOP-X', '\\\\Pos01\\xp-80'));
        $this->assertSame(1, PosPrinterAgentService::machinePrinterRank(['XP-80'], 'LAPTOP', '\\\\Pos01\\xp-80'));
        $this->assertSame(0, PosPrinterAgentService::machinePrinterRank(['Canon'], 'LAPTOP', 'COZINHA'));
    }

    /** Share only, and no PC online has the exact name: the share PC prints it. */
    public function test_share_pc_prints_when_no_exact_printer_pc_is_online(): void
    {
        PosPrinterAgentService::syncPrinters(41, 1, [['system_name' => 'XP-80']], 'POS01');
        \Illuminate\Support\Facades\DB::table('pos_agent_machine_printers')->where('machine_name', 'POS01')->update(['last_seen_at' => now()->subHour()]);
        PosPrinterAgentService::syncPrinters(41, 1, [['system_name' => '\\\\Pos01\\xp-80']], 'LAPTOP');

        $receipt = $this->job('XP-80');
        $got = PosPrinterAgentService::claimPendingJobs(41, 1, 20, 'LAPTOP');
        $this->assertSame([$receipt->id], collect($got)->pluck('id')->all());
    }

    public function test_printer_names_match_like_the_agent(): void
    {
        $this->assertTrue(PosPrinterAgentService::machineHasPrinter(['XP-80'], '\\\\Pos01\\xp-80'));
        $this->assertTrue(PosPrinterAgentService::machineHasPrinter(['cozinha'], 'COZINHA'));
        $this->assertFalse(PosPrinterAgentService::machineHasPrinter(['Canon G2010 series', 'POS-80C'], 'COZINHA'));
    }

    /** A PC that never synced (old agent) still takes every job, as before. */
    public function test_unknown_pc_takes_jobs_as_before(): void
    {
        $j = $this->job('COZINHA');
        $got = PosPrinterAgentService::claimPendingJobs(41, 1, 20, 'NEW-PC');
        $this->assertSame([$j->id], collect($got)->pluck('id')->all());

        $j2 = $this->job('COZINHA');
        $got = PosPrinterAgentService::claimPendingJobs(41, 1, 20, null);
        $this->assertSame([$j2->id], collect($got)->pluck('id')->all());
    }

    /** A new sync replaces the PC's list (printer removed → no more jobs). */
    public function test_resync_replaces_machine_printer_list(): void
    {
        PosPrinterAgentService::syncPrinters(41, 1, [['system_name' => 'COZINHA']], 'PC1');
        PosPrinterAgentService::syncPrinters(41, 1, [['system_name' => 'XP-80']], 'PC1');
        $this->assertSame(['XP-80'], PosPrinterAgentService::machinePrinterNames(41, 'PC1'));
    }
}