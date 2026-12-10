<?php

use Illuminate\Database\Migrations\Migration;
use Illuminate\Database\Schema\Blueprint;
use Illuminate\Support\Facades\DB;
use Illuminate\Support\Facades\Schema;

/**
 * Receipts get their own sequence per company (RC00001, RC00002, ...) instead of the global payment id.
 * Existing receipts are numbered once, per company, in date order. Treasury receipts keep the number
 * Treasury gave them and are left out of this sequence.
 */
return new class extends Migration
{
    public function up(): void
    {
        if (! Schema::hasColumn('invoice_payments', 'receipt_number')) {
            Schema::table('invoice_payments', function (Blueprint $table) {
                $table->unsignedInteger('receipt_number')->nullable()->after('invoice_id');
                $table->index('receipt_number');
            });
        }

        $rows = DB::table('invoice_payments as p')
            ->join('invoices as i', 'i.id', '=', 'p.invoice_id')
            ->whereNull('p.receipt_number')
            ->where(fn ($w) => $w->whereNull('p.description')->orWhere('p.description', 'not like', 'Treasury receipt%'))
            ->orderBy('i.created_by')->orderBy('p.date')->orderBy('p.id')
            ->get(['p.id', 'i.created_by']);

        $next = [];
        foreach ($rows as $row) {
            $company = (int) $row->created_by;
            if (! isset($next[$company])) {
                $next[$company] = (int) DB::table('invoice_payments as p')
                    ->join('invoices as i', 'i.id', '=', 'p.invoice_id')
                    ->where('i.created_by', $company)->max('p.receipt_number');
            }
            $next[$company]++;
            DB::table('invoice_payments')->where('id', $row->id)->update(['receipt_number' => $next[$company]]);
        }
    }

    public function down(): void
    {
        if (Schema::hasColumn('invoice_payments', 'receipt_number')) {
            Schema::table('invoice_payments', function (Blueprint $table) {
                $table->dropIndex(['receipt_number']);
                $table->dropColumn('receipt_number');
            });
        }
    }
};
