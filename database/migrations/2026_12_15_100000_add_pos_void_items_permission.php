<?php

use Illuminate\Database\Migrations\Migration;
use Illuminate\Database\Schema\Blueprint;
use Illuminate\Support\Facades\DB;
use Illuminate\Support\Facades\Schema;
use Spatie\Permission\Models\Permission;
use Spatie\Permission\PermissionRegistrar;

/**
 * POS voids get their own permission, "pos void items". Only users with it
 * can void a sent item, or approve a cashier's void with their PIN or
 * password. Before, anyone with "manage pos" could, which at some
 * companies covered every Employee role.
 *
 * To change nothing on deploy, it is granted to every role that can void
 * today: the company role, roles with "pos restaurant manager" and roles
 * with "manage pos". Companies then untick it in Roles where they want.
 *
 * users.pos_void_blocked blocks one user (for example one manager)
 * without changing their role. pos_products.void_approved_by records
 * whose PIN or password approved a cashier's void.
 */
return new class extends Migration
{
    public function up()
    {
        if (Schema::hasTable('users') && ! Schema::hasColumn('users', 'pos_void_blocked')) {
            Schema::table('users', function (Blueprint $table) {
                $table->boolean('pos_void_blocked')->default(false);
            });
        }

        if (Schema::hasTable('pos_products') && ! Schema::hasColumn('pos_products', 'void_approved_by')) {
            Schema::table('pos_products', function (Blueprint $table) {
                $table->unsignedBigInteger('void_approved_by')->nullable();
            });
        }

        if (! Schema::hasTable('permissions') || ! Schema::hasTable('role_has_permissions') || ! Schema::hasTable('roles')) {
            return;
        }

        $permission = Permission::firstOrCreate(['name' => 'pos void items', 'guard_name' => 'web']);

        $roleIds = DB::table('role_has_permissions')
            ->join('permissions', 'permissions.id', '=', 'role_has_permissions.permission_id')
            ->whereIn('permissions.name', ['pos restaurant manager', 'manage pos'])
            ->distinct()
            ->pluck('role_has_permissions.role_id')
            ->merge(DB::table('roles')->where('name', 'company')->pluck('id'))
            ->unique();

        foreach ($roleIds as $roleId) {
            DB::table('role_has_permissions')->insertOrIgnore([
                'permission_id' => $permission->id,
                'role_id' => $roleId,
            ]);
        }

        app(PermissionRegistrar::class)->forgetCachedPermissions();
    }

    public function down()
    {
        if (Schema::hasTable('users') && Schema::hasColumn('users', 'pos_void_blocked')) {
            Schema::table('users', function (Blueprint $table) {
                $table->dropColumn('pos_void_blocked');
            });
        }
        if (Schema::hasTable('pos_products') && Schema::hasColumn('pos_products', 'void_approved_by')) {
            Schema::table('pos_products', function (Blueprint $table) {
                $table->dropColumn('void_approved_by');
            });
        }
        // The permission is left in place: roles may have been edited by hand.
    }
};
