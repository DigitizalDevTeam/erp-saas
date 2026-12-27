<?php

use Illuminate\Database\Migrations\Migration;
use Illuminate\Database\Schema\Blueprint;
use Illuminate\Support\Facades\Schema;

/**
 * Which printers each Print Agent PC has. Several PCs can run the agent for
 * one branch; a job must only go to a PC that has its printer, or it fails
 * with "Printer not found on this PC".
 */
return new class extends Migration
{
    public function up(): void
    {
        if (Schema::hasTable('pos_agent_machine_printers')) {
            return;
        }
        Schema::create('pos_agent_machine_printers', function (Blueprint $table) {
            $table->id();
            $table->unsignedBigInteger('branch_id');
            $table->string('machine_name', 191);
            $table->string('system_name', 255);
            $table->timestamp('last_seen_at')->nullable();
            $table->timestamps();
            $table->index(['branch_id', 'machine_name'], 'pamp_branch_machine');
        });
    }

    public function down(): void
    {
        Schema::dropIfExists('pos_agent_machine_printers');
    }
};
