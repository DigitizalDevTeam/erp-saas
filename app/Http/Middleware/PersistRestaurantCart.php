<?php

namespace App\Http\Middleware;

use App\Services\RestaurantCartDraftStore;
use Closure;
use Illuminate\Http\Request;
use Illuminate\Support\Facades\Auth;

/**
 * Keeps the restaurant POS cart (`pos_restaurant_cart`) in the database.
 *
 * Before the request: the session cart is replaced with the company's
 * drafts from the database (the database is the source of truth, so a
 * stale session can never bring back items another terminal already sent).
 * After the request: only the cart keys the request changed are saved.
 *
 * A request that drops the whole session cart (Switch User, logout,
 * session invalidation) does not delete anything: the drafts stay for the
 * next login. Items are only removed when a request removes their key
 * (send to production, payment, join/move table, remove from cart, ...).
 */
class PersistRestaurantCart
{
    public const SESSION_KEY = 'pos_restaurant_cart';

    private const MIGRATED_FLAG = 'pos_restaurant_cart_db_synced';

    public function __construct(private RestaurantCartDraftStore $store)
    {
    }

    public function handle(Request $request, Closure $next)
    {
        $user = Auth::user();
        if (! $user || ! $request->hasSession() || ! RestaurantCartDraftStore::available()) {
            return $next($request);
        }

        $companyId = (int) $user->creatorId();
        $userId = (int) $user->id;
        $session = $request->session();

        $before = $this->store->load($companyId);
        $current = $before;

        // One-time hand-over of carts that only existed in this session
        // before the database copy was introduced.
        $flag = self::MIGRATED_FLAG . '_' . $companyId;
        if (! $session->get($flag)) {
            $legacy = $session->get(self::SESSION_KEY, []);
            if (is_array($legacy)) {
                foreach ($legacy as $key => $items) {
                    if (! array_key_exists($key, $current) && ! empty($items)) {
                        $current[$key] = $items;
                    }
                }
            }
            $session->put($flag, true);
        }

        $session->put(self::SESSION_KEY, $current);

        $response = $next($request);

        if ($session->has(self::SESSION_KEY)) {
            $after = $session->get(self::SESSION_KEY);
            if (is_array($after)) {
                $this->store->applyDiff($companyId, $before, $after, $userId);
            }
        }

        return $response;
    }
}
