<?php

use Illuminate\Database\Migrations\Migration;
use Illuminate\Database\Schema\Blueprint;
use Illuminate\Support\Facades\Schema;

// Client point 6 (28 Dec): the POS client belongs to the table, not to the screen.
return new class extends Migration
{
    public function up(): void
    {
        if (Schema::hasTable('pos_tables') && ! Schema::hasColumn('pos_tables', 'customer_id')) {
            Schema::table('pos_tables', function (Blueprint $table) {
                $table->unsignedBigInteger('customer_id')->nullable()->after('customer_name');
            });
        }
    }

    public function down(): void
    {
        if (Schema::hasTable('pos_tables') && Schema::hasColumn('pos_tables', 'customer_id')) {
            Schema::table('pos_tables', function (Blueprint $table) {
                $table->dropColumn('customer_id');
            });
        }
    }
};