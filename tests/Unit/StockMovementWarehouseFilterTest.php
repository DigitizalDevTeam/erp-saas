<?php

namespace Tests\Unit;

use App\Models\ProductService;
use App\Models\User;
use App\Models\Utility;
use App\Models\warehouse;
use App\Services\StockReportWarehouseResolver;
use Illuminate\Http\Request;
use Illuminate\Support\Facades\Auth;
use Illuminate\Support\Facades\DB;
use Illuminate\Support\Facades\Schema;
use Tests\TestCase;

/**
 * Product transactions: every stock movement records its warehouse, and the
 * report can be filtered by warehouse (Danilo: "we need to have the warehouse").
 */
class StockMovementWarehouseFilterTest extends TestCase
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
            $table->unsignedBigInteger('warehouse_id')->nullable();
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

        Schema::create('warehouse_transfers', function ($table) {
            $table->bigIncrements('id');
            $table->integer('from_warehouse');
            $table->integer('to_warehouse');
            $table->integer('product_id');
            $table->decimal('quantity', 12, 4)->default(0);
            $table->date('date')->nullable();
            $table->integer('created_by');
            $table->timestamps();
        });
        StockReportWarehouseResolver::forget();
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

    private function wh(string $name): int
    {
        $w = new warehouse();
        $w->name = $name;
        $w->created_by = Auth::user()->creatorId();
        $w->save();

        return (int) $w->id;
    }

    public function test_sale_movement_records_the_warehouse_it_came_from(): void
    {
        $p = $this->product('Beer');
        $bar = $this->wh('BAR');
        Utility::addWarehouseStock($p->id, 10, $bar);
        Utility::warehouse_quantity('minus', 1, $p->id, $bar);
        Utility::addProductStock($p->id, 1, 'pos', '1 sold', 77);

        $this->assertSame($bar, (int) DB::table('stock_reports')->where('type', 'pos')->value('warehouse_id'));
    }

    public function test_no_warehouse_borrowed_from_another_product(): void
    {
        $a = $this->product('A');
        $b = $this->product('B');
        $bar = $this->wh('BAR');
        Utility::addWarehouseStock($a->id, 5, $bar);
        Utility::addProductStock($b->id, 1, 'manually', 'x', 0);

        $this->assertNull(DB::table('stock_reports')->where('product_id', $b->id)->value('warehouse_id'));
    }

    public function test_transfer_movements_use_from_and_to_warehouse(): void
    {
        $p = $this->product('Gin');
        $from = $this->wh('BEBIDAS');
        $to = $this->wh('BAR');
        $tid = DB::table('warehouse_transfers')->insertGetId(['from_warehouse' => $from, 'to_warehouse' => $to, 'product_id' => $p->id, 'quantity' => 6, 'created_by' => Auth::user()->creatorId()]);
        Utility::addProductStock($p->id, 6, 'transfer_out', 'out', $tid);
        Utility::addProductStock($p->id, 6, 'transfer_in', 'in', $tid);

        $this->assertSame($from, (int) DB::table('stock_reports')->where('type', 'transfer_out')->value('warehouse_id'));
        $this->assertSame($to, (int) DB::table('stock_reports')->where('type', 'transfer_in')->value('warehouse_id'));
    }

    public function test_transactions_report_filters_by_warehouse(): void
    {
        $p = $this->product('Cappy');
        $bar = $this->wh('BAR');
        $beb = $this->wh('BEBIDAS');
        Utility::addWarehouseStock($p->id, 10, $bar);
        Utility::addProductStock($p->id, 10, 'manually', 'into BAR', 0);
        Utility::addWarehouseStock($p->id, 4, $beb);
        Utility::addProductStock($p->id, 4, 'manually', 'into BEBIDAS', 0);

        $ctl = app(\App\Http\Controllers\ProductReportsController::class);
        $m = new \ReflectionMethod($ctl, 'transactionsData');
        $m->setAccessible(true);

        $all = $m->invoke($ctl, Request::create('/x', 'GET'))['movements'];
        $this->assertCount(2, $all);

        $onlyBar = $m->invoke($ctl, Request::create('/x', 'GET', ['warehouse_id' => $bar]))['movements'];
        $this->assertCount(1, $onlyBar);
        $this->assertSame('into BAR', $onlyBar[0]->reference);
        $this->assertSame('BAR', $onlyBar[0]->warehouse);
    }

    public function test_screen_shows_at_most_500_rows_with_note(): void
    {
        $src = file_get_contents(app_path('Http/Controllers/ProductReportsController.php'));
        $this->assertStringContainsString('TRANSACTIONS_SCREEN_LIMIT = 500', $src);
        $view = file_get_contents(resource_path('views/reports/product/transactions.blade.php'));
        $this->assertStringContainsString('name="warehouse_id"', $view);
        $this->assertStringContainsString('$totalMovements > $screenLimit', $view);
    }
}