<?php

use App\Services\StockReportWarehouseResolver;
use Illuminate\Database\Migrations\Migration;
use Illuminate\Database\Schema\Blueprint;
use Illuminate\Support\Facades\DB;
use Illuminate\Support\Facades\Schema;

/**
 * Warehouse of each stock movement, for the warehouse filter in Product
 * transactions. Old rows are filled from their documents (MySQL only).
 */
return new class extends Migration
{
    public function up(): void
    {
        if (! Schema::hasColumn('stock_reports', 'warehouse_id')) {
            Schema::table('stock_reports', function (Blueprint $table) {
                $table->unsignedBigInteger('warehouse_id')->nullable()->after('type_id');
                $table->index(['created_by', 'warehouse_id'], 'stock_reports_creator_warehouse');
            });
        }
        if (DB::getDriverName() === 'mysql') {
            StockReportWarehouseResolver::backfill();
        }
    }

    public function down(): void
    {
        if (Schema::hasColumn('stock_reports', 'warehouse_id')) {
            Schema::table('stock_reports', function (Blueprint $table) {
                $table->dropIndex('stock_reports_creator_warehouse');
                $table->dropColumn('warehouse_id');
            });
        }
    }
};
