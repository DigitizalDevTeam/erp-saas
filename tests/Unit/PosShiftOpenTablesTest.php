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
            $table->decimal('opening_balance', 15, 2)->default(0);
            $table->decimal('closing_balance', 15, 2)->nullable();
            $table->decimal('cash_total', 15, 2)->nullable();
            $table->decimal('sales_total', 15, 2)->nullable();
            $table->integer('sales_count')->nullable();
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
            $table->string('payment_method')->nullable();
            $table->timestamps();
        });
        foreach (['pos_cash_drops', 'pos_cash_ins'] as $cashTable) {
            Schema::create($cashTable, function ($table) {
                $table->increments('id');
                $table->integer('shift_id')->nullable();
                $table->decimal('amount', 15, 2)->default(0);
                $table->timestamps();
            });
        }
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
        foreach (['pos_restaurant_cart_drafts', 'pos_cash_drops', 'pos_cash_ins', 'pos_payments', 'pos_products', 'pos', 'pos_table_assignments', 'pos_tables', 'pos_shifts'] as $table) {
            Schema::dropIfExists($table);
        }
        // RestaurantCartDraftStore caches whether its table exists; reset it
        // so later tests in the same run do not query the dropped table.
        $cache = new \ReflectionProperty(\App\Services\RestaurantCartDraftStore::class, 'tableExists');
        $cache->setAccessible(true);
        $cache->setValue(null, null);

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

        DB::table('pos_restaurant_cart_drafts')->insert(['created_by' => 79, 'cart_key' => '25_182', 'items' => '{"7":{"quantity":1}}']);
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

    public function test_empty_draft_does_not_block_close(): void
    {
        DB::table('pos')->whereIn('id', [660, 657])->update(['cancelled_at' => now()]);
        DB::table('pos_restaurant_cart_drafts')->insert([
            ['created_by' => 79, 'cart_key' => '25_182', 'items' => '[]'],
            ['created_by' => 79, 'cart_key' => '23_182', 'items' => null],
        ]);

        $this->assertNull($this->service->closeBlockedReason(PosShift::findOrFail(182)));
    }

    public function test_drafts_of_other_shifts_and_companies_do_not_block(): void
    {
        DB::table('pos')->whereIn('id', [660, 657])->update(['cancelled_at' => now()]);
        DB::table('pos_restaurant_cart_drafts')->insert([
            ['created_by' => 79, 'cart_key' => '25_1182', 'items' => '{"1":{"quantity":1}}'], // shift 1182
            ['created_by' => 79, 'cart_key' => '2182', 'items' => '{"1":{"quantity":1}}'],    // no separator
            ['created_by' => 60, 'cart_key' => '25_182', 'items' => '{"1":{"quantity":1}}'], // other company
            ['created_by' => 79, 'cart_key' => 'pos_182', 'items' => '{"1":{"quantity":1}}'], // takeaway key
        ]);

        $this->assertNull($this->service->closeBlockedReason(PosShift::findOrFail(182)));
    }

    public function test_voided_or_cancelled_lines_and_other_company_orders_do_not_block(): void
    {
        DB::table('pos_products')->where('pos_id', 660)->update(['voided_at' => now()]);
        DB::table('pos_products')->where('pos_id', 657)->update(['status' => \App\Models\PosProduct::STATUS_CANCELLED]);
        DB::table('pos')->insert(['id' => 900, 'pos_id' => 1, 'table_id' => 21, 'shift_id' => 182, 'created_by' => 60]);
        DB::table('pos_products')->insert(['pos_id' => 900, 'product_id' => 1, 'price' => 100]);

        $this->assertNull($this->service->closeBlockedReason(PosShift::findOrFail(182)));
    }

    public function test_paying_the_last_open_table_unblocks_close(): void
    {
        $shift = PosShift::findOrFail(182);
        DB::table('pos_payments')->insert([['pos_id' => 660, 'amount' => 8864], ['pos_id' => 657, 'amount' => 4030]]);

        $this->assertNull($this->service->closeBlockedReason($shift));
    }

    public function test_transfer_refused_when_both_shifts_have_unsent_items_on_the_table(): void
    {
        DB::table('pos_restaurant_cart_drafts')->insert([
            ['created_by' => 79, 'cart_key' => '21_182', 'items' => '{"1":{"quantity":1}}'],
            ['created_by' => 79, 'cart_key' => '21_186', 'items' => '{"2":{"quantity":1}}'],
        ]);

        try {
            $this->service->transfer(PosShift::findOrFail(182), PosShift::findOrFail(186), [21]);
            $this->fail('transfer should be refused');
        } catch (\RuntimeException $e) {
            $this->assertStringContainsString('02', $e->getMessage());
        }

        // Nothing changed.
        $this->assertSame(182, (int) DB::table('pos')->where('id', 660)->value('shift_id'));
        $this->assertTrue(DB::table('pos_restaurant_cart_drafts')->where('cart_key', '21_182')->exists());
        $this->assertFalse(DB::table('pos_table_assignments')->where('shift_id', 186)->where('table_id', 21)->exists());
    }

    public function test_after_transfer_old_shift_can_close_and_new_shift_cannot(): void
    {
        DB::table('pos_restaurant_cart_drafts')->insert(['created_by' => 79, 'cart_key' => '23_182', 'items' => '{"1":{"quantity":1}}']);

        $moved = $this->service->transfer(PosShift::findOrFail(182), PosShift::findOrFail(186), [21, 23, 25]);

        $this->assertSame(2, $moved);
        $this->assertNull($this->service->closeBlockedReason(PosShift::findOrFail(182)), 'Bernardo can close');
        $reason = (string) $this->service->closeBlockedReason(PosShift::findOrFail(186));
        $this->assertStringContainsString('02', $reason);
        $this->assertStringContainsString('04', $reason);
        // The orders are visible to the receiving shift's transfer list too.
        $this->assertSame(['02', '04', '05'], $this->service->transferableTables(PosShift::findOrFail(186))->pluck('name')->sort()->values()->all());
    }

    public function test_night_audit_leaves_shifts_with_open_tables_open(): void
    {
        DB::table('pos_shifts')->update(['opened_at' => now()->subHours(5)]);

        $closed = \App\Services\NightAuditOrchestratorService::closeOpenPosShifts(79, now()->toDateString());

        $this->assertSame(1, $closed, 'only the clean shift closes');
        $this->assertSame('open', DB::table('pos_shifts')->where('id', 182)->value('status'));
        $this->assertSame('closed', DB::table('pos_shifts')->where('id', 186)->value('status'));
    }

    /** Table 24 (2026-12-15): card 7,990, receipt 7,810, the unsent Tipo Tinto vanished. */
    public function test_payment_refused_while_open_table_order_has_unsent_items(): void
    {
        $user = new \App\Models\User();
        $user->forceFill(['id' => 79, 'type' => 'super admin']);
        $this->be($user);
        DB::table('pos_payments')->where('pos_id', 655)->delete(); // order #428 not paid yet

        $ctl = (new \ReflectionClass(\App\Http\Controllers\PosController::class))->newInstanceWithoutConstructor();
        $check = new \ReflectionMethod($ctl, 'unsentItemsBlockPaymentMessage');
        $check->setAccessible(true);

        session()->put('pos_restaurant_cart', ['24_182' => ['77' => ['name' => 'Tipo Tinto', 'quantity' => 1, 'price' => 180]]]);
        $msg = (string) $check->invoke($ctl, 24, 182, 0);
        $this->assertStringContainsString('1x Tipo Tinto', $msg, 'payment of #428 must be refused');

        // Already-sent lines in the cart do not block.
        session()->put('pos_restaurant_cart', ['24_182' => ['77' => ['name' => 'Tipo Tinto', 'quantity' => 1, 'line_id' => 5]]]);
        $this->assertNull($check->invoke($ctl, 24, 182, 0));

        // A new table with no sent order is paid straight from its cart: allowed.
        session()->put('pos_restaurant_cart', ['25_182' => ['77' => ['name' => 'Tipo Tinto', 'quantity' => 1]]]);
        $this->assertNull($check->invoke($ctl, 25, 182, 0));

        // Existing takeaway/delivery order with unsent items: refused.
        session()->put('pos_restaurant_cart', ['pos_657' => ['9' => ['name' => 'Coca-cola', 'quantity' => 2]]]);
        $this->assertStringContainsString('2x Coca-cola', (string) $check->invoke($ctl, 0, 0, 657));

        // Retail sale (no table, no order): never blocked.
        $this->assertNull($check->invoke($ctl, 0, 0, 0));
    }

    public function test_payment_screen_and_save_both_check_unsent_items(): void
    {
        $code = file_get_contents(app_path('Http/Controllers/PosController.php'));
        foreach (['public function create(', 'public function store('] as $fn) {
            $body = substr($code, strpos($code, $fn), 4000);
            $this->assertStringContainsString('unsentItemsBlockPaymentMessage(', $body, $fn);
        }
    }
}
