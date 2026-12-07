<?php

use Illuminate\Database\Migrations\Migration;
use Illuminate\Database\Schema\Blueprint;
use Illuminate\Support\Facades\Schema;

/**
 * Unsent restaurant POS items ("drafts") per company and cart key
 * (`{table}_{shift}`, `delivery_{shift}`, `takeaway_{shift}`, `pos_{id}`).
 *
 * They used to live only in the PHP session, so a session timeout, logout
 * or Switch User threw them away. The database copy is now the source of
 * truth; the session only mirrors it for the duration of a request.
 */
return new class extends Migration
{
    public function up(): void
    {
        if (Schema::hasTable('pos_restaurant_cart_drafts')) {
            return;
        }

        Schema::create('pos_restaurant_cart_drafts', function (Blueprint $table) {
            $table->id();
            $table->unsignedBigInteger('created_by');
            $table->string('cart_key', 64);
            $table->longText('items');
            $table->unsignedBigInteger('updated_by')->nullable();
            $table->timestamps();

            $table->unique(['created_by', 'cart_key']);
        });
    }

    public function down(): void
    {
        Schema::dropIfExists('pos_restaurant_cart_drafts');
    }
};
