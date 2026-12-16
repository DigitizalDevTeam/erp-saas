<?php

use Illuminate\Database\Migrations\Migration;
use Illuminate\Database\Schema\Blueprint;
use Illuminate\Support\Facades\Schema;

return new class extends Migration
{
    public function up(): void
    {
        if (Schema::hasTable('pos_payments') && ! Schema::hasColumn('pos_payments', 'received_by')) {
            Schema::table('pos_payments', function (Blueprint $table) {
                $table->unsignedBigInteger('received_by')->nullable(); // who took the money
            });
        }
        if (Schema::hasTable('pos_table_assignments') && ! Schema::hasColumn('pos_table_assignments', 'via_transfer')) {
            Schema::table('pos_table_assignments', function (Blueprint $table) {
                $table->boolean('via_transfer')->default(false);
            });
        }
    }

    public function down(): void
    {
        if (Schema::hasColumn('pos_payments', 'received_by')) {
            Schema::table('pos_payments', fn (Blueprint $table) => $table->dropColumn('received_by'));
        }
        if (Schema::hasColumn('pos_table_assignments', 'via_transfer')) {
            Schema::table('pos_table_assignments', fn (Blueprint $table) => $table->dropColumn('via_transfer'));
        }
    }
};
