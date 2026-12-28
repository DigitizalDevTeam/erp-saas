<?php

use Illuminate\Database\Migrations\Migration;
use Illuminate\Database\Schema\Blueprint;
use Illuminate\Support\Facades\Schema;

// Danilo point 9: keep the waiter who opened an order when its table is
// transferred to another waiter.
return new class extends Migration
{
    public function up(): void
    {
        if (! Schema::hasColumn('pos', 'opened_by_user_id')) {
            Schema::table('pos', function (Blueprint $table) {
                $table->unsignedBigInteger('opened_by_user_id')->nullable()->after('pos_user_id');
            });
        }
    }

    public function down(): void
    {
        if (Schema::hasColumn('pos', 'opened_by_user_id')) {
            Schema::table('pos', function (Blueprint $table) {
                $table->dropColumn('opened_by_user_id');
            });
        }
    }
};