<?php

use Illuminate\Database\Migrations\Migration;
use Illuminate\Support\Facades\DB;
use Illuminate\Support\Facades\Schema;

// Client point 4a (28 Dec): purchase lines can have a decimal quantity (e.g. 2.5 kg),
// like stock (warehouse_products / stock_reports are decimal(15,4)).
return new class extends Migration
{
    private array $tables = ['bill_products', 'purchase_products'];

    public function up(): void
    {
        foreach ($this->tables as $t) {
            if (Schema::hasTable($t) && Schema::hasColumn($t, 'quantity')) {
                DB::statement("ALTER TABLE `$t` MODIFY `quantity` DECIMAL(15,4) NOT NULL DEFAULT 0");
            }
        }
    }

    public function down(): void
    {
        foreach ($this->tables as $t) {
            if (Schema::hasTable($t) && Schema::hasColumn($t, 'quantity')) {
                DB::statement("ALTER TABLE `$t` MODIFY `quantity` INT NOT NULL DEFAULT 0");
            }
        }
    }
};
