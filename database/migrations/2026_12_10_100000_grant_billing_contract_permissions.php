<?php

use Illuminate\Database\Migrations\Migration;
use Illuminate\Support\Facades\DB;
use Illuminate\Support\Facades\Schema;
use Spatie\Permission\Models\Permission;
use Spatie\Permission\PermissionRegistrar;

/**
 * Billing Contracts / Billing Dashboard / Billing Reports were missing from
 * the Sales menu for every existing company: the pages require
 * "manage billing contracts" (and "approve billing contracts" to approve),
 * which only the fresh-install seeder creates, and the sidebar permission
 * menu.accounting_system.sales.billing_contracts was granted to no role.
 *
 * Grants all three to the company role and to every role that already sees
 * Invoice in the Sales menu (admin / accounting roles). POS-only roles
 * (Cashier, Waiter, Kitchen, ...) are left alone. Admins can still change
 * any role in Roles afterwards. Only adds rows; nothing is removed.
 */
return new class extends Migration
{
    public function up()
    {
        if (! Schema::hasTable('permissions') || ! Schema::hasTable('role_has_permissions') || ! Schema::hasTable('roles')) {
            return;
        }

        $permissions = [
            Permission::firstOrCreate(['name' => 'manage billing contracts', 'guard_name' => 'web']),
            Permission::firstOrCreate(['name' => 'approve billing contracts', 'guard_name' => 'web']),
            Permission::firstOrCreate(['name' => 'menu.accounting_system.sales.billing_contracts', 'guard_name' => 'web']),
        ];

        $invoiceMenuRoleIds = DB::table('role_has_permissions')
            ->join('permissions', 'permissions.id', '=', 'role_has_permissions.permission_id')
            ->whereIn('permissions.name', ['menu.accounting_system.sales.invoice', 'manage invoice'])
            ->distinct()
            ->pluck('role_has_permissions.role_id');

        $companyRoleIds = DB::table('roles')->where('name', 'company')->pluck('id');

        $roleIds = $invoiceMenuRoleIds->merge($companyRoleIds)->unique()->values();

        foreach ($roleIds as $roleId) {
            foreach ($permissions as $permission) {
                DB::table('role_has_permissions')->insertOrIgnore([
                    'permission_id' => $permission->id,
                    'role_id' => $roleId,
                ]);
            }
        }

        app(PermissionRegistrar::class)->forgetCachedPermissions();
    }

    public function down()
    {
        // Permissions are left in place: removing them could take access
        // away from roles an admin has since configured by hand.
    }
};
