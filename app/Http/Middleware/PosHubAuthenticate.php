<?php

namespace App\Http\Middleware;

use App\Models\PosHub;
use Closure;
use Illuminate\Http\Request;
use Laravel\Sanctum\PersonalAccessToken;
use Symfony\Component\HttpFoundation\Response;

/**
 * api/pos-sync/v1: only a paired, not revoked Server PC (Sanctum token with the "pos-hub" ability).
 * The hub is put on the request ("posHub"); every query is then limited to its company and branches.
 */
class PosHubAuthenticate
{
    public function handle(Request $request, Closure $next): Response
    {
        $plain = $request->bearerToken();
        $token = $plain ? PersonalAccessToken::findToken($plain) : null;
        $hub = $token?->tokenable;

        if (! $hub instanceof PosHub || ! $token->can(PosHub::ABILITY)) {
            return response()->json(['error' => 'hub.unauthenticated', 'message' => 'Pair this server again.'], 401);
        }
        if ($hub->isRevoked()) {
            return response()->json(['error' => 'hub.revoked', 'message' => 'This server was revoked in ERP SaaS.'], 403);
        }

        $token->forceFill(['last_used_at' => now()])->save();
        $request->attributes->set('posHub', $hub);

        return $next($request);
    }
}
