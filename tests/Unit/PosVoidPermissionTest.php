<?php

namespace Tests\Unit;

use App\Models\User;
use App\Services\PosAuditLogService;
use Illuminate\Http\Request;
use Illuminate\Support\Facades\Hash;
use Illuminate\Support\Facades\Schema;
use Spatie\Permission\Models\Permission;
use Spatie\Permission\Models\Role;
use Spatie\Permission\PermissionRegistrar;
use Tests\TestCase;

/**
 * Client request (Hoya Hoya, 2026-12-13): only admins and managers may void
 * POS items. A cashier needs the PIN of someone allowed to void, and that
 * person is recorded. "manage pos" alone (Employee, Stock Control roles)
 * no longer allows voiding; one manager can be blocked on their user.
 */
class PosVoidPermissionTest extends TestCase
{
    private User $company;

    private User $manager;

    private User $cashier;

    private User $employee;

    protected function setUp(): void
    {
        parent::setUp();

        Schema::create('users', function ($table) {
            $table->increments('id');
            $table->string('name')->nullable();
            $table->string('email')->nullable();
            $table->string('password')->nullable();
            $table->string('pos_pin')->nullable();
            $table->string('type')->nullable();
            $table->integer('created_by')->nullable();
            $table->integer('is_active')->default(1);
            $table->integer('delete_status')->nullable();
            $table->boolean('pos_void_blocked')->default(false);
            $table->integer('default_company_id')->nullable();
            $table->timestamps();
        });
        Schema::create('permissions', function ($table) {
            $table->increments('id');
            $table->string('name');
            $table->string('guard_name');
            $table->timestamps();
        });
        Schema::create('roles', function ($table) {
            $table->increments('id');
            $table->string('name');
            $table->string('guard_name');
            $table->integer('created_by')->default(0);
            $table->timestamps();
        });
        Schema::create('role_has_permissions', function ($table) {
            $table->unsignedInteger('permission_id');
            $table->unsignedInteger('role_id');
            $table->primary(['permission_id', 'role_id']);
        });
        Schema::create('model_has_roles', function ($table) {
            $table->unsignedInteger('role_id');
            $table->string('model_type');
            $table->unsignedInteger('model_id');
            $table->primary(['role_id', 'model_id', 'model_type']);
        });
        Schema::create('model_has_permissions', function ($table) {
            $table->unsignedInteger('permission_id');
            $table->string('model_type');
            $table->unsignedInteger('model_id');
            $table->primary(['permission_id', 'model_id', 'model_type']);
        });

        app(PermissionRegistrar::class)->forgetCachedPermissions();
        foreach (['manage pos', 'pos restaurant full', 'pos restaurant manager', 'pos void items'] as $name) {
            Permission::create(['name' => $name, 'guard_name' => 'web']);
        }

        $managerRole = Role::create(['name' => 'Manager', 'guard_name' => 'web', 'created_by' => 1]);
        $managerRole->givePermissionTo(['pos restaurant manager', 'pos void items']);
        $cashierRole = Role::create(['name' => 'Cashier', 'guard_name' => 'web', 'created_by' => 1]);
        $cashierRole->givePermissionTo(['pos restaurant full']);
        $employeeRole = Role::create(['name' => 'Employee', 'guard_name' => 'web', 'created_by' => 1]);
        $employeeRole->givePermissionTo(['manage pos']);

        $this->company = User::create(['name' => 'Company', 'type' => 'company', 'created_by' => 0, 'password' => Hash::make('company-pass')]);
        $this->manager = User::create(['name' => 'Marcos', 'type' => 'Manager', 'created_by' => 1, 'pos_pin' => '4821', 'password' => Hash::make('manager-pass')]);
        $this->cashier = User::create(['name' => 'Sonia', 'type' => 'Cashier', 'created_by' => 1, 'pos_pin' => '7310']);
        $this->employee = User::create(['name' => 'Francisco', 'type' => 'employee', 'created_by' => 1, 'pos_pin' => '5566']);

        $this->manager->assignRole($managerRole);
        $this->cashier->assignRole($cashierRole);
        $this->employee->assignRole($employeeRole);
    }

    protected function tearDown(): void
    {
        foreach (['model_has_permissions', 'model_has_roles', 'role_has_permissions', 'roles', 'permissions', 'users'] as $table) {
            Schema::dropIfExists($table);
        }

        parent::tearDown();
    }

    private function request(?string $password): Request
    {
        return Request::create('/pos/void', 'POST', $password === null ? [] : ['manager_password' => $password]);
    }

    public function test_manager_and_company_void_alone_cashier_and_employee_cannot(): void
    {
        $this->assertTrue(PosAuditLogService::canVoidPosItems($this->manager));
        $this->assertTrue(PosAuditLogService::canVoidPosItems($this->company));
        $this->assertFalse(PosAuditLogService::canVoidPosItems($this->cashier));
        // "manage pos" alone no longer allows voiding.
        $this->assertFalse(PosAuditLogService::canVoidPosItems($this->employee));

        $approver = PosAuditLogService::voidApprover($this->request(null), $this->manager);
        $this->assertSame($this->manager->id, $approver?->id);
    }

    public function test_cashier_void_needs_a_manager_pin_and_records_who(): void
    {
        $this->assertNull(PosAuditLogService::voidApprover($this->request(null), $this->cashier));
        $this->assertNull(PosAuditLogService::voidApprover($this->request('7310'), $this->cashier), 'own PIN');

        $approver = PosAuditLogService::voidApprover($this->request('4821'), $this->cashier);
        $this->assertSame($this->manager->id, $approver?->id);

        $approver = PosAuditLogService::voidApprover($this->request('manager-pass'), $this->cashier);
        $this->assertSame($this->manager->id, $approver?->id);
    }

    public function test_employee_pin_no_longer_approves_a_void(): void
    {
        $this->assertNull(PosAuditLogService::voidApprover($this->request('5566'), $this->cashier));
    }

    /**
     * Hoya Hoya, 2026-12-20: "anyone can delete". Deleting a SENT item
     * needed only "manage pos" (cashiers, waiters, Stock Control). It now
     * follows the void rule: only managers / company login.
     */
    public function test_delete_sent_items_only_for_who_may_void(): void
    {
        $this->assertTrue(PosAuditLogService::canDeleteSentRestaurantLines($this->manager));
        $this->assertTrue(PosAuditLogService::canDeleteSentRestaurantLines($this->company));
        $this->assertFalse(PosAuditLogService::canDeleteSentRestaurantLines($this->cashier));
        $this->assertFalse(PosAuditLogService::canDeleteSentRestaurantLines($this->employee), '"manage pos" alone');

        $this->manager->forceFill(['pos_void_blocked' => true])->save();
        $this->assertFalse(PosAuditLogService::canDeleteSentRestaurantLines($this->manager->fresh()), 'blocked manager');
    }

    public function test_blocked_manager_cannot_void_or_approve(): void
    {
        $this->manager->forceFill(['pos_void_blocked' => true])->save();
        $manager = $this->manager->fresh();

        $this->assertFalse(PosAuditLogService::canVoidPosItems($manager));
        $this->assertNull(PosAuditLogService::voidApprover($this->request('4821'), $this->cashier));
        $this->assertNull(PosAuditLogService::voidApprover($this->request(null), $manager));
    }
}
