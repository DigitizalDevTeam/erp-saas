<?php

use Illuminate\Database\Migrations\Migration;
use Illuminate\Database\Schema\Blueprint;
use Illuminate\Support\Facades\Schema;

/**
 * Printers for one POS PC (browser), on top of the branch printer setup.
 * Before: changing a printer on one PC changed it on every PC of the branch.
 */
return new class extends Migration
{
    public function up(): void
    {
        if (Schema::hasTable('pos_device_print_configs')) {
            return;
        }
        Schema::create('pos_device_print_configs', function (Blueprint $table) {
            $table->id();
            $table->unsignedBigInteger('branch_id');
            $table->unsignedBigInteger('created_by');
            $table->string('device_key', 64);
            $table->string('device_name', 100)->nullable();
            $table->boolean('use_own_printers')->default(false);
            $table->unsignedBigInteger('kitchen_printer_id')->nullable();
            $table->unsignedBigInteger('bar_printer_id')->nullable();
            $table->unsignedBigInteger('default_printer_id')->nullable();
            $table->timestamp('last_seen_at')->nullable();
            $table->timestamps();
            $table->unique(['branch_id', 'device_key'], 'pdpc_branch_device');
        });
    }

    public function down(): void
    {
        Schema::dropIfExists('pos_device_print_configs');
    }
};
