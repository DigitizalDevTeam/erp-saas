<?php

use Illuminate\Database\Migrations\Migration;
use Illuminate\Database\Schema\Blueprint;
use Illuminate\Support\Facades\Schema;

/** Which Print Agent PC took each job, to trace double / wrong-printer prints. */
return new class extends Migration
{
    public function up(): void
    {
        if (! Schema::hasColumn('pos_print_jobs', 'claimed_by_machine')) {
            Schema::table('pos_print_jobs', function (Blueprint $table) {
                $table->string('claimed_by_machine', 100)->nullable()->after('claimed_at');
            });
        }
    }

    public function down(): void
    {
        if (Schema::hasColumn('pos_print_jobs', 'claimed_by_machine')) {
            Schema::table('pos_print_jobs', function (Blueprint $table) {
                $table->dropColumn('claimed_by_machine');
            });
        }
    }
};
