<?php

namespace Tests\Unit;

use App\Models\Pos;
use App\Models\PosPayment;
use App\Models\PosShift;
use App\Models\User;
use App\Services\PosPaymentShiftService;
use App\Services\PosShiftOpenTablesService;
use Illuminate\Support\Facades\DB;
use Illuminate\Support\Facades\Route;
use Illuminate\Support\Facades\Schema;
use Tests\TestCase;

/**
 * Hoya Hoya, 2026-12-16: table 07 (7,175) was transferred to Jorge's shift
 * (189), Elca (190) received the money, and it counted as Jorge's sale.
 * Jorge's own 560 sale was opened on Elca's shift because his screen still
 * held the shift of her table. The money follows the person who receives it.
 */
class PosPaymentShiftTest extends TestCase
{
    private PosPaymentShiftService $service;

    protected function setUp(): void
    {
        parent::setUp();

        Schema::create('users', function ($t) {
            $t->increments('id');
            $t->string('name')->nullable();
            $t->string('type')->nullable();
            $t->integer('created_by')->default(0);
            $t->integer('default_company_id')->nullable();
            $t->timestamps();
        });
        Schema::create('pos_shifts', function ($t) {
            $t->increments('id');
            $t->integer('branch_id')->nullable();
            $t->integer('user_id')->nullable();
            $t->string('status')->default('open');
            $t->integer('created_by')->nullable();
            $t->timestamp('opened_at')->nullable();
            $t->timestamps();
        });
        Schema::create('pos', function ($t) {
            $t->increments('id');
            $t->integer('pos_id')->nullable();
            $t->integer('branch_id')->nullable();
            $t->integer('table_id')->nullable();
            $t->integer('shift_id')->nullable();
            $t->timestamp('cancelled_at')->nullable();
            $t->integer('created_by')->nullable();
            $t->timestamps();
        });
        Schema::create('pos_products', function ($t) {
            $t->increments('id');
            $t->integer('pos_id');
            $t->string('status')->nullable();
            $t->timestamp('voided_at')->nullable();
            $t->timestamp('removed_from_cart_at')->nullable();
            $t->timestamps();
        });
        Schema::create('pos_payments', function ($t) {
            $t->increments('id');
            $t->integer('pos_id');
            $t->decimal('amount', 15, 2)->default(0);
            $t->integer('created_by')->nullable();
            $t->timestamps();
        });
        Schema::create('pos_tables', function ($t) {
            $t->increments('id');
            $t->string('name')->nullable();
            $t->string('status')->nullable();
            $t->integer('current_guests')->nullable();
            $t->string('customer_name')->nullable();
            $t->integer('waiter_user_id')->nullable();
            $t->integer('created_by')->nullable();
            $t->timestamps();
        });
        Schema::create('pos_table_assignments', function ($t) {
            $t->increments('id');
            $t->integer('shift_id');
            $t->integer('table_id');
            $t->integer('user_id');
            $t->timestamp('assigned_at')->nullable();
            $t->timestamp('unassigned_at')->nullable();
            $t->integer('created_by')->nullable();
            $t->timestamps();
        });
        foreach (['permissions', 'roles'] as $name) {
            Schema::create($name, function ($t) {
                $t->increments('id');
                $t->string('name');
                $t->string('guard_name');
                $t->timestamps();
            });
        }
        (require database_path('migrations/2026_12_17_100000_add_receiver_to_pos_payments.php'))->up();

        DB::table('users')->insert([
            ['id' => 79, 'name' => 'Hoya', 'type' => 'company', 'created_by' => 2],
            ['id' => 130, 'name' => 'Armando', 'type' => 'Cashier', 'created_by' => 79],
            ['id' => 129, 'name' => 'Jorge', 'type' => 'Cashier', 'created_by' => 79],
            ['id' => 132, 'name' => 'Elca', 'type' => 'Cashier', 'created_by' => 79],
        ]);
        DB::table('pos_shifts')->insert([
            ['id' => 187, 'branch_id' => 41, 'user_id' => 130, 'status' => 'open', 'created_by' => 79, 'opened_at' => '2026-12-16 07:04:39'],
            ['id' => 189, 'branch_id' => 41, 'user_id' => 129, 'status' => 'open', 'created_by' => 79, 'opened_at' => '2026-12-16 14:16:49'],
            ['id' => 190, 'branch_id' => 41, 'user_id' => 132, 'status' => 'open', 'created_by' => 79, 'opened_at' => '2026-12-16 14:45:00'],
        ]);
        DB::table('pos_tables')->insert(['id' => 34, 'name' => '07', 'status' => 'occupied', 'created_by' => 79]);
        DB::table('pos')->insert(['id' => 672, 'pos_id' => 444, 'branch_id' => 41, 'table_id' => 34, 'shift_id' => 187, 'created_by' => 79]);
        DB::table('pos_products')->insert(['pos_id' => 672, 'status' => 'pending']);

        $this->service = new PosPaymentShiftService();
    }

    protected function tearDown(): void
    {
        foreach (['permissions', 'roles', 'pos_table_assignments', 'pos_tables', 'pos_payments', 'pos_products', 'pos', 'pos_shifts', 'users'] as $t) {
            Schema::dropIfExists($t);
        }
        $cache = new \ReflectionProperty(\App\Services\RestaurantCartDraftStore::class, 'tableExists');
        $cache->setAccessible(true);
        $cache->setValue(null, null);

        parent::tearDown();
    }

    private function signIn(int $userId): void
    {
        $this->be(User::findOrFail($userId));
        session(['pos_pin_user_id' => $userId]);
    }

    private function releaseTable(int $tableId, int $shiftId): void
    {
        $ctl = (new \ReflectionClass(\App\Http\Controllers\PosController::class))->newInstanceWithoutConstructor();
        $m = new \ReflectionMethod($ctl, 'closeRestaurantTableIfFullyPaid');
        $m->setAccessible(true);
        $m->invoke($ctl, $tableId, 79, $shiftId);
    }

    public function test_money_counts_on_the_shift_of_the_person_who_receives_it(): void
    {
        $this->signIn(130);
        (new PosShiftOpenTablesService())->transfer(PosShift::find(187), PosShift::find(189), [34]);
        $this->assertSame(189, (int) Pos::find(672)->shift_id, 'transferred to Jorge');

        $this->signIn(132);
        $payment = new PosPayment();
        $payment->pos_id = 672;
        $payment->amount = 7175;
        $payment->created_by = 79;
        $payment->save();
        $this->service->moveToReceiver(Pos::find(672), $this->service->ownOpenShift(41));

        $this->assertSame(190, (int) Pos::find(672)->shift_id, 'counts for Elca');
        $this->assertSame(132, (int) $payment->fresh()->received_by);
    }

    public function test_transferred_table_leaves_the_shift_after_payment(): void
    {
        $this->signIn(130);
        DB::table('pos_table_assignments')->insert(['shift_id' => 190, 'table_id' => 34, 'user_id' => 132, 'created_by' => 79]); // her normal section
        (new PosShiftOpenTablesService())->transfer(PosShift::find(187), PosShift::find(189), [34]);

        $this->releaseTable(34, 189);
        $this->assertTrue(DB::table('pos_table_assignments')->where('shift_id', 189)->whereNull('unassigned_at')->exists(), 'still unpaid');

        DB::table('pos_payments')->insert(['pos_id' => 672, 'amount' => 7175]);
        $this->releaseTable(34, 189);

        $this->assertFalse(DB::table('pos_table_assignments')->where('shift_id', 189)->whereNull('unassigned_at')->exists());
        $this->assertTrue(DB::table('pos_table_assignments')->where('shift_id', 190)->whereNull('unassigned_at')->exists(), 'normal assignment stays');
        $this->assertSame('available', DB::table('pos_tables')->where('id', 34)->value('status'));
    }

    public function test_table_stays_occupied_while_another_check_is_unpaid_on_another_shift(): void
    {
        DB::table('pos')->insert(['id' => 673, 'branch_id' => 41, 'table_id' => 34, 'shift_id' => 189, 'created_by' => 79]);
        DB::table('pos_products')->insert(['pos_id' => 673]);
        DB::table('pos')->where('id', 672)->update(['shift_id' => 190]);
        DB::table('pos_payments')->insert(['pos_id' => 672, 'amount' => 100]);
        $this->signIn(132);

        $this->releaseTable(34, 190);

        $this->assertSame('occupied', DB::table('pos_tables')->where('id', 34)->value('status'));
    }

    public function test_new_table_opens_on_own_shift_even_if_screen_holds_another_one(): void
    {
        $this->signIn(129);

        $this->assertSame(189, $this->service->shiftForNewOrder(190, 41, '27'));

        // Unsent items already on the other shift stay visible.
        session(['pos_restaurant_cart' => ['27_190' => ['1' => ['quantity' => 1]]]]);
        $this->assertSame(190, $this->service->shiftForNewOrder(190, 41, '27'));
    }

    public function test_person_without_open_shift_cannot_receive_a_restaurant_payment(): void
    {
        DB::table('pos_tables')->where('id', 34)->update(['status' => 'occupied']);
        Schema::table('pos_tables', fn ($t) => $t->integer('branch_id')->nullable());
        DB::table('pos_tables')->update(['branch_id' => 41]);
        DB::table('pos_shifts')->where('id', 190)->update(['status' => 'closed']);
        $ctl = (new \ReflectionClass(\App\Http\Controllers\PosController::class))->newInstanceWithoutConstructor();
        $m = new \ReflectionMethod($ctl, 'receiverShiftMissingMessage');
        $m->setAccessible(true);
        $req = fn (array $d) => \Illuminate\Http\Request::create('/pos/data/store', 'GET', $d);

        $this->signIn(132);
        $this->assertNotNull($m->invoke($ctl, $req(['pos_table_id' => 34, 'pos_order_type' => 'dine_in', 'pos_shift_id' => 189])));
        $this->assertNull($m->invoke($ctl, $req(['pos_order_type' => ''])), 'retail is not affected');
        $this->assertNull($m->invoke($ctl, $req(['pos_order_type' => 'dine_in'])), 'retail page without shift is not affected');

        $this->signIn(129);
        $this->assertNull($m->invoke($ctl, $req(['pos_table_id' => 34, 'pos_order_type' => 'dine_in', 'pos_shift_id' => 190])));
    }

    public function test_void_and_merge_routes_set_the_company_time_zone(): void
    {
        foreach (['void-line', 'delete-lines', 'join-tables', 'move-table', 'transfer-items', 'split-order'] as $name) {
            $this->assertContains('XSS', Route::getRoutes()->getByName('pos.restaurant.' . $name)->gatherMiddleware(), $name);
        }
    }
}
