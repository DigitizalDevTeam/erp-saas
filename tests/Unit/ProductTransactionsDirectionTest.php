<?php

namespace Tests\Unit;

use App\Http\Controllers\ProductReportsController;
use PHPUnit\Framework\TestCase;

/**
 * Product transactions report: a POS void / removed line is stored as type
 * "pos" with a negative quantity. It must show as IN with a positive quantity
 * (stock came back), not as "OUT -216".
 */
class ProductTransactionsDirectionTest extends TestCase
{
    private function dir(string $type, float $qty): array
    {
        $c = (new \ReflectionClass(ProductReportsController::class))->newInstanceWithoutConstructor();

        return $c->stockMovementDirection($type, $qty);
    }

    public function test_pos_sale_is_out_positive(): void
    {
        $this->assertSame(['out', 216.0], $this->dir('pos', 216));
    }

    public function test_pos_void_return_is_in_positive(): void
    {
        $this->assertSame(['in', 216.0], $this->dir('pos', -216));
        $this->assertSame(['in', 0.15], $this->dir('pos', -0.15));
    }

    public function test_in_types_stay_in(): void
    {
        foreach (['purchase', 'bill', 'manually', 'transfer_in', 'transfer_reversal_in'] as $t) {
            $this->assertSame(['in', 10.0], $this->dir($t, 10), $t);
        }
    }

    public function test_out_types_stay_out(): void
    {
        foreach (['invoice', 'transfer_out', 'warehouse_loss', 'transfer_reversal_out'] as $t) {
            $this->assertSame(['out', 5.0], $this->dir($t, 5), $t);
        }
    }

    public function test_negative_in_type_shows_out(): void
    {
        $this->assertSame(['out', 3.0], $this->dir('manually', -3));
    }
}
