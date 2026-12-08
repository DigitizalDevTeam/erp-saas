<?php

use Illuminate\Database\Migrations\Migration;
use Illuminate\Database\Schema\Blueprint;
use Illuminate\Support\Facades\DB;
use Illuminate\Support\Facades\Hash;
use Illuminate\Support\Facades\Schema;

/**
 * ERP SAAS CASHIER APP (LAN POS) — phase 1: a shop's Server PC ("hub") pairs with the company,
 * downloads POS data and reports the PCs paired with it.
 *
 * - pos_hubs: one row per Server PC (company, branches it runs, status).
 * - pos_hub_pairing_codes: one-time codes (15 minutes) shown on POS → LAN servers.
 * - pos_hub_devices: the tills / production screens paired with a hub (sent in its heartbeat).
 * - branches.pos_mode: web (browser POS) or lan (sold by the cashier app; the cloud only receives).
 * - users.pos_pin_hash: bcrypt of the POS PIN, so the hub can check PINs offline without plain text.
 */
return new class extends Migration
{
    public function up(): void
    {
        if (! Schema::hasTable('pos_hubs')) {
            Schema::create('pos_hubs', function (Blueprint $table) {
                $table->bigIncrements('id');
                $table->unsignedBigInteger('created_by')->index(); // company
                $table->string('name');
                $table->json('branch_ids');
                $table->string('machine_name')->nullable();
                $table->string('app_version', 50)->nullable();
                $table->timestamp('paired_at')->nullable();
                $table->timestamp('last_heartbeat_at')->nullable();
                $table->unsignedInteger('queue_size')->default(0);
                $table->text('last_error')->nullable();
                $table->timestamp('revoked_at')->nullable();
                $table->unsignedBigInteger('paired_by')->nullable();
                $table->timestamps();
            });
        }

        if (! Schema::hasTable('pos_hub_pairing_codes')) {
            Schema::create('pos_hub_pairing_codes', function (Blueprint $table) {
                $table->bigIncrements('id');
                $table->unsignedBigInteger('created_by')->index();
                $table->unsignedBigInteger('pos_hub_id')->nullable(); // set when replacing a server
                $table->string('name');
                $table->json('branch_ids');
                $table->string('code_hash', 64)->unique();
                $table->timestamp('expires_at');
                $table->timestamp('used_at')->nullable();
                $table->unsignedBigInteger('issued_by')->nullable();
                $table->timestamps();
            });
        }

        if (! Schema::hasTable('pos_hub_devices')) {
            Schema::create('pos_hub_devices', function (Blueprint $table) {
                $table->bigIncrements('id');
                $table->unsignedBigInteger('pos_hub_id')->index();
                $table->unsignedBigInteger('created_by')->index();
                $table->string('device_uid', 64);
                $table->string('app_id', 16)->nullable();
                $table->string('name');
                $table->string('type', 20)->default('retail'); // server, backoffice, pos, retail, restaurant, production
                $table->unsignedBigInteger('branch_id')->nullable();
                $table->json('zones')->nullable();
                $table->string('status', 20)->default('offline');
                $table->string('app_version', 50)->nullable();
                $table->timestamp('last_seen_at')->nullable();
                $table->timestamp('revoked_at')->nullable();
                $table->timestamps();
                $table->unique(['pos_hub_id', 'device_uid']);
            });
        }

        if (Schema::hasTable('branches') && ! Schema::hasColumn('branches', 'pos_mode')) {
            Schema::table('branches', function (Blueprint $table) {
                $table->string('pos_mode', 10)->default('web');
            });
        }

        if (Schema::hasTable('users') && ! Schema::hasColumn('users', 'pos_pin_hash')) {
            Schema::table('users', function (Blueprint $table) {
                $table->string('pos_pin_hash')->nullable();
            });

            if (Schema::hasColumn('users', 'pos_pin')) {
                DB::table('users')->whereNotNull('pos_pin')->where('pos_pin', '!=', '')
                    ->select(['id', 'pos_pin'])->orderBy('id')
                    ->chunkById(200, function ($users) {
                        foreach ($users as $user) {
                            DB::table('users')->where('id', $user->id)->update(['pos_pin_hash' => Hash::make((string) $user->pos_pin)]);
                        }
                    });
            }
        }
    }

    public function down(): void
    {
        Schema::dropIfExists('pos_hub_devices');
        Schema::dropIfExists('pos_hub_pairing_codes');
        Schema::dropIfExists('pos_hubs');
        if (Schema::hasTable('branches') && Schema::hasColumn('branches', 'pos_mode')) {
            Schema::table('branches', fn (Blueprint $table) => $table->dropColumn('pos_mode'));
        }
        if (Schema::hasTable('users') && Schema::hasColumn('users', 'pos_pin_hash')) {
            Schema::table('users', fn (Blueprint $table) => $table->dropColumn('pos_pin_hash'));
        }
    }
};
