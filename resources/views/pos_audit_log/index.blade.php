@extends('layouts.admin')
@section('page-title')
    {{ __('POS Audit Log') }}
@endsection
@section('breadcrumb')
    <li class="breadcrumb-item"><a href="{{ route('dashboard') }}">{{ __('Dashboard') }}</a></li>
    <li class="breadcrumb-item"><a href="{{ route('pos-shift.index') }}">{{ __('POS Shifts') }}</a></li>
    <li class="breadcrumb-item">{{ __('Audit Log') }}</li>
@endsection

@section('content')
    <div class="row">
        <div class="col-12">
            <div class="card">
                <div class="card-body">
                    <form method="get" class="row g-3 mb-4">
                        <div class="col-auto">
                            <label class="form-label">{{ __('Action') }}</label>
                            <select name="action" class="form-select form-select-sm" style="min-width:160px;">
                                <option value="">{{ __('All') }}</option>
                                @foreach(\App\Models\PosAuditLog::actionLabels() as $k => $v)
                                    <option value="{{ $k }}" {{ request('action') === $k ? 'selected' : '' }}>{{ $v }}</option>
                                @endforeach
                            </select>
                        </div>
                        <div class="col-auto">
                            <label class="form-label">{{ __('From') }}</label>
                            <input type="date" name="date_from" class="form-control form-control-sm" value="{{ request('date_from') }}">
                        </div>
                        <div class="col-auto">
                            <label class="form-label">{{ __('To') }}</label>
                            <input type="date" name="date_to" class="form-control form-control-sm" value="{{ request('date_to') }}">
                        </div>
                        <div class="col-auto d-flex align-items-end">
                            <button type="submit" class="btn btn-sm btn-primary">{{ __('Filter') }}</button>
                        </div>
                    </form>
                    <div class="table-responsive">
                        <table class="table table-hover">
                            <thead>
                                <tr>
                                    <th>{{ __('Date') }}</th>
                                    <th>{{ __('Action') }}</th>
                                    <th>{{ __('User') }}</th>
                                    <th>{{ __('Table') }}</th>
                                    <th>{{ __('Bill') }}</th>
                                    <th>{{ __('Approved by') }}</th>
                                    <th>{{ __('Description') }}</th>
                                    <th>{{ __('IP') }}</th>
                                </tr>
                            </thead>
                            <tbody>
                                @forelse($logs as $log)
                                    <tr>
                                        <td>{{ $log->created_at ? $log->created_at->format('Y-m-d H:i:s') : '-' }}</td>
                                        <td><span class="badge bg-secondary">{{ $log->action }}</span></td>
                                        <td>{{ $log->user ? $log->user->name : '-' }}</td>
                                        @php $ctx = $context[$log->id] ?? ['tables' => '', 'bill' => null]; @endphp
                                        <td class="text-nowrap">{{ $ctx['tables'] !== '' ? $ctx['tables'] : '—' }}</td>
                                        <td class="text-nowrap">@if($ctx['bill'])<a href="{{ $ctx['bill']['url'] }}" target="_blank">{{ $ctx['bill']['label'] }}</a>@else — @endif</td>
                                        @php
                                            $m = is_array($log->meta) ? $log->meta : [];
                                            $approvedBy = $m['approved_by_name'] ?? (isset($m['authorized_by']) ? ($approverNames[$m['authorized_by']] ?? null) : null);
                                        @endphp
                                        <td>{{ $approvedBy ?: '—' }}</td>
                                        <td>{{ $log->displayDescription() ?: '—' }}</td>
                                        <td><small>{{ $log->ip ?: '—' }}</small></td>
                                    </tr>
                                @empty
                                    <tr><td colspan="8" class="text-center text-muted">{{ __('No audit log entries.') }}</td></tr>
                                @endforelse
                            </tbody>
                        </table>
                    </div>
                    <div class="d-flex justify-content-end mt-2">
                        {{ $logs->links() }}
                    </div>
                </div>
            </div>
        </div>
    </div>
@endsection
