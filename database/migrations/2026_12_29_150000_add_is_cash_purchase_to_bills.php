<?php

use Illuminate\Database\Migrations\Migration;
use Illuminate\Database\Schema\Blueprint;
use Illuminate\Support\Facades\Schema;

/** Purchases paid on the spot ("Cash Purchase" / Compra a dinheiro). */
return new class extends Migration
{
    public function up(): void
    {
        if (! Schema::hasColumn('bills', 'is_cash_purchase')) {
            Schema::table('bills', function (Blueprint $table) {
                $table->boolean('is_cash_purchase')->default(false)->after('type');
            });
        }
    }

    public function down(): void
    {
        if (Schema::hasColumn('bills', 'is_cash_purchase')) {
            Schema::table('bills', function (Blueprint $table) {
                $table->dropColumn('is_cash_purchase');
            });
        }
    }
};