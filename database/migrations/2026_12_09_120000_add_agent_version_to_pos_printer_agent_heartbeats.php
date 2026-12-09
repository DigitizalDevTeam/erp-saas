<?php

use Illuminate\Database\Migrations\Migration;
use Illuminate\Database\Schema\Blueprint;
use Illuminate\Support\Facades\Schema;

return new class extends Migration
{
    public function up(): void
    {
        if (Schema::hasTable('pos_printer_agent_heartbeats') && ! Schema::hasColumn('pos_printer_agent_heartbeats', 'agent_version')) {
            Schema::table('pos_printer_agent_heartbeats', function (Blueprint $table) {
                $table->string('agent_version', 32)->nullable()->after('machine_name');
            });
        }
    }

    public function down(): void
    {
        if (Schema::hasColumn('pos_printer_agent_heartbeats', 'agent_version')) {
            Schema::table('pos_printer_agent_heartbeats', function (Blueprint $table) {
                $table->dropColumn('agent_version');
            });
        }
    }
};
