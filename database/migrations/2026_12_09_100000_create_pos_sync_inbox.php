<?php

use Illuminate\Database\Migrations\Migration;
use Illuminate\Database\Schema\Blueprint;
use Illuminate\Support\Facades\Schema;

/**
 * POS LAN sync, write side (P4): events pushed by a cashier-app Server PC are stored first in
 * pos_sync_inbox (event_id unique: a repeat is a duplicate, never applied twice), then applied.
 * Sales made on the LAN keep the server and the receipt number the customer was given.
 */
return new class extends Migration
{
    public function up(): void
    {
        if (! Schema::hasTable('pos_sync_inbox')) {
            Schema::create('pos_sync_inbox', function (Blueprint $table) {
                $table->id();
                $table->unsignedBigInteger('pos_hub_id')->index();
                $table->uuid('event_id')->unique();
                $table->unsignedBigInteger('seq')->default(0);
                $table->string('type', 60);
                $table->longText('payload');
                $table->string('status', 20)->default('received'); // received / applied / rejected
                $table->text('error')->nullable();
                $table->unsignedBigInteger('cloud_ref')->nullable(); // e.g. pos.id
                $table->timestamp('applied_at')->nullable();
                $table->unsignedInteger('created_by')->index(); // company
                $table->timestamps();
                $table->index(['pos_hub_id', 'status']);
            });
        }

        Schema::table('pos', function (Blueprint $table) {
            if (! Schema::hasColumn('pos', 'pos_hub_id')) {
                $table->unsignedBigInteger('pos_hub_id')->nullable()->after('client_order_id');
            }
            if (! Schema::hasColumn('pos', 'hub_document_no')) {
                // The number printed on the customer's receipt by the LAN till (e.g. FR T03/2026/000123).
                $table->string('hub_document_no', 60)->nullable()->after('pos_hub_id');
            }
        });
    }

    public function down(): void
    {
        Schema::dropIfExists('pos_sync_inbox');
        Schema::table('pos', function (Blueprint $table) {
            foreach (['hub_document_no', 'pos_hub_id'] as $column) {
                if (Schema::hasColumn('pos', $column)) {
                    $table->dropColumn($column);
                }
            }
        });
    }
};
