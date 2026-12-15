<?php

namespace Tests\Unit;

use App\Models\PosShift;
use App\Services\PosShiftOpenTablesService;
use Illuminate\Support\Facades\DB;
use Illuminate\Support\Facades\Schema;
use Tests\TestCase;

/**
 * Client feedback (Hoya Hoya, 2026-12-15): a shift was closed with three
 * unpaid table orders, which then vanished from the table screen, and
 * Transfer Tables could not hand those tables over.
 *
 * Shift 182 (Bernardo) has: table 21 (02) with an unpaid order, table 23
 * (04) with an unpaid order, table 24 (VIP) paid, table 25 (05) assigned
 * but empty. Shift 186 (Elca) is the receiving shift.
 */
class PosShiftOpenTablesTest extends TestCase
{
    private PosShiftOpenTablesService $service;

    protected function setUp(): void
    {
        parent::setUp();

        Schema::create('pos_shifts', function ($table) {
            $table->increments('id');
            $table->integer('branch_id')->nullable();
            $table->integer('user_id')->nullable();
            $table->string('status')->default('open');
            $table->integer('created_by')->nullable();
            $table->timestamp('opened_at')->nullable();
            $table->timestamp('closed_at')->nullable();
            $table->timestamps();
        });
        Schema::create('pos_tables', function ($table) {
            $table->increments('id');
            $table->integer('branch_id')->nullable();
            $table->string('name')->nullable();
            $table->string('status')->nullable();
            $table->integer('created_by')->nullable();
            $table->timestamps();
        });
        Schema::create('pos_table_assignments', function ($table) {
            $table->increments('id');
            $table->integer('shift_id')->nullable();
            $table->integer('table_id')->nullable();
            $table->integer('user_id')->nullable();
            $table->timestamp('assigned_at')->nullable();
            $table->timestamp('unassigned_at')->nullable();
            $table->integer('created_by')->nullable();
            $table->timestamps();
        });
        Schema::create('pos', function ($table) {
            $table->increments('id');
            $table->integer('pos_id')->nullable();
            $table->integer('table_id')->nullable();
            $table->integer('shift_id')->nullable();
            $table->timestamp('cancelled_at')->nullable();
            $table->integer('created_by')->nullable();
            $table->timestamps();
        });
        Schema::create('pos_products', function ($table) {
            $table->increments('id');
            $table->integer('pos_id');
            $table->integer('product_id')->nullable();
            $table->decimal('quantity', 15, 4)->default(1);
            $table->decimal('price', 15, 4)->default(0);
            $table->string('status')->nullable();
            $table->timestamp('voided_at')->nullable();
            $table->timestamp('removed_from_cart_at')->nullable();
            $table->timestamps();
        });
        Schema::create('pos_payments', function ($table) {
            $table->increments('id');
            $table->integer('pos_id');
            $table->decimal('amount', 15, 2)->default(0);
            $table->timestamps();
        });
        Schema::create('pos_restaurant_cart_drafts', function ($table) {
            $table->increments('id');
            $table->integer('created_by');
            $table->string('cart_key');
            $table->longText('items')->nullable();
            $table->timestamps();
        });

        DB::table('pos_shifts')->insert([
            ['id' => 182, 'branch_id' => 41, 'user_id' => 113, 'status' => 'open', 'created_by' => 79],
            ['id' => 186, 'branch_id' => 41, 'user_id' => 132, 'status' => 'open', 'created_by' => 79],
        ]);
        DB::table('pos_tables')->insert([
            ['id' => 21, 'name' => '02', 'status' => 'occupied', 'created_by' => 79],
            ['id' => 23, 'name' => '04', 'status' => 'occupied', 'created_by' => 79],
            ['id' => 24, 'name' => 'VIP', 'status' => 'occupied', 'created_by' => 79],
            ['id' => 25, 'name' => '05', 'status' => 'available', 'created_by' => 79],
        ]);
        // Only table 05 is still "assigned"; 02 and 04 lost their assignment.
        DB::table('pos_table_assignments')->insert([
            ['shift_id' => 182, 'table_id' => 25, 'user_id' => 113, 'assigned_at' => now(), 'created_by' => 79],
        ]);
        DB::table('pos')->insert([
            ['id' => 660, 'pos_id' => 432, 'table_id' => 21, 'shift_id' => 182, 'created_by' => 79],
            ['id' => 657, 'pos_id' => 430, 'table_id' => 23, 'shift_id' => 182, 'created_by' => 79],
            ['id' => 655, 'pos_id' => 428, 'table_id' => 24, 'shift_id' => 182, 'created_by' => 79],
        ]);
        DB::table('pos_products')->insert([
            ['pos_id' => 660, 'product_id' => 1, 'price' => 7641.38],
            ['pos_id' => 657, 'product_id' => 2, 'price' => 3474.13],
            ['pos_id' => 655, 'product_id' => 3, 'price' => 6732.74],
        ]);
        DB::table('pos_payments')->insert([['pos_id' => 655, 'amount' => 7990]]);

        $this->service = new PosShiftOpenTablesService();
    }

    protected function tearDown(): void
    {
        foreach (['pos_restaurant_cart_drafts', 'pos_payments', 'pos_products', 'pos', 'pos_table_assignments', 'pos_tables', 'pos_shifts'] as $table) {
            Schema::dropIfExists($table);
        }

        parent::tearDown();
    }

    public function test_shift_with_unpaid_table_orders_cannot_close(): void
    {
        $reason = $this->service->closeBlockedReason(PosShift::findOrFail(182));

        $this->assertNotNull($reason);
        $this->assertStringContainsString('02', $reason);
        $this->assertStringContainsString('04', $reason);
        $this->assertStringNotContainsString('VIP', $reason, 'paid order does not block');
    }

    public function test_shift_with_unsent_items_cannot_close(): void
    {
        DB::table('pos')->whereIn('id', [660, 657])->update(['cancelled_at' => now()]);
        $shift = PosShift::findOrFail(182);
        $this->assertNull($this->service->closeBlockedReason($shift));

        DB::table('pos_restaurant_cart_drafts')->insert(['created_by' => 79, 'cart_key' => '25_182', 'items' => '{}']);
        $this->assertStringContainsString('05', (string) $this->service->closeBlockedReason($shift));
    }

    public function test_transfer_list_includes_tables_with_open_orders(): void
    {
        $tables = $this->service->transferableTables(PosShift::findOrFail(182))->keyBy('name');

        $this->assertSame(['02', '04', '05'], $tables->keys()->sort()->values()->all());
        $this->assertTrue($tables['02']['open_order']);
        $this->assertFalse($tables['05']['open_order']);
    }

    public function test_transfer_moves_tables_and_their_unpaid_orders(): void
    {
        DB::table('pos_restaurant_cart_drafts')->insert(['created_by' => 79, 'cart_key' => '21_182', 'items' => '{}']);

        $moved = $this->service->transfer(PosShift::findOrFail(182), PosShift::findOrFail(186), [21, 25]);

        $this->assertSame(1, $moved);
        $this->assertSame(186, (int) DB::table('pos')->where('id', 660)->value('shift_id'));
        $this->assertSame(182, (int) DB::table('pos')->where('id', 657)->value('shift_id'), 'table 04 not ticked');
        $this->assertSame(182, (int) DB::table('pos')->where('id', 655)->value('shift_id'), 'paid order stays');

        $this->assertTrue(DB::table('pos_table_assignments')->where('shift_id', 186)->where('table_id', 21)->whereNull('unassigned_at')->exists());
        $this->assertTrue(DB::table('pos_table_assignments')->where('shift_id', 186)->where('table_id', 25)->whereNull('unassigned_at')->exists());
        $this->assertFalse(DB::table('pos_table_assignments')->where('shift_id', 182)->where('table_id', 25)->whereNull('unassigned_at')->exists());

        $this->assertTrue(DB::table('pos_restaurant_cart_drafts')->where('cart_key', '21_186')->exists(), 'unsent items follow the table');

        // Only table 04 is left blocking Bernardo's close now.
        $reason = (string) $this->service->closeBlockedReason(PosShift::findOrFail(182));
        $this->assertStringContainsString('04', $reason);
        $this->assertStringNotContainsString('02', $reason);
    }
}
