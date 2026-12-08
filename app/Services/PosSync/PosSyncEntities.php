<?php

namespace App\Services\PosSync;

use App\Models\PosHub;
use Illuminate\Database\Query\Builder;
use Illuminate\Support\Collection;
use Illuminate\Support\Facades\DB;
use Illuminate\Support\Facades\Schema;

/**
 * What a Server PC downloads (api/pos-sync/v1 bootstrap / changes / ids), each entity limited to the
 * hub's company and, where the table has a branch, to the hub's branches.
 *
 * Sync rules:
 * - bootstrap: full snapshot, paged by id.
 * - changes: keyset cursor "updated_at|id"; the cursor never moves past now − 2 minutes, so rows
 *   committed late (older updated_at) are still picked up on the next poll. The hub upserts by id.
 * - ids: every live id, so the hub can soft-delete rows that were hard-deleted here.
 * - Soft-deleted products are sent with deleted_at set (a tombstone).
 */
class PosSyncEntities
{
    public const LAG_SECONDS = 120;

    public const MAX_PAGE = 500;

    /** Settings the cashier app may see: receipts, currency, company header, POS options. */
    private const SETTING_PREFIXES = ['pos_', 'company_', 'site_currency', 'currency_', 'decimal_', 'float_number', 'footer_', 'registration_number', 'site_date_format', 'site_time_format', 'vat_', 'tax_number', 'stock_deduction_timing'];

    private const SETTING_FORBIDDEN = ['key', 'secret', 'password', 'token', 'webhook', 'smtp', 'mail_'];

    /** @return string[] */
    public static function names(): array
    {
        return array_keys(self::definitions());
    }

    public static function exists(string $entity): bool
    {
        return array_key_exists($entity, self::definitions());
    }

    /**
     * table, columns, branch column (null = company-wide), soft-delete column, has updated_at.
     *
     * @return array<string, array{table: string, columns: string[], branch?: ?string, softDelete?: ?string, company?: string}>
     */
    private static function definitions(): array
    {
        return [
            'branches' => ['table' => 'branches', 'columns' => ['id', 'name', 'address', 'timezone', 'is_active', 'pos_type', 'pos_mode', 'default_warehouse_id'], 'branch' => 'id'],
            'warehouses' => ['table' => 'warehouses', 'columns' => ['id', 'branch_id', 'name', 'address', 'city'], 'branch' => 'branch_id'],
            'users' => ['table' => 'users', 'columns' => ['id', 'name', 'email', 'type', 'lang', 'is_active', 'is_enable_login', 'delete_status', 'pos_branch_id', 'warehouse_id', 'password', 'pos_pin_hash']],
            'roles' => ['table' => 'roles', 'columns' => ['id', 'name', 'guard_name']],
            'categories' => ['table' => 'product_service_categories', 'columns' => ['id', 'name', 'type', 'parent_id', 'print_zone', 'color', 'show_on_pos']],
            'units' => ['table' => 'product_service_units', 'columns' => ['id', 'name']],
            'taxes' => ['table' => 'taxes', 'columns' => ['id', 'name', 'rate']],
            'price_levels' => ['table' => 'price_levels', 'columns' => ['id', 'name', 'type', 'value']],
            'products' => ['table' => 'product_services', 'softDelete' => 'deleted_at', 'columns' => [
                'id', 'name', 'sku', 'sale_price', 'sale_price_type', 'purchase_price', 'type', 'category_id', 'unit_id', 'tax_id', 'price_level_id',
                'affect_stock', 'allow_negative_stock', 'show_on_pos', 'print_zone', 'pos_printer_id', 'preparation_time', 'variants_enabled',
                'options_enabled', 'variant_size_label', 'variant_color_label', 'identifier_tracking', 'identifier_type', 'batch_tracking',
                'low_stock_threshold', 'description', 'pro_image', 'deleted_at',
            ]],
            'product_variants' => ['table' => 'product_variants', 'columns' => ['id', 'product_service_id', 'size', 'color', 'sku', 'sale_price', 'purchase_price', 'sort_order']],
            'product_option_items' => ['table' => 'product_option_items', 'columns' => ['id', 'parent_product_id', 'option_product_id', 'sort_order', 'option_group', 'is_required', 'quantity', 'unit']],
            'product_kit_items' => ['table' => 'product_kit_items', 'columns' => ['id', 'kit_product_id', 'component_product_id', 'quantity']],
            'product_recipes' => ['table' => 'product_recipes', 'columns' => ['id', 'product_id', 'kitchen_recipe_id', 'version', 'ingredient_product_id', 'quantity', 'loss_percent', 'unit', 'unit_id']],
            'customers' => ['table' => 'customers', 'columns' => [
                'id', 'customer_id', 'name', 'email', 'contact', 'tax_number', 'is_active', 'is_walk_in', 'billing_address', 'billing_phone',
                'balance', 'credit_balance', 'payment_type', 'credit_terms', 'credit_limit', 'price_level_id',
            ]],
            'bank_accounts' => ['table' => 'bank_accounts', 'columns' => ['id', 'holder_name', 'bank_name', 'account_number', 'chart_account_id']],
            'pos_areas' => ['table' => 'pos_areas', 'columns' => ['id', 'branch_id', 'name', 'sort_order', 'layout'], 'branch' => 'branch_id'],
            'pos_tables' => ['table' => 'pos_tables', 'columns' => ['id', 'area_id', 'branch_id', 'name', 'capacity', 'status'], 'branch' => 'branch_id'],
            'pos_printers' => ['table' => 'pos_printers', 'columns' => ['id', 'branch_id', 'name', 'type', 'connection', 'sort_order'], 'branch' => 'branch_id'],
            'pos_branch_print_configs' => ['table' => 'pos_branch_print_configs', 'columns' => ['id', 'branch_id', 'kitchen_printer_id', 'bar_printer_id', 'default_printer_id', 'use_print_agent_for_invoice'], 'branch' => 'branch_id'],
            'daily_specials' => ['table' => 'kitchen_daily_specials', 'columns' => ['id', 'special_date', 'product_id', 'source_product_id', 'quantity_planned', 'selling_price', 'status', 'is_on_the_spot', 'notes']],
            'day_closed' => ['table' => 'pos_day_closed', 'columns' => ['id', 'closed_date', 'closed_by', 'closed_at']],
            'settings' => ['table' => 'settings', 'columns' => ['id', 'name', 'value']],
        ];
    }

    public static function query(string $entity, PosHub $hub): ?Builder
    {
        $def = self::definitions()[$entity] ?? null;
        if ($def === null || ! Schema::hasTable($def['table'])) {
            return null;
        }

        $table = $def['table'];
        $companyId = (int) $hub->created_by;
        $existing = array_flip(Schema::getColumnListing($table));
        $columns = array_values(array_filter($def['columns'], fn ($c) => isset($existing[$c])));
        foreach (['updated_at', 'created_at'] as $stamp) {
            if (isset($existing[$stamp])) {
                $columns[] = $stamp;
            }
        }

        $q = DB::table($table)->select(array_map(fn ($c) => $table.'.'.$c, $columns));

        if ($entity === 'users') {
            // The company owner and its users.
            $q->where(fn ($w) => $w->where('users.created_by', $companyId)->orWhere('users.id', $companyId));
        } else {
            $q->where($table.'.created_by', $companyId);
        }

        if (! empty($def['branch']) && isset($existing[$def['branch']])) {
            $q->whereIn($table.'.'.$def['branch'], $hub->branchIds() ?: [0]);
        }

        if ($entity === 'settings') {
            $q->where(function ($w) {
                foreach (self::SETTING_PREFIXES as $prefix) {
                    $w->orWhere('settings.name', 'like', $prefix.'%');
                }
            });
            foreach (self::SETTING_FORBIDDEN as $word) {
                $q->where('settings.name', 'not like', '%'.$word.'%');
            }
        }

        return $q;
    }

    public static function hasTimestamps(string $entity): bool
    {
        $def = self::definitions()[$entity] ?? null;

        return $def !== null && Schema::hasTable($def['table']) && Schema::hasColumn($def['table'], 'updated_at');
    }

    public static function table(string $entity): string
    {
        return self::definitions()[$entity]['table'];
    }

    public static function softDeleteColumn(string $entity): ?string
    {
        return self::definitions()[$entity]['softDelete'] ?? null;
    }

    /**
     * Adds what a row needs beyond its own columns (users: roles and effective permissions; roles: permissions).
     */
    public static function enrich(string $entity, Collection $rows): Collection
    {
        if ($rows->isEmpty()) {
            return $rows;
        }

        if ($entity === 'users' && Schema::hasTable('model_has_roles')) {
            $ids = $rows->pluck('id')->all();
            $roles = DB::table('model_has_roles')->join('roles', 'roles.id', '=', 'model_has_roles.role_id')
                ->where('model_has_roles.model_type', \App\Models\User::class)->whereIn('model_has_roles.model_id', $ids)
                ->get(['model_has_roles.model_id', 'roles.id', 'roles.name']);
            $rolePerms = Schema::hasTable('role_has_permissions')
                ? DB::table('role_has_permissions')->join('permissions', 'permissions.id', '=', 'role_has_permissions.permission_id')
                    ->whereIn('role_has_permissions.role_id', $roles->pluck('id')->unique()->all())
                    ->get(['role_has_permissions.role_id', 'permissions.name'])->groupBy('role_id')
                : collect();
            $direct = Schema::hasTable('model_has_permissions')
                ? DB::table('model_has_permissions')->join('permissions', 'permissions.id', '=', 'model_has_permissions.permission_id')
                    ->where('model_has_permissions.model_type', \App\Models\User::class)->whereIn('model_has_permissions.model_id', $ids)
                    ->get(['model_has_permissions.model_id', 'permissions.name'])->groupBy('model_id')
                : collect();
            $byUser = $roles->groupBy('model_id');

            return $rows->map(function ($row) use ($byUser, $rolePerms, $direct) {
                $userRoles = $byUser->get($row->id, collect());
                $perms = $userRoles->flatMap(fn ($r) => $rolePerms->get($r->id, collect())->pluck('name'))
                    ->merge($direct->get($row->id, collect())->pluck('name'))->unique()->values();
                $row->roles = $userRoles->pluck('name')->values()->all();
                $row->role_ids = $userRoles->pluck('id')->values()->all();
                $row->permissions = $perms->all();

                return $row;
            });
        }

        if ($entity === 'roles' && Schema::hasTable('role_has_permissions')) {
            $perms = DB::table('role_has_permissions')->join('permissions', 'permissions.id', '=', 'role_has_permissions.permission_id')
                ->whereIn('role_has_permissions.role_id', $rows->pluck('id')->all())
                ->get(['role_has_permissions.role_id', 'permissions.name'])->groupBy('role_id');

            return $rows->map(function ($row) use ($perms) {
                $row->permissions = $perms->get($row->id, collect())->pluck('name')->values()->all();

                return $row;
            });
        }

        return $rows;
    }
}
