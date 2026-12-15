<?php

use Illuminate\Database\Migrations\Migration;
use Illuminate\Database\Schema\Blueprint;
use Illuminate\Support\Facades\Schema;

/**
 * A Store Check only recorded the count; the differences were never
 * applied to the stock. These columns record when a store check's
 * differences were applied, by whom, and the quantity applied per line,
 * so a store check can be applied once only.
 */
return new class extends Migration
{
    public function up(): void
    {
        if (Schema::hasTable('stock_audits')) {
            Schema::table('stock_audits', function (Blueprint $table) {
                if (! Schema::hasColumn('stock_audits', 'applied_at')) {
                    $table->timestamp('applied_at')->nullable();
                }
                if (! Schema::hasColumn('stock_audits', 'applied_by')) {
                    $table->unsignedBigInteger('applied_by')->nullable();
                }
            });
        }

        if (Schema::hasTable('stock_audit_lines') && ! Schema::hasColumn('stock_audit_lines', 'adjusted_quantity')) {
            Schema::table('stock_audit_lines', function (Blueprint $table) {
                $table->decimal('adjusted_quantity', 15, 4)->nullable();
            });
        }
    }

    public function down(): void
    {
        if (Schema::hasTable('stock_audits')) {
            Schema::table('stock_audits', function (Blueprint $table) {
                foreach (['applied_at', 'applied_by'] as $col) {
                    if (Schema::hasColumn('stock_audits', $col)) {
                        $table->dropColumn($col);
                    }
                }
            });
        }
        if (Schema::hasTable('stock_audit_lines') && Schema::hasColumn('stock_audit_lines', 'adjusted_quantity')) {
            Schema::table('stock_audit_lines', function (Blueprint $table) {
                $table->dropColumn('adjusted_quantity');
            });
        }
    }
};
