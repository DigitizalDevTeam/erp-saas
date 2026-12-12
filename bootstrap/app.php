<?php

use Illuminate\Foundation\Application;
use Illuminate\Foundation\Configuration\Exceptions;
use Illuminate\Foundation\Configuration\Middleware;
use Illuminate\Session\TokenMismatchException; // Import this

// Keep .env values in this request only ($_SERVER / $_ENV), never in the shared process environment.
// With PHP as a thread-safe Apache module (Laragon on Windows) several Laravel sites share one process: putenv()
// let another site's values replace these mid-request (APP_ENV "production", DB "laravel", no APP_KEY), which
// showed the maintenance page at random. env() keeps working everywhere.
Illuminate\Support\Env::disablePutenv();

return Application::configure(basePath: dirname(__DIR__))
    ->withRouting(
        web: __DIR__.'/../routes/web.php',
        api: __DIR__.'/../routes/api.php',
        commands: __DIR__.'/../routes/console.php',
        // channels: __DIR__.'/../routes/channels.php',
        health: '/up',
    )
    ->withMiddleware(function (Middleware $middleware) {
        // Middleware
        $middleware->append([
            // \App\Http\Middleware\TrustHosts::class,
            \App\Http\Middleware\TrustProxies::class,
            \App\Http\Middleware\PreventRequestsDuringMaintenance::class,
            \App\Http\Middleware\TrimStrings::class,
        ]);

        // RouteMiddleware / Alias
        $middleware->alias([
            'auth' => \App\Http\Middleware\Authenticate::class,
            'guest' => \App\Http\Middleware\RedirectIfAuthenticated::class,
            'XSS' => \App\Http\Middleware\XSS::class,
            'revalidate' => \App\Http\Middleware\RevalidateBackHistory::class,
            'pusher' => \App\Http\Middleware\pusherConfig::class,
            'pos.hub' => \App\Http\Middleware\PosHubAuthenticate::class,
        ]);

        // middlewareGroups / Group Middleware
        // Append middleware to the 'web' group
        // Laravel 11's web group already runs EncryptCookies; adding the app copy
        // here encrypted every cookie twice. (Its $except list is empty.)
        $middleware->appendToGroup('web', [
            \App\Http\Middleware\FilterRequest::class,
        ]);

        // Append middleware to the 'api' group
        $middleware->appendToGroup('api', [
            // \Laravel\Sanctum\Http\Middleware\EnsureFrontendRequestsAreStateful::class,
        ]);


        // Exclude specific routes from CSRF protection
        $middleware->validateCsrfTokens(
            except: [
                'plan/paytm/*',
                '/customer/paytm/*',
                'plan-pay-with-paymentwall/*',
                'invoice-pay-with-paymentwall/*',
                'iyzipay/callback/*',
                'paytab-success/*',
                '/aamarpay/*',
                'plan-easebuzz-payment-notify*',
                'invoice-easebuzz-payment-notify*',
            ] // Add your routes here
        );

    })
    ->withExceptions(function (Exceptions $exceptions) {
        $exceptions->renderable(function (\Exception $e) {
            if ($e->getPrevious() instanceof \Illuminate\Session\TokenMismatchException) {
                return redirect()->back()->with('error', 'Your session expired. Please refresh and try again.');
            };
        });

        // Show friendly maintenance page instead of technical errors when debug is off
        // Only for real server errors: Laravel's own handling must still
        // run for "not logged in" (redirect to login), validation
        // (back with errors), not found / forbidden / expired page
        // (404 / 403 / 419) and the like. Catching those too turned a
        // logged-out visit to /pos-restaurant or /pos-shift, a wrong POS
        // login and even a missing favicon into the maintenance page.
        $exceptions->renderable(function (\Throwable $e) {
            if ($e instanceof \Illuminate\Auth\AuthenticationException
                || $e instanceof \Illuminate\Validation\ValidationException
                || $e instanceof \Illuminate\Auth\Access\AuthorizationException
                || $e instanceof \Illuminate\Session\TokenMismatchException
                || $e instanceof \Illuminate\Database\Eloquent\ModelNotFoundException
                || $e instanceof \Illuminate\Http\Exceptions\HttpResponseException
                || $e instanceof \Symfony\Component\HttpKernel\Exception\HttpExceptionInterface) {
                return null;
            }
            if (! config('app.debug') && ! request()->expectsJson()) {
                return response()->view('errors.maintenance', [], 500);
            }
            return null;
        });
    })->create();
