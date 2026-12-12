<?php

namespace Tests\Feature;

use App\Models\User;
use App\Services\LoginActivityRecorder;
use Illuminate\Database\Schema\Blueprint;
use Illuminate\Http\Request;
use Illuminate\Support\Facades\DB;
use Illuminate\Support\Facades\Schema;
use Tests\TestCase;

/**
 * Recent Login Activities (2026-12-12): POS logins and PIN switches
 * are recorded like the email login. Before, only the email login
 * wrote a login_details row, so cashiers working on the POS (Sónia
 * and the colleague taking over) never showed up.
 */
class LoginActivityRecorderTest extends TestCase
{
    protected function setUp(): void
    {
        parent::setUp();

        Schema::dropIfExists('login_details');
        Schema::create('login_details', function (Blueprint $table) {
            $table->id();
            $table->integer('user_id');
            $table->string('ip')->nullable();
            $table->string('date')->nullable();
            $table->text('Details')->nullable();
            $table->integer('created_by')->default(0);
            $table->timestamps();
        });
        if (! Schema::hasTable('users')) {
            Schema::create('users', function (Blueprint $table) {
                $table->increments('id');
                $table->string('name')->nullable();
                $table->string('email')->nullable();
                $table->string('type')->nullable();
                $table->integer('created_by')->default(0);
                $table->timestamps();
            });
        }
        if (! Schema::hasTable('settings')) {
            Schema::create('settings', function (Blueprint $table) {
                $table->increments('id');
                $table->string('name')->nullable();
                $table->text('value')->nullable();
                $table->integer('created_by')->nullable();
                $table->timestamps();
            });
        }
    }

    protected function tearDown(): void
    {
        foreach (['login_details', 'users', 'settings'] as $table) {
            Schema::dropIfExists($table);
        }
        parent::tearDown();
    }

    private function request(): Request
    {
        return Request::create('/login/pos', 'POST', [], [], [], [
            'REMOTE_ADDR' => '41.220.201.190',
            'HTTP_USER_AGENT' => 'Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 Chrome/120 Safari/537.36',
        ]);
    }

    public function test_pos_login_of_employee_is_recorded(): void
    {
        $cashier = new User();
        $cashier->forceFill(['id' => 154, 'name' => 'Cashier', 'type' => 'Cashier', 'created_by' => 79]);

        LoginActivityRecorder::record($cashier, $this->request(), 'pos');

        $row = DB::table('login_details')->first();
        $this->assertNotNull($row);
        $this->assertSame(154, (int) $row->user_id);
        $this->assertSame(79, (int) $row->created_by);
        $this->assertSame('41.220.201.190', $row->ip);
        $this->assertSame('pos', json_decode($row->Details, true)['login_via']);
    }

    public function test_company_owner_is_not_recorded(): void
    {
        $owner = new User();
        $owner->forceFill(['id' => 79, 'name' => 'Company', 'type' => 'company', 'created_by' => 1]);

        LoginActivityRecorder::record($owner, $this->request(), 'web');

        $this->assertSame(0, DB::table('login_details')->count());
    }

    public function test_every_login_path_records_activity(): void
    {
        $session = file_get_contents(app_path('Http/Controllers/Auth/AuthenticatedSessionController.php'));
        $this->assertStringContainsString("LoginActivityRecorder::record(\$user, \$request, 'web')", $session);
        $this->assertStringContainsString("LoginActivityRecorder::record(\$user, \$request, 'pos')", $session);

        $pos = file_get_contents(app_path('Http/Controllers/PosController.php'));
        $this->assertStringContainsString("LoginActivityRecorder::record(\$user, \$request, 'pos_pin')", $pos);
    }
}
