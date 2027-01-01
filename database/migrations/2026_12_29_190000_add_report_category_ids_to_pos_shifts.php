<?php

use Illuminate\Database\Migrations\Migration;
use Illuminate\Database\Schema\Blueprint;
use Illuminate\Support\Facades\Schema;

/** Categories picked at shift close for the shift report (null = all). */
return new class extends Migration
{
    public function up(): void
    {
        if (Schema::hasTable('pos_shifts') && ! Schema::hasColumn('pos_shifts', 'report_category_ids')) {
            Schema::table('pos_shifts', function (Blueprint $table) {
                $table->json('report_category_ids')->nullable();
            });
        }
    }

    public function down(): void
    {
        if (Schema::hasTable('pos_shifts') && Schema::hasColumn('pos_shifts', 'report_category_ids')) {
            Schema::table('pos_shifts', function (Blueprint $table) {
                $table->dropColumn('report_category_ids');
            });
        }
    }
};