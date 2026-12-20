<?php

namespace Tests\Unit;

use App\Models\KitchenPosBatchConsumption;
use App\Models\Pos;
use App\Models\PosProduct;
use App\Services\PosLineSplitService;
use App\Services\RestaurantItemTransferService;
use Illuminate\Support\Facades\DB;
use Illuminate\Support\Facades\Schema;
use InvalidArgumentException;
use Tests\TestCase;

/**
 * Hoya Hoya, 2026-12-20: Transfer items and Split bill moved whole lines
 * only, so "Margarita x2" could not go 1 to Mesa 5 and 1 to Mesa 2.
 * Part of a line now becomes its own line, same state, same totals,
 * stock untouched.
 */
class PosLineSplitTest extends TestCase
{
    protected function setUp(): void
    {
        parent::setUp();

        Schema::create('pos', function ($table) {
            $table->increments('id');
            $table->string('pos_id')->nullable();
            $table->integer('table_id')->nullable();
            $table->timestamp('cancelled_at')->nullable();
            $table->integer('created_by')->nullable();
            $table->timestamps();
        });
        Schema::create('pos_products', function ($table) {
            $table->increments('id');
            $table->integer('pos_id')->nullable();
            $table->integer('product_id')->nullable();
            $table->integer('quantity')->default(1);
            $table->decimal('price', 15, 2)->default(0);
            $table->string('tax')->nullable();
            $table->decimal('discount', 15, 2)->default(0);
            $table->decimal('unit_subtotal', 15, 2)->nullable();
            $table->string('status')->nullable();
            $table->string('print_zone')->nullable();
            $table->text('selected_options_json')->nullable();
            $table->text('measurement_json')->nullable();
            $table->text('identifiers')->nullable();
            $table->timestamp('sent_at')->nullable();
            $table->timestamp('stock_deducted_at')->nullable();
            $table->timestamp('stock_restored_at')->nullable();
            $table->timestamp('voided_at')->nullable();
            $table->timestamp('removed_from_cart_at')->nullable();
            $table->timestamps();
        });
        Schema::create('kitchen_pos_batch_consumptions', function ($table) {
            $table->increments('id');
            $table->integer('pos_product_id');
            $table->integer('kitchen_production_batch_id')->nullable();
            $table->integer('product_id')->nullable();
            $table->decimal('quantity', 15, 4)->default(0);
            $table->decimal('quantity_restored', 15, 4)->default(0);
            $table->integer('warehouse_id')->nullable();
            $table->integer('created_by')->nullable();
            $table->timestamps();
        });
        Schema::create('pos_line_ingredient_substitutions', function ($table) {
            $table->increments('id');
            $table->integer('pos_product_id');
            $table->decimal('quantity', 15, 4)->default(0);
            $table->integer('created_by')->nullable();
            $table->timestamps();
        });
        Schema::create('product_identifiers', function ($table) {
            $table->increments('id');
            $table->integer('pos_product_id')->nullable();
            $table->timestamps();
        });
    }

    protected function tearDown(): void
    {
        foreach (['product_identifiers', 'pos_line_ingredient_substitutions', 'kitchen_pos_batch_consumptions', 'pos_products', 'pos'] as $t) {
            Schema::dropIfExists($t);
        }

        parent::tearDown();
    }

    private function check(): Pos
    {
        $pos = new Pos();
        $pos->pos_id = 'PDV' . random_int(10000, 99999);
        $pos->created_by = 1;
        $pos->save();

        return $pos;
    }

    private function margarita(Pos $pos, int $qty = 2, array $extra = []): PosProduct
    {
        $line = new PosProduct();
        $line->forceFill(array_merge([
            'pos_id' => $pos->id,
            'product_id' => 42,
            'quantity' => $qty,
            'price' => 603.45,
            'unit_subtotal' => 700.00,
            'status' => PosProduct::STATUS_PENDING,
            'print_zone' => 'bar',
            'selected_options_json' => '[{"product_id":360,"name":"Jose Cuervo Branco","quantity":2}]',
            'sent_at' => now()->subMinutes(10),
            'stock_deducted_at' => now()->subMinutes(10),
        ], $extra))->save();

        return $line->fresh();
    }

    public function test_one_of_two_becomes_its_own_line_with_the_same_state(): void
    {
        $pos = $this->check();
        $line = $this->margarita($pos, 2);

        $part = PosLineSplitService::takeQuantity($line, 1);

        $this->assertNotSame($line->id, $part->id);
        $this->assertSame(1, (int) $line->fresh()->quantity);
        $this->assertSame(1, (int) $part->fresh()->quantity);
        $part = $part->fresh();
        $this->assertSame($pos->id, (int) $part->pos_id, 'stays on the same order until moved');
        foreach (['product_id', 'price', 'unit_subtotal', 'status', 'print_zone', 'selected_options_json'] as $col) {
            $this->assertEquals($line->$col, $part->$col, $col);
        }
        // Already sent and stock already taken: no second deduction, no reprint.
        $this->assertNotNull($part->sent_at);
        $this->assertNotNull($part->stock_deducted_at);
        $this->assertNull($part->stock_restored_at);
        $this->assertSame(2, (int) PosProduct::where('pos_id', $pos->id)->sum('quantity'), 'total units unchanged');
    }

    public function test_taking_all_units_returns_the_line_itself(): void
    {
        $line = $this->margarita($this->check(), 2);

        $this->assertSame($line->id, PosLineSplitService::takeQuantity($line, 2)->id);
        $this->assertSame(1, PosProduct::count());
    }

    public function test_invalid_quantities_are_refused(): void
    {
        $line = $this->margarita($this->check(), 2);

        foreach ([0, 3] as $qty) {
            try {
                PosLineSplitService::takeQuantity($line, $qty);
                $this->fail("qty $qty accepted");
            } catch (InvalidArgumentException $e) {
                $this->assertSame('pos.invalid_split_quantity', $e->getMessage());
            }
        }
        $this->assertSame(2, (int) $line->fresh()->quantity);
    }

    public function test_weighed_line_is_not_split(): void
    {
        $line = $this->margarita($this->check(), 2, ['measurement_json' => '{"kg":1.2}']);

        $this->assertFalse(PosLineSplitService::canSplit($line));
        $this->expectExceptionMessage('pos.line_cannot_be_split');
        PosLineSplitService::takeQuantity($line, 1);
    }

    public function test_line_discount_and_kitchen_batch_use_are_shared(): void
    {
        $line = $this->margarita($this->check(), 4, ['discount' => 100]);
        KitchenPosBatchConsumption::forceCreate([
            'pos_product_id' => $line->id, 'product_id' => 7, 'quantity' => 2.0, 'quantity_restored' => 0.4, 'created_by' => 1,
        ]);
        DB::table('pos_line_ingredient_substitutions')->insert(['pos_product_id' => $line->id, 'quantity' => 8]);

        $part = PosLineSplitService::takeQuantity($line, 1);

        $this->assertEquals(25.0, (float) $part->fresh()->discount);
        $this->assertEquals(75.0, (float) $line->fresh()->discount);
        $this->assertEquals(0.5, (float) KitchenPosBatchConsumption::where('pos_product_id', $part->id)->value('quantity'));
        $this->assertEquals(1.5, (float) KitchenPosBatchConsumption::where('pos_product_id', $line->id)->value('quantity'));
        $this->assertEquals(0.1, (float) KitchenPosBatchConsumption::where('pos_product_id', $part->id)->value('quantity_restored'));
        $this->assertEquals(2.0, (float) DB::table('pos_line_ingredient_substitutions')->where('pos_product_id', $part->id)->value('quantity'));
        $this->assertEquals(6.0, (float) DB::table('pos_line_ingredient_substitutions')->where('pos_product_id', $line->id)->value('quantity'));
    }

    public function test_transfer_one_of_two_to_another_table(): void
    {
        $mesa5 = $this->check();
        $mesa2 = $this->check();
        $line = $this->margarita($mesa5, 2);

        $moved = PosLineSplitService::takeQuantity($line, 1);
        $result = (new RestaurantItemTransferService())->transferLines($mesa5, $mesa2, [$moved->id]);

        $this->assertFalse($result['source_emptied']);
        $this->assertSame(1, (int) PosProduct::where('pos_id', $mesa5->id)->sum('quantity'));
        $this->assertSame(1, (int) PosProduct::where('pos_id', $mesa2->id)->sum('quantity'));
    }

    public function test_plan_one_margarita_each_for_two_guests(): void
    {
        $r = PosLineSplitService::planSplits([
            ['label' => 'Mesa 5', 'line_ids' => [10], 'quantities' => ['10' => 1]],
            ['label' => 'Mesa 2', 'line_ids' => [10, 11], 'quantities' => [10 => 1]],
        ], [10 => 2, 11 => 1]);

        $this->assertSame([0 => [10 => 1], 1 => [10 => 1, 11 => 1]], $r['plan']);
        $this->assertSame([10 => 2, 11 => 1], $r['assigned']);
    }

    public function test_plan_refuses_too_many_or_whole_plus_part(): void
    {
        $cases = [
            'pos.split_quantity_too_high' => [[['line_ids' => [10], 'quantities' => [10 => 2]], ['line_ids' => [10], 'quantities' => [10 => 1]]], [10 => 2]],
            'pos.split_line_assigned_twice_qty' => [[['line_ids' => [10]], ['line_ids' => [10], 'quantities' => [10 => 1]]], [10 => 2]],
            'pos.split_line_assigned_twice' => [[['line_ids' => [10, 10]]], [10 => 2]],
            'pos.split_invalid_line' => [[['line_ids' => [99]]], [10 => 2]],
            'pos.invalid_split_quantity' => [[['line_ids' => [10], 'quantities' => [10 => 0]]], [10 => 2]],
        ];
        foreach ($cases as $expected => [$splits, $lines]) {
            try {
                PosLineSplitService::planSplits($splits, $lines);
                $this->fail("$expected not raised");
            } catch (InvalidArgumentException $e) {
                $this->assertSame($expected, $e->getMessage());
            }
        }
    }

    public function test_plan_without_quantities_keeps_old_behaviour(): void
    {
        $r = PosLineSplitService::planSplits([
            ['line_ids' => [10]],
            ['line_ids' => [11]],
        ], [10 => 2, 11 => 1]);

        $this->assertSame([0 => [10 => 2], 1 => [11 => 1]], $r['plan']);
    }
}
