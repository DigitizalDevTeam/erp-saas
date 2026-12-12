<?php

namespace Tests\Feature;

use Illuminate\Support\Facades\Route;
use Tests\TestCase;

/**
 * With debug off, the friendly maintenance page replaces real
 * server errors only (2026-12-12). A logged-out visit to a
 * protected page must still redirect to login, a missing page must
 * stay 404 and a validation error must go back with errors; before,
 * all of them showed the maintenance page (500), e.g. /pos-shift
 * and /pos-restaurant after a logout.
 */
class MaintenancePageOnlyForServerErrorsTest extends TestCase
{
    protected function setUp(): void
    {
        parent::setUp();

        config(['app.debug' => false]);

        Route::middleware('web')->group(function () {
            Route::get('/_test/needs-login', fn () => 'ok')->middleware('auth');
            Route::get('/_test/server-error', fn () => throw new \RuntimeException('boom'));
            Route::post('/_test/validate', function (\Illuminate\Http\Request $request) {
                $request->validate(['pin' => 'required']);

                return 'ok';
            });
            Route::get('/_test/forbidden', fn () => abort(403));
        });
    }

    public function test_logged_out_visit_redirects_to_login(): void
    {
        $this->get('/_test/needs-login')->assertRedirect();
    }

    public function test_missing_page_is_404_not_maintenance(): void
    {
        $response = $this->get('/_test/no-such-page-'.uniqid());
        $this->assertSame(404, $response->getStatusCode());
    }

    public function test_forbidden_stays_403(): void
    {
        $this->get('/_test/forbidden')->assertStatus(403);
    }

    public function test_validation_error_goes_back_with_errors(): void
    {
        $this->withoutMiddleware(\Illuminate\Foundation\Http\Middleware\VerifyCsrfToken::class);

        $this->from('/somewhere')->post('/_test/validate', [])
            ->assertRedirect('/somewhere')
            ->assertSessionHasErrors('pin');
    }

    public function test_real_server_error_shows_maintenance_page(): void
    {
        $response = $this->get('/_test/server-error');
        $response->assertStatus(500);
        $response->assertViewIs('errors.maintenance');
    }
}
