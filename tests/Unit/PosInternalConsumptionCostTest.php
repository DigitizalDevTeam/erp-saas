<?php

namespace Tests\Unit;

use App\Http\Controllers\PosController;
use App\Models\Pos;
use Illuminate\Support\Facades\DB;
use Illuminate\Support\Facades\Schema;
use Tests\TestCase;

/**
 * Hoya Hoya #INT00045 (2026-12-17): water (cost 18) and coffee (cost 50) were
 * saved at cost, but the receipt and shift report printed 80 + 180, because
 * unit_subtotal kept the sale price.
 */
class PosInternalConsumptionCostTest extends TestCase
{
    protected function setUp(): void
    {
        parent::setUp();

        Schema::create('taxes', function ($t) {
            $t->increments('id');
            $t->string('name')->nullable();
            $t->decimal('rate', 8, 2);
            $t->integer('created_by')->nullable();
            $t->timestamps();
        });
        Schema::create('product_services', function ($t) {
            $t->increments('id');
            $t->string('name')->nullable();
            $t->decimal('sale_price', 15, 2)->default(0);
            $t->decimal('purchase_price', 15, 2)->default(0);
            $t->string('price_type')->nullable();
            $t->string('sale_price_type')->nullable();
            $t->string('tax_id')->nullable();
            $t->integer('created_by')->nullable();
            $t->softDeletes();
            $t->timestamps();
        });
        Schema::create('pos', function ($t) {
            $t->increments('id');
            $t->string('document_type')->nullable();
            $t->integer('created_by')->nullable();
            $t->timestamps();
        });
        Schema::create('pos_products', function ($t) {
            $t->increments('id');
            $t->integer('pos_id');
            $t->integer('product_id');
            $t->integer('product_variant_id')->nullable();
            $t->integer('quantity')->default(1);
            $t->string('tax')->nullable();
            $t->decimal('discount', 15, 2)->default(0);
            $t->decimal('price', 15, 2)->default(0);
            $t->decimal('unit_subtotal', 15, 2)->nullable();
            $t->timestamp('voided_at')->nullable();
            $t->timestamp('removed_from_cart_at')->nullable();
            $t->timestamps();
        });

        DB::table('taxes')->insert(['id' => 4, 'name' => 'IVA', 'rate' => 16, 'created_by' => 79]);
        DB::table('product_services')->insert([
            ['id' => 89, 'name' => 'Água (500ml)', 'sale_price' => 80, 'purchase_price' => 18, 'price_type' => 'inclusive', 'sale_price_type' => 'inclusive', 'tax_id' => '4', 'created_by' => 79],
            ['id' => 83, 'name' => 'Cafe Expresso', 'sale_price' => 180, 'purchase_price' => 50, 'price_type' => 'inclusive', 'sale_price_type' => 'inclusive', 'tax_id' => '4', 'created_by' => 79],
        ]);
        DB::table('pos')->insert(['id' => 701, 'document_type' => 'internal_consumption', 'created_by' => 79]);
        DB::table('pos_products')->insert([
            ['id' => 1, 'pos_id' => 701, 'product_id' => 89, 'quantity' => 2, 'tax' => '4', 'price' => 68.97, 'unit_subtotal' => 80, 'voided_at' => null],
            ['id' => 2, 'pos_id' => 701, 'product_id' => 83, 'quantity' => 1, 'tax' => '4', 'price' => 155.17, 'unit_subtotal' => 180, 'voided_at' => null],
            ['id' => 3, 'pos_id' => 701, 'product_id' => 83, 'quantity' => 1, 'tax' => '4', 'price' => 155.17, 'unit_subtotal' => 180, 'voided_at' => '2026-12-17 17:00:00'],
        ]);
    }

    protected function tearDown(): void
    {
        foreach (['pos_products', 'pos', 'product_services', 'taxes'] as $t) {
            Schema::dropIfExists($t);
        }
        parent::tearDown();
    }

    public function test_receipt_lines_print_at_cost_and_match_the_saved_total(): void
    {
        $ctl = (new \ReflectionClass(PosController::class))->newInstanceWithoutConstructor();
        $m = new \ReflectionMethod($ctl, 'applyInternalConsumptionCostToPosItems');
        $m->setAccessible(true);
        $total = $m->invoke($ctl, Pos::find(701), 79);

        $lines = \App\Models\PosProduct::where('pos_id', 701)->orderBy('id')->get();
        $water = PosController::posLineAmountsForItem($lines[0]);
        $coffee = PosController::posLineAmountsForItem($lines[1]);

        $this->assertSame(18.0, $water['unit']);
        $this->assertSame(36.0, $water['line_total']);
        $this->assertSame(50.0, $coffee['line_total']);
        $this->assertSame($total, $water['line_total'] + $coffee['line_total']);
        $this->assertEquals(180, $lines[2]->unit_subtotal, 'voided line untouched');
    }
}
