@extends('layouts.admin')
@section('page-title')
    {{ __('LAN servers') }}
@endsection
@section('breadcrumb')
    <li class="breadcrumb-item"><a href="{{ route('dashboard') }}">{{ __('Dashboard') }}</a></li>
    <li class="breadcrumb-item"><a href="{{ route('pos-shift.index') }}">{{ __('POS') }}</a></li>
    <li class="breadcrumb-item">{{ __('LAN servers') }}</li>
@endsection

@section('content')
    <div class="row">
        <div class="col-12">
            @if ($pairing)
                <div class="alert alert-success">
                    <h5 class="mb-2">{{ __('Pairing code for') }} {{ $pairing['name'] }}</h5>
                    <p class="mb-1">{{ __('On the Server PC, open ERP SAAS CASHIER APP → "This PC is the server" → "Connect to ERP SaaS", then enter:') }}</p>
                    <p class="mb-1">{{ __('ERP SaaS address') }}: <strong>{{ $pairing['url'] }}</strong></p>
                    <p class="mb-1">{{ __('Pairing code') }}: <strong style="font-size:1.6rem;letter-spacing:.15em">{{ $pairing['code'] }}</strong></p>
                    <small>{{ __('Single use, valid until') }} {{ $pairing['expires'] }}. {{ __('It is shown only once.') }}</small>
                </div>
            @endif

            <div class="card">
                <div class="card-body">
                    <h5>{{ __('Add server') }}</h5>
                    <p class="text-muted">{{ __('A Server PC runs the POS for its branches over the shop network, with or without internet, and sends every sale here when online.') }}</p>
                    <form method="post" action="{{ route('pos-hubs.store') }}" class="row g-2 align-items-end">
                        @csrf
                        <div class="col-md-4">
                            <label class="form-label">{{ __('Server name') }}</label>
                            <input type="text" name="name" class="form-control" required maxlength="120" placeholder="{{ __('e.g. Main shop server') }}">
                        </div>
                        <div class="col-md-6">
                            <label class="form-label">{{ __('Branches') }}</label>
                            <select name="branch_ids[]" class="form-control" multiple required size="3">
                                @foreach ($branches as $id => $name)
                                    <option value="{{ $id }}">{{ $name }}</option>
                                @endforeach
                            </select>
                        </div>
                        <div class="col-md-2">
                            <button type="submit" class="btn btn-primary w-100">{{ __('Get pairing code') }}</button>
                        </div>
                    </form>
                </div>
            </div>

            @forelse ($hubs as $hub)
                <div class="card">
                    <div class="card-body">
                        <div class="d-flex justify-content-between align-items-start flex-wrap gap-2">
                            <div>
                                <h5 class="mb-1">{{ $hub->name }}
                                    @if ($hub->isRevoked())
                                        <span class="badge bg-danger">{{ __('Revoked') }}</span>
                                    @elseif ($hub->isOnline())
                                        <span class="badge bg-success">{{ __('Online') }}</span>
                                    @else
                                        <span class="badge bg-secondary">{{ __('Offline') }}</span>
                                    @endif
                                </h5>
                                <small class="text-muted">
                                    {{ __('Branches') }}: {{ collect($hub->branchIds())->map(fn ($id) => $branches[$id] ?? '#'.$id)->implode(', ') }}
                                    · {{ __('PC') }}: {{ $hub->machine_name ?: '—' }}
                                    · {{ __('Version') }}: {{ $hub->app_version ?: '—' }}
                                    · {{ __('Last sync') }}: {{ $hub->last_heartbeat_at ? $hub->last_heartbeat_at->diffForHumans() : '—' }}
                                    · {{ __('Waiting to upload') }}: {{ $hub->queue_size }}
                                </small>
                                @if ($hub->last_error)
                                    <div class="text-danger small mt-1">{{ $hub->last_error }}</div>
                                @endif
                            </div>
                            <div class="d-flex gap-2">
                                <form method="post" action="{{ route('pos-hubs.replace', $hub) }}">@csrf
                                    <button class="btn btn-sm btn-outline-primary" type="submit">{{ __('Replace server') }}</button>
                                </form>
                                @unless ($hub->isRevoked())
                                    <form method="post" action="{{ route('pos-hubs.revoke', $hub) }}" onsubmit="return confirm('{{ __('Revoke this server? It stops syncing at once.') }}')">@csrf
                                        <button class="btn btn-sm btn-outline-danger" type="submit">{{ __('Revoke') }}</button>
                                    </form>
                                @endunless
                            </div>
                        </div>

                        <div class="table-responsive mt-3">
                            <table class="table table-sm align-middle mb-0">
                                <thead><tr>
                                    <th>{{ __('PC') }}</th><th>{{ __('App ID') }}</th><th>{{ __('Type') }}</th><th>{{ __('Branch') }}</th>
                                    <th>{{ __('Status') }}</th><th>{{ __('Last seen') }}</th><th></th>
                                </tr></thead>
                                <tbody>
                                @forelse ($hub->devices as $device)
                                    <tr>
                                        <td>
                                            <form method="post" action="{{ route('pos-hubs.devices.rename', $device) }}" class="d-flex gap-1">@csrf
                                                <input type="text" name="name" value="{{ $device->name }}" class="form-control form-control-sm" maxlength="120" style="max-width:200px">
                                                <button class="btn btn-sm btn-light" type="submit" title="{{ __('Rename') }}"><i class="ti ti-check"></i></button>
                                            </form>
                                        </td>
                                        <td>{{ $device->app_id ?: '—' }}</td>
                                        <td>{{ __(ucfirst($device->type)) }}</td>
                                        <td>{{ $device->branch_id ? ($branches[$device->branch_id] ?? '#'.$device->branch_id) : '—' }}</td>
                                        <td>
                                            @if ($device->revoked_at)
                                                <span class="badge bg-danger">{{ __('Revoked') }}</span>
                                            @else
                                                <span class="badge {{ $device->status === 'online' ? 'bg-success' : 'bg-secondary' }}">{{ __(ucfirst($device->status)) }}</span>
                                            @endif
                                        </td>
                                        <td>{{ $device->last_seen_at ? $device->last_seen_at->diffForHumans() : '—' }}</td>
                                        <td class="text-end">
                                            @unless ($device->revoked_at)
                                                <form method="post" action="{{ route('pos-hubs.devices.revoke', $device) }}" onsubmit="return confirm('{{ __('Revoke this PC? It is logged out at once.') }}')">@csrf
                                                    <button class="btn btn-sm btn-outline-danger" type="submit">{{ __('Revoke') }}</button>
                                                </form>
                                            @endunless
                                        </td>
                                    </tr>
                                @empty
                                    <tr><td colspan="7" class="text-muted">{{ __('No PCs reported yet. Tills and production screens appear here after they pair with this server.') }}</td></tr>
                                @endforelse
                                </tbody>
                            </table>
                        </div>
                    </div>
                </div>
            @empty
                <div class="card"><div class="card-body text-muted">{{ __('No LAN servers yet.') }}</div></div>
            @endforelse
        </div>
    </div>
@endsection
