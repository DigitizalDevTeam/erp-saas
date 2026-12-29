<?php
use Illuminate\Database\Migrations\Migration;
use Illuminate\Support\Facades\DB;
return new class extends Migration {
    // POS prices are stored net of VAT; with 2 decimals the VAT-included total came out with cents
    // (2.000,00 -> 1.724,14 -> 1.999,9984). 6 decimals keep the invoice total exactly the bill amount.
    public function up(): void { DB::statement('ALTER TABLE invoice_products MODIFY price DECIMAL(16,6) NOT NULL DEFAULT 0'); }
    public function down(): void { DB::statement('ALTER TABLE invoice_products MODIFY price DECIMAL(16,2) NOT NULL DEFAULT 0'); }
};
