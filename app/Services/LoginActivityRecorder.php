<?php

namespace App\Services;

use App\Models\LoginDetail;
use App\Models\User;
use App\Models\Utility;
use Illuminate\Http\Request;

/**
 * One row in login_details per login, shown under "Recent Login
 * Activities" (sales dashboard) and the user log. Used by every way a
 * staff member starts working: the email login, the POS login (user +
 * PIN) and the PIN switch on a shared POS. Before (2026-12-12) only the
 * email login wrote a row, so cashiers logging in on the POS never
 * appeared.
 *
 * Company owners and the super admin are not logged (as before).
 * Bots are skipped. The location lookup (ip-api.com) is best effort
 * with a short timeout: a slow or failed lookup never blocks the login.
 * The date is stored in the company's timezone (set by the caller),
 * not the visitor's, so all rows of one company compare correctly.
 */
class LoginActivityRecorder
{
    public static function record(User $user, Request $request, string $via): void
    {
        if (in_array($user->type, ['company', 'super admin'], true)) {
            return;
        }

        try {
            $ip = $request->ip() ?? '127.0.0.1';
            $userAgent = (string) $request->userAgent();

            $browser = new \WhichBrowser\Parser($userAgent);
            if ($browser->device->type == 'bot') {
                return;
            }

            $details = self::locate($ip);
            $referrer = $request->headers->get('referer') ? parse_url($request->headers->get('referer')) : null;
            $details['browser_name'] = $browser->browser->name ?? null;
            $details['os_name'] = $browser->os->name ?? null;
            $details['browser_language'] = mb_substr((string) $request->server('HTTP_ACCEPT_LANGUAGE', ''), 0, 2) ?: null;
            $details['device_type'] = Utility::get_device_type($userAgent);
            $details['referrer_host'] = ! empty($referrer['host']);
            $details['referrer_path'] = ! empty($referrer['path']);
            $details['login_via'] = $via;

            $row = new LoginDetail();
            $row->user_id = $user->id;
            $row->ip = $ip;
            $timezone = Utility::settingsById($user->creatorId())['timezone'] ?? null;
            $row->date = now($timezone ?: config('app.timezone'))->format('Y-m-d H:i:s');
            $row->Details = json_encode($details);
            $row->created_by = $user->creatorId();
            $row->save();
        } catch (\Throwable $e) {
            // The login itself must never fail because of the log row.
            report($e);
        }
    }

    /** Location from ip-api.com, or an empty array when it is slow or unavailable. */
    protected static function locate(string $ip): array
    {
        if (app()->runningUnitTests()) {
            return [];
        }

        $context = stream_context_create(['http' => ['timeout' => 3]]);
        $raw = @file_get_contents('http://ip-api.com/php/'.$ip, false, $context);
        $data = $raw !== false ? @unserialize($raw, ['allowed_classes' => false]) : false;

        return is_array($data) ? $data : [];
    }
}
