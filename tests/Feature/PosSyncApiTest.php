<?php

namespace Tests\Feature;

use App\Models\PosHub;
use App\Models\PosHubDevice;
use App\Models\PosHubPairingCode;
use App\Models\User;
use Illuminate\Support\Carbon;
use Illuminate\Support\Facades\DB;
use Illuminate\Support\Facades\Hash;
use Illuminate\Support\Facades\Schema;
use Tests\TestCase;

/**
 * api/pos-sync/v1 — ERP SAAS CASHIER APP Server PC: pairing, company / branch scoping,
 * bootstrap paging, the changes cursor (with its 2-minute lag), tombstones, ids, stock,
 * device heartbeat + revocation, and the PIN hash.
 */
class PosSyncApiTest extends TestCase
{
    private const COMPANY = 1;

    private const OTHER_COMPANY = 2;

    protected function setUp(): void
    {
        parent::setUp();
        config(['app.url' => 'http://localhost']);
        $this->withoutMiddleware(\Illuminate\Routing\Middleware\ThrottleRequests::class);
        \Illuminate\Support\Facades\URL::forceRootUrl('http://localhost');

        Schema::create('users', function ($t) {
            $t->increments('id');
            $t->string('name')->nullable();
            $t->string('email')->unique();
            $t->string('password')->nullable();
            $t->string('type', 100)->nullable();
            $t->string('lang')->default('en');
            $t->integer('created_by')->default(0);
            $t->integer('is_enable_login')->default(1);
            $t->integer('is_active')->default(1);
            $t->integer('delete_status')->default(1);
            $t->integer('pos_branch_id')->nullable();
            $t->integer('warehouse_id')->nullable();
            $t->string('pos_pin')->nullable();
            $t->timestamps();
        });
        Schema::create('branches', function ($t) {
            $t->bigIncrements('id');
            $t->string('name')->nullable();
            $t->string('address')->nullable();
            $t->string('timezone')->nullable();
            $t->integer('is_active')->default(1);
            $t->string('pos_type')->nullable();
            $t->integer('default_warehouse_id')->nullable();
            $t->integer('created_by')->nullable();
            $t->timestamps();
        });
        Schema::create('warehouses', function ($t) {
            $t->bigIncrements('id');
            $t->integer('branch_id')->nullable();
            $t->string('name');
            $t->integer('created_by');
            $t->timestamps();
        });
        Schema::create('product_services', function ($t) {
            $t->bigIncrements('id');
            $t->string('name');
            $t->decimal('sale_price', 15, 2)->default(0);
            $t->integer('show_on_pos')->default(1);
            $t->integer('created_by');
            $t->timestamps();
            $t->softDeletes();
        });
        Schema::create('warehouse_products', function ($t) {
            $t->bigIncrements('id');
            $t->integer('warehouse_id');
            $t->integer('product_id');
            $t->integer('product_variant_id')->nullable();
            $t->decimal('quantity', 15, 3)->default(0);
            $t->integer('created_by');
            $t->timestamps();
        });
        Schema::create('settings', function ($t) {
            $t->increments('id');
            $t->string('name');
            $t->text('value')->nullable();
            $t->integer('created_by');
            $t->timestamps();
        });
        Schema::create('personal_access_tokens', function ($t) {
            $t->id();
            $t->morphs('tokenable');
            $t->string('name');
            $t->string('token', 64)->unique();
            $t->text('abilities')->nullable();
            $t->timestamp('last_used_at')->nullable();
            $t->timestamp('expires_at')->nullable();
            $t->timestamps();
        });

        (require base_path('database/migrations/2026_12_08_200000_create_pos_sync_tables.php'))->up();
        Schema::create('pos', function ($t) {
            $t->id();
            $t->string('client_order_id')->nullable();
            $t->integer('created_by')->default(0);
            $t->timestamps();
        });
        (require base_path('database/migrations/2026_12_09_100000_create_pos_sync_inbox.php'))->up();

        DB::table('users')->insert([
            ['id' => self::COMPANY, 'name' => 'Sol Lda', 'email' => 'owner@sol.test', 'password' => Hash::make('secret'), 'type' => 'company', 'created_by' => 0],
            ['id' => self::OTHER_COMPANY, 'name' => 'Other', 'email' => 'owner@other.test', 'password' => Hash::make('x'), 'type' => 'company', 'created_by' => 0],
        ]);
        DB::table('branches')->insert([
            ['id' => 10, 'name' => 'Baixa', 'pos_type' => 'restaurant', 'created_by' => self::COMPANY, 'updated_at' => now()],
            ['id' => 11, 'name' => 'Matola', 'pos_type' => 'retail', 'created_by' => self::COMPANY, 'updated_at' => now()],
            ['id' => 20, 'name' => 'Other branch', 'pos_type' => 'retail', 'created_by' => self::OTHER_COMPANY, 'updated_at' => now()],
        ]);
        DB::table('settings')->insert([
            ['name' => 'company_name', 'value' => 'Sol Restaurantes', 'created_by' => self::COMPANY],
            ['name' => 'pos_prefix', 'value' => '#POS', 'created_by' => self::COMPANY],
            ['name' => 'mail_password', 'value' => 'do-not-send', 'created_by' => self::COMPANY],
            ['name' => 'chat_gpt_key', 'value' => 'do-not-send', 'created_by' => self::COMPANY],
        ]);
    }

    /** @return array{0: string, 1: PosHub} */
    private function pairHub(array $branches = [10]): array
    {
        [, $code] = PosHubPairingCode::issue(self::COMPANY, 'Main server', $branches, self::COMPANY);
        $r = $this->postJson("/api/pos-sync/v1/hubs/pair", ["code" => PosHubPairingCode::display($code), "machine_name" => "SERVER-PC", "app_version" => "1.0.0"])
            ->assertOk();

        return [$r->json('token'), PosHub::findOrFail($r->json('hub_id'))];
    }

    private function api(string $token): self
    {
        return $this->withHeader('Authorization', 'Bearer '.$token);
    }

    public function test_pairing_code_is_single_use_and_expires(): void
    {
        [, $code] = PosHubPairingCode::issue(self::COMPANY, 'Main server', [10], self::COMPANY);

        $r = $this->postJson('/api/pos-sync/v1/hubs/pair', ['code' => strtolower($code)])->assertOk();
        $this->assertSame('Sol Restaurantes', $r->json('company.name'));
        $this->assertSame([10], collect($r->json('branches'))->pluck('id')->all());
        $this->assertNotEmpty($r->json('token'));

        $this->postJson('/api/pos-sync/v1/hubs/pair', ['code' => $code])->assertStatus(422)->assertJson(['error' => 'pair.invalid_code']);

        [, $old] = PosHubPairingCode::issue(self::COMPANY, 'Late', [10], self::COMPANY);
        Carbon::setTestNow(now()->addMinutes(PosHubPairingCode::VALID_MINUTES + 1));
        $this->postJson('/api/pos-sync/v1/hubs/pair', ['code' => $old])->assertStatus(422);
        Carbon::setTestNow();
    }

    public function test_api_needs_a_hub_token(): void
    {
        $this->getJson('/api/pos-sync/v1/bootstrap?entity=branches')->assertStatus(401);
        $this->withHeader('Authorization', 'Bearer nonsense')->getJson('/api/pos-sync/v1/bootstrap?entity=branches')->assertStatus(401);

        // A normal user token (no pos-hub ability, not a hub) is refused.
        $user = User::find(self::COMPANY);
        $userToken = $user->createToken('web')->plainTextToken;
        $this->api($userToken)->getJson('/api/pos-sync/v1/bootstrap?entity=branches')->assertStatus(401);
    }

    public function test_data_is_limited_to_the_company_and_the_hub_branches(): void
    {
        [$token] = $this->pairHub([10]);

        $branches = $this->api($token)->getJson('/api/pos-sync/v1/bootstrap?entity=branches')->assertOk()->json('rows');
        $this->assertSame([10], collect($branches)->pluck('id')->all());
        $this->assertSame('restaurant', $branches[0]['pos_type']);
        $this->assertSame('web', $branches[0]['pos_mode']);

        $users = collect($this->api($token)->getJson('/api/pos-sync/v1/bootstrap?entity=users')->json('rows'));
        $this->assertSame([self::COMPANY], $users->pluck('id')->all());

        $settings = collect($this->api($token)->getJson('/api/pos-sync/v1/bootstrap?entity=settings')->json('rows'))->pluck('name');
        $this->assertTrue($settings->contains('company_name'));
        $this->assertTrue($settings->contains('pos_prefix'));
        $this->assertFalse($settings->contains('mail_password'));
        $this->assertFalse($settings->contains('chat_gpt_key'));

        $this->api($token)->getJson('/api/pos-sync/v1/bootstrap?entity=nope')->assertStatus(422);
    }

    public function test_bootstrap_pages_by_id(): void
    {
        [$token] = $this->pairHub();
        foreach (range(1, 5) as $i) {
            DB::table('product_services')->insert(['name' => "P$i", 'created_by' => self::COMPANY, 'updated_at' => now()]);
        }
        DB::table('product_services')->insert(['name' => 'Foreign', 'created_by' => self::OTHER_COMPANY, 'updated_at' => now()]);

        $first = $this->api($token)->getJson('/api/pos-sync/v1/bootstrap?entity=products&per_page=3')->assertOk();
        $this->assertTrue($first->json('has_more'));
        $second = $this->api($token)->getJson('/api/pos-sync/v1/bootstrap?entity=products&per_page=3&after_id='.$first->json('next_after_id'))->assertOk();
        $this->assertFalse($second->json('has_more'));
        $names = collect($first->json('rows'))->merge($second->json('rows'))->pluck('name')->all();
        $this->assertSame(['P1', 'P2', 'P3', 'P4', 'P5'], $names);
    }

    public function test_changes_cursor_sends_updates_and_tombstones_and_keeps_a_lag(): void
    {
        [$token] = $this->pairHub();
        $t0 = now()->subMinutes(10);
        $old = DB::table('product_services')->insertGetId(['name' => 'Old', 'created_by' => self::COMPANY, 'updated_at' => $t0]);

        $all = $this->api($token)->getJson('/api/pos-sync/v1/changes?entity=products')->assertOk();
        $this->assertSame(['Old'], collect($all->json('rows'))->pluck('name')->all());
        $cursor = $all->json('cursor');

        // Nothing new: nothing sent.
        $this->assertSame([], $this->api($token)->getJson('/api/pos-sync/v1/changes?entity=products&cursor='.urlencode($cursor))->json('rows'));

        // A price change and a delete (soft) after the cursor both arrive; the delete as a tombstone.
        DB::table('product_services')->where('id', $old)->update(['sale_price' => 99, 'deleted_at' => now(), 'updated_at' => now()]);
        $next = $this->api($token)->getJson('/api/pos-sync/v1/changes?entity=products&cursor='.urlencode($cursor))->assertOk();
        $row = collect($next->json('rows'))->firstWhere('id', $old);
        $this->assertNotNull($row['deleted_at']);
        $this->assertEquals(99, $row['sale_price']);

        // The cursor never passes now − 2 min: a row committed late with a recent updated_at is sent again.
        [$at] = explode('|', $next->json('cursor'));
        $this->assertTrue(Carbon::parse($at)->lte(now()->subSeconds(119)));

        // ids: the deleted product is gone, so the hub soft-deletes it.
        $this->assertSame([], $this->api($token)->getJson('/api/pos-sync/v1/ids?entity=products')->json('ids'));
    }

    public function test_changes_pages_through_rows_with_the_same_timestamp(): void
    {
        [$token] = $this->pairHub();
        $at = now()->subMinutes(30);
        foreach (range(1, 5) as $i) {
            DB::table('product_services')->insert(['name' => "S$i", 'created_by' => self::COMPANY, 'updated_at' => $at]);
        }

        $seen = [];
        $cursor = '';
        for ($i = 0; $i < 5; $i++) {
            $r = $this->api($token)->getJson('/api/pos-sync/v1/changes?entity=products&per_page=2&cursor='.urlencode($cursor))->assertOk();
            $seen = array_merge($seen, collect($r->json('rows'))->pluck('name')->all());
            $cursor = $r->json('cursor');
            if (! $r->json('has_more')) {
                break;
            }
        }
        $this->assertSame(['S1', 'S2', 'S3', 'S4', 'S5'], $seen);
    }

    public function test_stock_is_for_the_hub_branch_warehouses(): void
    {
        [$token] = $this->pairHub([10]);
        $mine = DB::table('warehouses')->insertGetId(['branch_id' => 10, 'name' => 'Store Baixa', 'created_by' => self::COMPANY]);
        $notMine = DB::table('warehouses')->insertGetId(['branch_id' => 11, 'name' => 'Store Matola', 'created_by' => self::COMPANY]);
        DB::table('warehouse_products')->insert([
            ['warehouse_id' => $mine, 'product_id' => 1, 'quantity' => 7, 'created_by' => self::COMPANY],
            ['warehouse_id' => $notMine, 'product_id' => 1, 'quantity' => 3, 'created_by' => self::COMPANY],
        ]);

        $rows = $this->api($token)->getJson('/api/pos-sync/v1/stock')->assertOk()->json('rows');
        $this->assertCount(1, $rows);
        $this->assertEquals(7, $rows[0]['quantity']);
        $this->assertSame([], $this->api($token)->getJson('/api/pos-sync/v1/stock?branch_id=11')->json('rows'));
    }

    public function test_heartbeat_records_pcs_and_returns_revocations(): void
    {
        [$token, $hub] = $this->pairHub([10]);
        $devices = [
            ['device_uid' => 'aaa', 'app_id' => 'T01', 'name' => 'Bar till', 'type' => 'restaurant', 'branch_id' => 10, 'status' => 'online'],
            ['device_uid' => 'bbb', 'app_id' => 'K01', 'name' => 'Kitchen', 'type' => 'production', 'branch_id' => 11, 'zones' => ['kitchen']],
        ];
        $this->api($token)->postJson('/api/pos-sync/v1/hubs/heartbeat', ['app_version' => '1.0.1', 'queue_size' => 4, 'devices' => $devices])
            ->assertOk()->assertJson(['revoked_devices' => []]);

        $hub->refresh();
        $this->assertSame(4, $hub->queue_size);
        $this->assertTrue($hub->isOnline());
        $this->assertSame(2, PosHubDevice::where('pos_hub_id', $hub->id)->count());
        $this->assertNull(PosHubDevice::where('device_uid', 'bbb')->value('branch_id')); // branch 11 is not this hub's

        PosHubDevice::where('device_uid', 'aaa')->update(['revoked_at' => now()]);
        $r = $this->api($token)->postJson('/api/pos-sync/v1/hubs/heartbeat', ['devices' => $devices])->assertOk();
        $this->assertSame(['aaa'], $r->json('revoked_devices'));
        $this->assertNotNull(PosHubDevice::where('device_uid', 'aaa')->value('revoked_at')); // not un-revoked by the heartbeat
    }

    public function test_revoked_and_replaced_hubs_lose_access(): void
    {
        [$token, $hub] = $this->pairHub();

        // Replace server: the new PC gets the same hub; the old token stops working.
        [, $code] = PosHubPairingCode::issue(self::COMPANY, $hub->name, $hub->branchIds(), self::COMPANY, $hub->id);
        $new = $this->postJson('/api/pos-sync/v1/hubs/pair', ['code' => $code])->assertOk();
        $this->assertSame($hub->id, $new->json('hub_id'));
        $this->api($token)->getJson('/api/pos-sync/v1/bootstrap?entity=branches')->assertStatus(401);
        $newToken = $new->json('token');
        $this->api($newToken)->getJson('/api/pos-sync/v1/bootstrap?entity=branches')->assertOk();

        $hub->refresh()->revoke();
        $this->api($newToken)->getJson('/api/pos-sync/v1/bootstrap?entity=branches')->assertStatus(401);
    }

    public function test_pin_is_hashed_for_the_hub_and_password_can_be_verified(): void
    {
        $cashier = User::create(['name' => 'Ana', 'email' => 'ana@sol.test', 'password' => Hash::make('pw-ana'), 'type' => 'cashier', 'created_by' => self::COMPANY, 'pos_pin' => '4321']);
        $this->assertTrue(Hash::check('4321', $cashier->fresh()->pos_pin_hash));
        $this->assertArrayNotHasKey('pos_pin_hash', $cashier->fresh()->toArray());

        [$token] = $this->pairHub();
        $row = collect($this->api($token)->getJson('/api/pos-sync/v1/bootstrap?entity=users')->json('rows'))->firstWhere('id', $cashier->id);
        $this->assertArrayNotHasKey('pos_pin', $row);
        $this->assertTrue(Hash::check('4321', $row['pos_pin_hash']));

        $this->api($token)->postJson('/api/pos-sync/v1/auth/verify', ['email' => 'ana@sol.test', 'password' => 'pw-ana'])->assertOk()->assertJsonPath('user.id', $cashier->id);
        $this->api($token)->postJson('/api/pos-sync/v1/auth/verify', ['email' => 'ana@sol.test', 'password' => 'wrong'])->assertStatus(422);
        $this->api($token)->postJson('/api/pos-sync/v1/auth/verify', ['email' => 'owner@other.test', 'password' => 'x'])->assertStatus(422);
    }

    public function test_the_owner_connects_a_server_with_email_and_password_but_a_cashier_cannot(): void
    {
        // Spatie tables for $user->can() (the cashier case).
        \Illuminate\Support\Facades\Schema::create('permissions', fn ($t) => [$t->id(), $t->string('name'), $t->string('guard_name'), $t->timestamps()]);
        \Illuminate\Support\Facades\Schema::create('roles', fn ($t) => [$t->id(), $t->string('name'), $t->string('guard_name'), $t->integer('created_by')->default(0), $t->timestamps()]);
        \Illuminate\Support\Facades\Schema::create('model_has_permissions', fn ($t) => [$t->unsignedBigInteger('permission_id'), $t->string('model_type'), $t->unsignedBigInteger('model_id')]);
        \Illuminate\Support\Facades\Schema::create('model_has_roles', fn ($t) => [$t->unsignedBigInteger('role_id'), $t->string('model_type'), $t->unsignedBigInteger('model_id')]);
        \Illuminate\Support\Facades\Schema::create('role_has_permissions', fn ($t) => [$t->unsignedBigInteger('permission_id'), $t->unsignedBigInteger('role_id')]);

        $this->postJson('/api/pos-sync/v1/hubs/pair-login', ['email' => 'owner@sol.test', 'password' => 'wrong'])
            ->assertStatus(422)->assertJson(['error' => 'auth.failed']);

        User::create(['name' => 'Ana', 'email' => 'ana@sol.test', 'password' => Hash::make('pw-ana'), 'type' => 'cashier', 'created_by' => self::COMPANY]);
        $this->postJson('/api/pos-sync/v1/hubs/pair-login', ['email' => 'ana@sol.test', 'password' => 'pw-ana'])
            ->assertStatus(403)->assertJson(['error' => 'pair.forbidden']);

        $r = $this->postJson('/api/pos-sync/v1/hubs/pair-login', ['email' => 'owner@sol.test', 'password' => 'secret', 'machine_name' => 'Caixa PC'])
            ->assertOk()->assertJsonPath('company.id', self::COMPANY)->assertJsonPath('user.id', self::COMPANY);
        $this->assertEqualsCanonicalizing([10, 11], collect($r->json('branches'))->pluck('id')->all()); // all of its own branches only
        $this->api($r->json('token'))->getJson('/api/pos-sync/v1/bootstrap?entity=branches')->assertOk();
        $this->assertSame('Caixa PC', PosHub::first()->name);
    }

    public function test_pushed_events_are_stored_applied_once_and_refused_with_a_reason(): void
    {
        // The real sale path runs the web POS code (checked end to end); here: inbox, duplicates, refusals.
        $fake = new class extends \App\Services\PosSync\PosSyncSaleApplier {
            public int $calls = 0;

            public function apply(PosHub $hub, array $p): int
            {
                $this->calls++;
                if (($p['client_order_id'] ?? '') === 'bad') {
                    throw new \App\Services\PosSync\PosSyncRejected('A product of the sale is not in ERP SaaS (X).');
                }

                return 500 + $this->calls;
            }
        };
        $this->app->instance(\App\Services\PosSync\PosSyncSaleApplier::class, $fake);
        [$token, $hub] = $this->pairHub();
        $sale = ['event_id' => '11111111-1111-4111-8111-111111111111', 'seq' => 1, 'type' => 'sale.completed', 'payload' => ['client_order_id' => 'a']];
        $bad = ['event_id' => '22222222-2222-4222-8222-222222222222', 'seq' => 2, 'type' => 'sale.completed', 'payload' => ['client_order_id' => 'bad']];
        $unknown = ['event_id' => '33333333-3333-4333-8333-333333333333', 'seq' => 3, 'type' => 'shift.opened', 'payload' => ['x' => 1]];

        $r = $this->api($token)->postJson('/api/pos-sync/v1/push', ['events' => [$sale, $bad, $unknown]])->assertOk();
        $this->assertSame(['applied', 'rejected', 'rejected'], collect($r->json('results'))->pluck('status')->all());
        $this->assertSame(501, $r->json('results.0.cloud_ref'));
        $this->assertStringContainsString('not in ERP SaaS', $r->json('results.1.error'));
        $this->assertStringContainsString('not supported yet', $r->json('results.2.error'));

        // Sent again (lost answer, retry): answered "duplicate", never applied twice.
        $again = $this->api($token)->postJson('/api/pos-sync/v1/push', ['events' => [$sale]])->assertOk();
        $this->assertSame('duplicate', $again->json('results.0.status'));
        $this->assertSame(501, $again->json('results.0.cloud_ref'));
        $this->assertSame(2, $fake->calls); // the sale once + the refused one; not the duplicate
        $this->assertDatabaseHas('pos_sync_inbox', ['event_id' => $sale['event_id'], 'status' => 'applied', 'cloud_ref' => 501, 'pos_hub_id' => $hub->id]);
        $this->assertDatabaseHas('pos_sync_inbox', ['event_id' => $bad['event_id'], 'status' => 'rejected']);

        // Another server can't touch this server's events.
        [$otherToken] = $this->pairHub();
        $this->api($otherToken)->postJson('/api/pos-sync/v1/push', ['events' => [$sale]])->assertOk()->assertJsonPath('results.0.status', 'rejected');
    }
}
