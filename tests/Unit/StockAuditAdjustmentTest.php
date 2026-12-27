<?php

namespace Tests\Unit;

use App\Models\ProductService;
use App\Models\StockAudit;
use App\Models\StockAuditLine;
use App\Models\User;
use App\Services\StockAuditAdjustmentService;
use Illuminate\Support\Facades\Auth;
use Illuminate\Support\Facades\DB;
use Illuminate\Support\Facades\Schema;
use Spatie\Permission\PermissionRegistrar;
use Tests\TestCase;

/**
 * Client feedback (Hoya Hoya, 2026-12-14): a saved Store Check never
 * changed the stock. Applying it now adds/removes each counted difference
 * in the store check's warehouse, logs a stock adjustment, and can be
 * done once only.
 */
class StockAuditAdjustmentTest extends TestCase
{
    private User $company;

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
            $table->timestamps();
        });
        foreach (['permissions', 'roles'] as $t) {
            Schema::create($t, function ($table) {
                $table->increments('id');
                $table->string('name');
                $table->string('guard_name');
                $table->timestamps();
            });
        }
        Schema::create('role_has_permissions', function ($table) {
            $table->unsignedInteger('permission_id');
            $table->unsignedInteger('role_id');
        });
        Schema::create('model_has_roles', function ($table) {
            $table->unsignedInteger('role_id');
            $table->string('model_type');
            $table->unsignedInteger('model_id');
        });
        Schema::create('model_has_permissions', function ($table) {
            $table->unsignedInteger('permission_id');
            $table->string('model_type');
            $table->unsignedInteger('model_id');
        });
        Schema::create('product_services', function ($table) {
            $table->increments('id');
            $table->string('name')->nullable();
            $table->string('sku')->nullable();
            $table->string('type')->nullable();
            $table->decimal('quantity', 15, 4)->default(0);
            $table->boolean('allow_negative_stock')->default(false);
            $table->boolean('variants_enabled')->default(false);
            $table->boolean('batch_tracking')->default(false);
            $table->boolean('identifier_tracking')->default(false);
            $table->integer('created_by')->nullable();
            $table->softDeletes();
            $table->timestamps();
        });
        Schema::create('warehouses', function ($table) {
            $table->increments('id');
            $table->string('name')->nullable();
            $table->integer('created_by')->nullable();
            $table->timestamps();
        });
        Schema::create('warehouse_products', function ($table) {
            $table->increments('id');
            $table->integer('warehouse_id');
            $table->integer('product_id');
            $table->integer('product_variant_id')->nullable();
            $table->decimal('quantity', 15, 4)->default(0);
            $table->string('row_no')->nullable();
            $table->string('shelf_no')->nullable();
            $table->integer('created_by')->nullable();
            $table->timestamps();
        });
        Schema::create('stock_reports', function ($table) {
            $table->increments('id');
            $table->integer('product_id')->nullable();
            $table->decimal('quantity', 15, 4)->default(0);
            $table->string('type')->nullable();
            $table->integer('type_id')->nullable();
            $table->integer('warehouse_loss_id')->nullable();
            $table->text('description')->nullable();
            $table->integer('created_by')->nullable();
            $table->timestamps();
        });
        Schema::create('product_expiry_lots', function ($table) {
            $table->increments('id');
            $table->integer('product_id');
            $table->integer('warehouse_id')->nullable();
            $table->integer('purchase_id')->nullable();
            $table->integer('purchase_product_id')->nullable();
            $table->string('source')->nullable();
            $table->string('batch_no')->nullable();
            $table->date('mfg_date')->nullable();
            $table->date('expiry_date')->nullable();
            $table->decimal('quantity_in', 15, 4)->default(0);
            $table->decimal('quantity_remaining', 15, 4)->default(0);
            $table->integer('created_by')->nullable();
            $table->timestamps();
        });
        Schema::create('stock_audits', function ($table) {
            $table->increments('id');
            $table->integer('created_by');
            $table->integer('warehouse_id');
            $table->date('check_date')->nullable();
            $table->string('period_type')->default('all');
            $table->date('period_start')->nullable();
            $table->date('period_end')->nullable();
            $table->text('notes')->nullable();
            $table->timestamp('applied_at')->nullable();
            $table->unsignedBigInteger('applied_by')->nullable();
            $table->timestamps();
        });
        Schema::create('stock_audit_lines', function ($table) {
            $table->increments('id');
            $table->integer('stock_audit_id');
            $table->integer('product_id');
            $table->string('product_name')->nullable();
            $table->string('sku')->nullable();
            $table->integer('category_id')->nullable();
            $table->string('row_no')->nullable();
            $table->string('shelf_no')->nullable();
            $table->decimal('system_quantity', 15, 4)->default(0);
            $table->decimal('physical_quantity', 15, 4)->nullable();
            $table->decimal('difference', 15, 4)->nullable();
            $table->decimal('adjusted_quantity', 15, 4)->nullable();
            $table->timestamps();
        });

        app(PermissionRegistrar::class)->forgetCachedPermissions();

        $this->company = User::create(['name' => 'Hoya', 'type' => 'company', 'created_by' => 0]);
        Auth::login($this->company);

        DB::table('warehouses')->insert([
            ['id' => 52, 'name' => 'BAR', 'created_by' => $this->company->id],
            ['id' => 54, 'name' => 'BEBIDAS', 'created_by' => $this->company->id],
        ]);
        DB::table('product_services')->insert([
            ['id' => 88, 'name' => 'Agua 1.5L', 'type' => 'product', 'quantity' => 437, 'created_by' => $this->company->id],
            ['id' => 89, 'name' => 'Sprite', 'type' => 'product', 'quantity' => 171, 'created_by' => $this->company->id],
            ['id' => 90, 'name' => 'Vinho (lote)', 'type' => 'product', 'quantity' => 10, 'created_by' => $this->company->id],
        ]);
        // Agua 1.5L has no row in BEBIDAS at all (as on live); Sprite has 171.
        DB::table('warehouse_products')->insert([
            ['warehouse_id' => 52, 'product_id' => 88, 'quantity' => 437, 'created_by' => $this->company->id],
            ['warehouse_id' => 54, 'product_id' => 89, 'quantity' => 171, 'created_by' => $this->company->id],
            ['warehouse_id' => 54, 'product_id' => 90, 'quantity' => 10, 'created_by' => $this->company->id],
        ]);
        DB::table('product_services')->where('id', 90)->update(['batch_tracking' => true]);
        // Vinho (lote): two batches in BEBIDAS, 6 (expires first) + 4.
        DB::table('product_expiry_lots')->insert([
            ['product_id' => 90, 'warehouse_id' => 54, 'batch_no' => 'A', 'expiry_date' => '2099-01-01', 'quantity_in' => 6, 'quantity_remaining' => 6, 'created_by' => $this->company->id],
            ['product_id' => 90, 'warehouse_id' => 54, 'batch_no' => 'B', 'expiry_date' => '2099-06-01', 'quantity_in' => 4, 'quantity_remaining' => 4, 'created_by' => $this->company->id],
        ]);
    }

    protected function tearDown(): void
    {
        foreach (['product_expiry_lots', 'stock_audit_lines', 'stock_audits', 'stock_reports', 'warehouse_products', 'warehouses', 'product_services', 'model_has_permissions', 'model_has_roles', 'role_has_permissions', 'roles', 'permissions', 'users'] as $table) {
            Schema::dropIfExists($table);
        }

        parent::tearDown();
    }

    private function makeAudit(): StockAudit
    {
        $audit = StockAudit::create([
            'created_by' => $this->company->id, 'warehouse_id' => 54,
            'check_date' => '2026-12-13', 'period_type' => 'all',
        ]);
        foreach ([
            [88, 'Agua 1.5L', 0, 180, 180],
            [89, 'Sprite', 171, 72, -99],
            [90, 'Vinho (lote)', 10, 8, -2],
        ] as [$pid, $name, $sys, $phys, $diff]) {
            StockAuditLine::create([
                'stock_audit_id' => $audit->id, 'product_id' => $pid, 'product_name' => $name,
                'system_quantity' => $sys, 'physical_quantity' => $phys, 'difference' => $diff,
            ]);
        }

        return $audit;
    }

    private function warehouseQty(int $warehouseId, int $productId): float
    {
        return (float) DB::table('warehouse_products')->where('warehouse_id', $warehouseId)->where('product_id', $productId)->sum('quantity');
    }

    public function test_apply_moves_each_difference_into_the_warehouse_stock(): void
    {
        $audit = $this->makeAudit();

        $result = app(StockAuditAdjustmentService::class)->apply($audit, $this->company);

        // Batch-tracked products are adjusted too (Ginger Ale was skipped before).
        $this->assertSame(3, $result['adjusted']);
        $this->assertSame([], $result['skipped']);

        // BEBIDAS now matches the count; BAR is untouched.
        $this->assertSame(180.0, $this->warehouseQty(54, 88));
        $this->assertSame(72.0, $this->warehouseQty(54, 89));
        $this->assertSame(437.0, $this->warehouseQty(52, 88));
        $this->assertSame(8.0, $this->warehouseQty(54, 90), 'batch-tracked product adjusted');
        // The 2 missing came off the batch that expires first.
        $this->assertSame(4.0, (float) DB::table('product_expiry_lots')->where('batch_no', 'A')->value('quantity_remaining'));
        $this->assertSame(4.0, (float) DB::table('product_expiry_lots')->where('batch_no', 'B')->value('quantity_remaining'));

        // Product totals follow the warehouse change.
        $this->assertSame(617.0, (float) ProductService::find(88)->quantity);
        $this->assertSame(72.0, (float) ProductService::find(89)->quantity);

        // Stock history records each adjustment against the store check.
        $reports = DB::table('stock_reports')->where('type', 'stock_adjustment')->where('type_id', $audit->id)->get();
        $this->assertCount(3, $reports);
        $this->assertSame(180.0, (float) $reports->firstWhere('product_id', 88)->quantity);
        $this->assertSame(-99.0, (float) $reports->firstWhere('product_id', 89)->quantity);

        $audit->refresh();
        $this->assertNotNull($audit->applied_at);
        $this->assertSame($this->company->id, (int) $audit->applied_by);
        $this->assertSame(180.0, (float) StockAuditLine::where('product_id', 88)->value('adjusted_quantity'));
        $this->assertSame(-2.0, (float) StockAuditLine::where('product_id', 90)->value('adjusted_quantity'));
    }

    public function test_batch_product_counted_higher_gets_a_store_check_batch(): void
    {
        $audit = StockAudit::create([
            'created_by' => $this->company->id, 'warehouse_id' => 54,
            'check_date' => '2026-12-24', 'period_type' => 'all',
        ]);
        StockAuditLine::create([
            'stock_audit_id' => $audit->id, 'product_id' => 90, 'product_name' => 'Vinho (lote)',
            'system_quantity' => 10, 'physical_quantity' => 13, 'difference' => 3,
        ]);

        app(StockAuditAdjustmentService::class)->apply($audit, $this->company);

        $this->assertSame(13.0, $this->warehouseQty(54, 90));
        $lot = DB::table('product_expiry_lots')->where('source', 'store_check')->first();
        $this->assertNotNull($lot);
        $this->assertSame('SC#' . $audit->id, $lot->batch_no);
        $this->assertSame(3.0, (float) $lot->quantity_remaining);
        $this->assertSame(54, (int) $lot->warehouse_id);
    }

    public function test_sales_after_the_count_are_kept(): void
    {
        $audit = $this->makeAudit();
        // 10 Sprites sold in BEBIDAS after the count (171 -> 161).
        DB::table('warehouse_products')->where('warehouse_id', 54)->where('product_id', 89)->update(['quantity' => 161]);

        app(StockAuditAdjustmentService::class)->apply($audit, $this->company);

        // Counted 72, minus the 10 sold since: 62.
        $this->assertSame(62.0, $this->warehouseQty(54, 89));
    }

    public function test_a_store_check_can_be_applied_once_only(): void
    {
        $audit = $this->makeAudit();
        $service = app(StockAuditAdjustmentService::class);
        $service->apply($audit, $this->company);

        try {
            $service->apply($audit->fresh(), $this->company);
            $this->fail('Second apply should be refused.');
        } catch (\RuntimeException $e) {
            $this->assertStringContainsString('already applied', $e->getMessage());
        }

        $this->assertSame(180.0, $this->warehouseQty(54, 88));
        $this->assertSame(3, DB::table('stock_reports')->where('type', 'stock_adjustment')->count());
    }

    public function test_user_without_stock_rights_cannot_apply(): void
    {
        $cashier = User::create(['name' => 'Sonia', 'type' => 'Cashier', 'created_by' => $this->company->id]);

        $this->assertFalse(StockAuditAdjustmentService::canApply($cashier));
        $this->assertTrue(StockAuditAdjustmentService::canApply($this->company));
    }
}
