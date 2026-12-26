<?php

namespace Tests\Unit;

use App\Http\Controllers\PosTableController;
use App\Models\PosTable;
use App\Models\User;
use Illuminate\Support\Facades\Auth;
use Illuminate\Support\Facades\DB;
use Illuminate\Support\Facades\Schema;
use Tests\TestCase;

/**
 * Hoya Hoya, 2026-12-24: Danilo voided every item on Table 02 (order
 * #PDV00676) and closed the table. The empty order stayed open, so when the
 * table was opened again the same order came back with all the voided
 * items. Releasing a table now closes its unpaid orders that have no live
 * item left; orders with live items, paid orders and other tables stay.
 */
class PosTableCloseEmptyOrderTest extends TestCase
{
    protected function setUp(): void
    {
        parent::setUp();

        Schema::create('pos_shifts', function ($t) {
            $t->increments('id');
            $t->integer('branch_id')->nullable();
            $t->string('status')->default('open');
            $t->integer('created_by')->nullable();
            $t->timestamps();
        });
        Schema::create('pos_tables', function ($t) {
            $t->increments('id');
            $t->string('name')->nullable();
            $t->string('status')->nullable();
            $t->integer('created_by')->nullable();
            $t->timestamps();
        });
        Schema::create('pos', function ($t) {
            $t->increments('id');
            $t->integer('pos_id')->nullable();
            $t->integer('table_id')->nullable();
            $t->integer('shift_id')->nullable();
            $t->timestamp('cancelled_at')->nullable();
            $t->integer('created_by')->nullable();
            $t->timestamps();
        });
        Schema::create('pos_products', function ($t) {
            $t->increments('id');
            $t->integer('pos_id');
            $t->integer('product_id')->nullable();
            $t->string('status')->nullable();
            $t->timestamp('voided_at')->nullable();
            $t->timestamp('removed_from_cart_at')->nullable();
            $t->timestamps();
        });
        Schema::create('pos_payments', function ($t) {
            $t->increments('id');
            $t->integer('pos_id');
            $t->decimal('amount', 15, 2)->default(0);
            $t->timestamps();
        });

        DB::table('pos_shifts')->insert([
            ['id' => 225, 'branch_id' => 41, 'status' => 'open', 'created_by' => 79],
            ['id' => 200, 'branch_id' => 41, 'status' => 'closed', 'created_by' => 79],
        ]);
        DB::table('pos_tables')->insert([
            ['id' => 21, 'name' => '02', 'status' => 'occupied', 'created_by' => 79],
            ['id' => 22, 'name' => '03', 'status' => 'occupied', 'created_by' => 79],
        ]);
        DB::table('pos')->insert([
            ['id' => 918, 'pos_id' => 676, 'table_id' => 21, 'shift_id' => 225, 'created_by' => 79], // all voided
            ['id' => 919, 'pos_id' => 677, 'table_id' => 21, 'shift_id' => 225, 'created_by' => 79], // paid, all voided
            ['id' => 920, 'pos_id' => 678, 'table_id' => 22, 'shift_id' => 225, 'created_by' => 79], // other table
            ['id' => 921, 'pos_id' => 679, 'table_id' => 21, 'shift_id' => 225, 'created_by' => 80], // other company
            ['id' => 922, 'pos_id' => 680, 'table_id' => 21, 'shift_id' => 200, 'created_by' => 79], // closed shift
        ]);
        $now = now();
        DB::table('pos_products')->insert([
            ['pos_id' => 918, 'product_id' => 89, 'status' => 'cancelled', 'voided_at' => $now, 'removed_from_cart_at' => null],
            ['pos_id' => 918, 'product_id' => 89, 'status' => 'cancelled', 'voided_at' => $now, 'removed_from_cart_at' => null],
            ['pos_id' => 918, 'product_id' => 89, 'status' => 'pending', 'voided_at' => null, 'removed_from_cart_at' => $now],
            ['pos_id' => 919, 'product_id' => 89, 'status' => 'cancelled', 'voided_at' => $now, 'removed_from_cart_at' => null],
            ['pos_id' => 920, 'product_id' => 89, 'status' => 'cancelled', 'voided_at' => $now, 'removed_from_cart_at' => null],
            ['pos_id' => 921, 'product_id' => 89, 'status' => 'cancelled', 'voided_at' => $now, 'removed_from_cart_at' => null],
            ['pos_id' => 922, 'product_id' => 89, 'status' => 'cancelled', 'voided_at' => $now, 'removed_from_cart_at' => null],
        ]);
        DB::table('pos_payments')->insert([['pos_id' => 919, 'amount' => 68.97]]);

        $user = new User();
        $user->forceFill(['id' => 79, 'type' => 'company', 'created_by' => 1]);
        Auth::setUser($user);
    }

    protected function tearDown(): void
    {
        foreach (['pos_payments', 'pos_products', 'pos', 'pos_tables', 'pos_shifts'] as $t) {
            Schema::dropIfExists($t);
        }
        parent::tearDown();
    }

    private function closeEmpty(int $tableId): int
    {
        $m = new \ReflectionMethod(PosTableController::class, 'cancelEmptyOpenOrders');
        $m->setAccessible(true);

        return $m->invoke(app(PosTableController::class), PosTable::find($tableId));
    }

    private function cancelled(int $posId): bool
    {
        return DB::table('pos')->where('id', $posId)->value('cancelled_at') !== null;
    }

    public function test_order_with_every_item_voided_is_closed_with_the_table(): void
    {
        $this->assertSame(1, $this->closeEmpty(21));
        $this->assertTrue($this->cancelled(918), 'empty order #676 is closed, so reopening starts a new order');
        $this->assertFalse($this->cancelled(919), 'paid order is never touched');
        $this->assertFalse($this->cancelled(920), 'other table is not touched');
        $this->assertFalse($this->cancelled(921), 'other company is not touched');
        $this->assertFalse($this->cancelled(922), 'closed shift is not touched');
    }

    public function test_order_with_a_live_item_stays_open(): void
    {
        DB::table('pos_products')->insert(['pos_id' => 918, 'product_id' => 50, 'status' => 'pending']);
        $this->assertSame(0, $this->closeEmpty(21));
        $this->assertFalse($this->cancelled(918));
    }

    public function test_both_close_paths_call_it_and_stock_is_not_touched(): void
    {
        $src = file_get_contents(app_path('Http/Controllers/PosTableController.php'));
        preg_match('/public function updateStatus.*?\r?\n    }\r?\n/s', $src, $u);
        preg_match('/public function closeTable.*?\r?\n    }\r?\n/s', $src, $c);
        $this->assertStringContainsString('cancelEmptyOpenOrders($table)', $u[0]);
        $this->assertStringContainsString('cancelEmptyOpenOrders($table)', $c[0]);
        preg_match('/private function cancelEmptyOpenOrders.*?\r?\n    }\r?\n/s', $src, $h);
        $this->assertStringNotContainsStringIgnoringCase('stock', preg_replace('/\/\*\*.*?\*\//s', '', $h[0]));
    }

    public function test_receipts_search_is_not_stuck_on_an_empty_shift(): void
    {
        $src = file_get_contents(app_path('Http/Controllers/PosController.php'));
        preg_match('/public function searchPayReceipts.*?\r?\n    }\r?\n/s', $src, $m);
        $this->assertStringContainsString('$hasCriteria', $m[0]);
        $this->assertStringNotContainsString("return response()->json(['success' => true, 'data' => []]);", $m[0]);
    }
}
