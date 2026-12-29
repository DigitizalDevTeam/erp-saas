<?php

use Illuminate\Database\Migrations\Migration;
use Illuminate\Database\Schema\Blueprint;
use Illuminate\Support\Facades\Schema;

/** Same-day table reservation on the restaurant POS: time (HH:MM) and a short note. */
return new class extends Migration
{
    public function up(): void
    {
        Schema::table('pos_tables', function (Blueprint $table) {
            if (! Schema::hasColumn('pos_tables', 'reserved_time')) {
                $table->string('reserved_time', 5)->nullable()->after('status');
            }
            if (! Schema::hasColumn('pos_tables', 'reservation_note')) {
                $table->string('reservation_note', 255)->nullable()->after('reserved_time');
            }
        });
    }

    public function down(): void
    {
        Schema::table('pos_tables', function (Blueprint $table) {
            foreach (['reservation_note', 'reserved_time'] as $col) {
                if (Schema::hasColumn('pos_tables', $col)) {
                    $table->dropColumn($col);
                }
            }
        });
    }
};