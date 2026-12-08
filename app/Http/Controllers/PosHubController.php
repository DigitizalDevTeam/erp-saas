<?php

namespace App\Http\Controllers;

use App\Models\PosHub;
use App\Models\PosHubDevice;
use App\Models\PosHubPairingCode;
use Illuminate\Http\Request;
use Illuminate\Support\Facades\Auth;
use Illuminate\Support\Facades\DB;

/**
 * POS → LAN servers: pair a shop's Server PC (ERP SAAS CASHIER APP), see its PCs, replace or revoke.
 */
class PosHubController extends Controller
{
    private function allowed(): bool
    {
        $user = Auth::user();

        return $user && ($user->can('manage pos') || $user->type === 'company');
    }

    public function index()
    {
        if (! $this->allowed()) {
            return redirect()->route('dashboard')->with('error', __('Permission denied.'));
        }
        $companyId = Auth::user()->creatorId();

        return view('pos_hub.index', [
            'hubs' => PosHub::where('created_by', $companyId)->with(['devices' => fn ($q) => $q->orderBy('type')->orderBy('name')])->orderByDesc('id')->get(),
            'branches' => DB::table('branches')->where('created_by', $companyId)->where('is_active', 1)->orderBy('name')->pluck('name', 'id'),
            'pairing' => session('pos_hub_pairing'),
        ]);
    }

    /** Add server: a one-time pairing code for the chosen branches (shown once). */
    public function store(Request $request)
    {
        if (! $this->allowed()) {
            return redirect()->route('dashboard')->with('error', __('Permission denied.'));
        }
        $companyId = Auth::user()->creatorId();
        $data = $request->validate([
            'name' => 'required|string|max:120',
            'branch_ids' => 'required|array|min:1',
            'branch_ids.*' => 'integer',
        ]);
        $branchIds = DB::table('branches')->where('created_by', $companyId)->whereIn('id', $data['branch_ids'])->pluck('id')->map(fn ($id) => (int) $id)->all();
        if ($branchIds === []) {
            return back()->with('error', __('Choose at least one branch.'));
        }

        [, $code] = PosHubPairingCode::issue($companyId, $data['name'], $branchIds, Auth::id());

        return redirect()->route('pos-hubs.index')->with('pos_hub_pairing', $this->pairingInfo($code, $data['name']));
    }

    /** Replace server: a code that moves this hub to a new PC (the old PC's token stops working when it is used). */
    public function replace(PosHub $hub)
    {
        if (! $this->allowed() || (int) $hub->created_by !== (int) Auth::user()->creatorId()) {
            return redirect()->route('dashboard')->with('error', __('Permission denied.'));
        }
        [, $code] = PosHubPairingCode::issue((int) $hub->created_by, $hub->name, $hub->branchIds(), Auth::id(), $hub->id);

        return redirect()->route('pos-hubs.index')->with('pos_hub_pairing', $this->pairingInfo($code, $hub->name));
    }

    public function revoke(PosHub $hub)
    {
        if (! $this->allowed() || (int) $hub->created_by !== (int) Auth::user()->creatorId()) {
            return redirect()->route('dashboard')->with('error', __('Permission denied.'));
        }
        $hub->revoke();

        return redirect()->route('pos-hubs.index')->with('success', __('Server revoked. It can no longer sync until it is paired again.'));
    }

    public function revokeDevice(PosHubDevice $device)
    {
        if (! $this->allowed() || (int) $device->created_by !== (int) Auth::user()->creatorId()) {
            return redirect()->route('dashboard')->with('error', __('Permission denied.'));
        }
        $device->update(['revoked_at' => now()]);

        return redirect()->route('pos-hubs.index')->with('success', __('PC revoked. It is logged out at the next server sync.'));
    }

    public function renameDevice(Request $request, PosHubDevice $device)
    {
        if (! $this->allowed() || (int) $device->created_by !== (int) Auth::user()->creatorId()) {
            return redirect()->route('dashboard')->with('error', __('Permission denied.'));
        }
        $device->update(['name' => $request->validate(['name' => 'required|string|max:120'])['name']]);

        return redirect()->route('pos-hubs.index')->with('success', __('PC renamed.'));
    }

    private function pairingInfo(string $code, string $name): array
    {
        return [
            'code' => PosHubPairingCode::display($code),
            'name' => $name,
            'url' => rtrim(config('app.url') ?: url('/'), '/'),
            'expires' => now()->addMinutes(PosHubPairingCode::VALID_MINUTES)->format('H:i'),
        ];
    }
}
