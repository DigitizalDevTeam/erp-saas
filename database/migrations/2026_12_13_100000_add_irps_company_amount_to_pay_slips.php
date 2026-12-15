<?php

use Illuminate\Database\Migrations\Migration;
use Illuminate\Database\Schema\Blueprint;
use Illuminate\Support\Facades\Schema;

/**
 * IRPS the company pays on the employee's behalf ("Company pays all"
 * burden mode). It is not deducted from the net salary, so it cannot
 * live in irps_amount, which is the employee withholding.
 */
return new class extends Migration
{
    public function up(): void
    {
        if (Schema::hasTable('pay_slips') && ! Schema::hasColumn('pay_slips', 'irps_company_amount')) {
            Schema::table('pay_slips', function (Blueprint $table) {
                $table->decimal('irps_company_amount', 15, 2)->default(0)->after('irps_amount');
            });
        }
    }

    public function down(): void
    {
        if (Schema::hasTable('pay_slips') && Schema::hasColumn('pay_slips', 'irps_company_amount')) {
            Schema::table('pay_slips', function (Blueprint $table) {
                $table->dropColumn('irps_company_amount');
            });
        }
    }
};
