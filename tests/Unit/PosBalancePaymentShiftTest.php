<?php

namespace Tests\Unit;

use App\Models\Pos;
use App\Services\PosShiftReportService;
use Illuminate\Support\Facades\DB;
use Illuminate\Support\Facades\Schema;
use Tests\TestCase;

/**
 * Hoya Hoya, 2027-01-02: Bernardo received 1,950 MT cash from a client paying
 * old debt. The payment made a "cash sale" POS document AND an invoice
 * payment on the shift, so the shift expected the 1,950 twice (5,700
 * instead of 3,750) and always looked 1,950 short. A debt payment is now a
 * Receipt (#RC numbering) and counts once, never as a sale.
 */
class PosBalancePaymentShiftTest extends TestCase
{
    protected function setUp(): void
    {
        parent::setUp();

        Schema::create('pos_shifts', function ($t) {
            $t->increments('id');
            $t->string('status')->default('open');
            $t->decimal('difference', 15, 2)->nullable();
            $t->timestamps();
        });
        Schema::create('pos', function ($t) {
            $t->increments('id');
            $t->integer('pos_id')->nullable();
            $t->integer('shift_id')->nullable();
            $t->string('order_type')->nullable();
            $t->string('document_type')->nullable();
            $t->timestamp('cancelled_at')->nullable();
            $t->integer('created_by')->nullable();
            $t->timestamps();
        });
        Schema::create('pos_payments', function ($t) {
            $t->increments('id');
            $t->integer('pos_id');
            $t->string('payment_method')->nullable();
            $t->decimal('amount', 15, 2)->default(0);
            $t->timestamps();
        });
        Schema::create('invoice_payments', function ($t) {
            $t->increments('id');
            $t->integer('invoice_id')->default(0);
            $t->integer('pos_shift_id')->nullable();
            $t->integer('payment_method')->default(0);
            $t->decimal('amount', 15, 2)->default(0);
            $t->timestamps();
        });
        Schema::create('pos_cash_drops', function ($t) {
            $t->increments('id');
            $t->integer('shift_id');
            $t->decimal('amount', 15, 2)->default(0);
            $t->timestamps();
        });

        DB::table('pos_shifts')->insert(['id' => 283, 'status' => 'closed', 'difference' => 0]);
        // A cash sale of 1,800 and a card sale of 19,100.
        DB::table('pos')->insert([
            ['id' => 1, 'pos_id' => 1140, 'shift_id' => 283, 'order_type' => 'dine_in', 'document_type' => 'cash_sale', 'created_by' => 79],
            ['id' => 2, 'pos_id' => 1141, 'shift_id' => 283, 'order_type' => 'dine_in', 'document_type' => 'cash_sale', 'created_by' => 79],
            // Herinques pays 1,950 cash of old debt (document made by the old code: a cash sale).
            ['id' => 3, 'pos_id' => 1147, 'shift_id' => 283, 'order_type' => 'balance_payment', 'document_type' => 'cash_sale', 'created_by' => 79],
            // ROOM 118 pays 9,760 by card (new code: a receipt).
            ['id' => 4, 'pos_id' => 1, 'shift_id' => 283, 'order_type' => 'balance_payment', 'document_type' => 'receipt', 'created_by' => 79],
        ]);
        DB::table('pos_payments')->insert([
            ['pos_id' => 1, 'payment_method' => 'cash', 'amount' => 1800],
            ['pos_id' => 2, 'payment_method' => 'card', 'amount' => 19100],
            ['pos_id' => 3, 'payment_method' => 'cash', 'amount' => 1950],
            ['pos_id' => 4, 'payment_method' => 'card', 'amount' => 9760],
        ]);
        DB::table('invoice_payments')->insert([
            ['invoice_id' => 1168, 'pos_shift_id' => 283, 'payment_method' => 0, 'amount' => 1950],
            ['invoice_id' => 269, 'pos_shift_id' => 283, 'payment_method' => 1, 'amount' => 9760],
        ]);
    }

    protected function tearDown(): void
    {
        foreach (['pos_cash_drops', 'invoice_payments', 'pos_payments', 'pos', 'pos_shifts'] as $t) {
            Schema::dropIfExists($t);
        }
        parent::tearDown();
    }

    public function test_debt_payments_are_not_sales(): void
    {
        $ids = PosShiftReportService::withoutBalancePayments(collect([1, 2, 3, 4]));
        $this->assertSame([1, 2], $ids->all());
    }

    public function test_debt_payments_received_split_cash_and_card(): void
    {
        $this->assertSame(['cash' => 1950.0, 'other' => 9760.0], PosShiftReportService::balancePaymentsReceived([283]));
        $this->assertSame(['cash' => 0.0, 'other' => 0.0], PosShiftReportService::balancePaymentsReceived([]));
    }

    public function test_shift_counts_the_debt_payment_once(): void
    {
        $summary = (new PosShiftReportService())->buildSummaryFast(collect([283]), 79);

        // Drawer: 1,800 of sales + 1,950 received = 3,750 (was 5,700).
        $this->assertSame(3750.0, (float) $summary['cash_total']);
        // Card: 19,100 of sales + 9,760 received, the 9,760 only once.
        $this->assertSame(28860.0, (float) $summary['card_total']);
    }

    public function test_receipt_document_type_has_its_own_prefix_and_label(): void
    {
        $this->assertSame(Pos::DOCUMENT_TYPE_RECEIPT, Pos::normalizeDocumentType('receipt'));
        $this->assertSame('#RC', Pos::documentTypePrefix('receipt', []));
        $this->assertSame('#PDV', Pos::documentTypePrefix('cash_sale', []));
        $this->assertSame(__('Receipt'), Pos::documentTypeLabel('receipt'));
    }
}
