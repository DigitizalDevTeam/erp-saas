<?php

namespace App\Providers;

use Illuminate\Support\ServiceProvider;
use Illuminate\Support\Facades\Schema;


class AppServiceProvider extends ServiceProvider
{
    /**
     * Register any application services.
     */
    public function register(): void
    {
        //
    }

    /**
     * Bootstrap any application services.
     */
    public function boot(): void
    {
        Schema::defaultStringLength(191);

        require_once app_path('Helpers/menu_permissions.php');

        $this->useRequestHostForAssetsLocally();
    }

    /**
     * Local only: opened on another host than APP_URL's (e.g. https://erp-saas.test, whose document root is
     * public/), assets and uploads come from that same site, so an https page never loads http files
     * ("Not secure"). http://localhost/erp-saas and production keep APP_URL / ASSET_URL as they are.
     */
    private function useRequestHostForAssetsLocally(): void
    {
        if ($this->app->runningInConsole() || ! $this->app->environment('local')) {
            return;
        }

        $request = request();
        $appHost = parse_url((string) config('app.url'), PHP_URL_HOST);
        if (! $appHost || strcasecmp($request->getHost(), $appHost) === 0) {
            return;
        }

        $root = $request->getSchemeAndHttpHost();
        config([
            'app.asset_url' => $root,
            'filesystems.disks.local.url' => $root.'/storage',
            'filesystems.disks.public.url' => $root.'/storage',
        ]);
        $url = $this->app['url'];
        (fn () => $this->assetRoot = $root)->call($url); // UrlGenerator keeps its own copy of the asset root
    }
}
