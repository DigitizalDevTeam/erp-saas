@extends('layouts.admin')
@section('page-title')
    {{ __('POS voids report') }}
@endsection
@section('breadcrumb')
    <li class="breadcrumb-item"><a href="{{ route('dashboard') }}">{{ __('Dashboard') }}</a></li>
    <li class="breadcrumb-item">{{ __('POS voids report') }}</li>
@endsection
@section('action-btn')
    <div class="float-end void-report-noprint">
        <button type="button" class="btn btn-sm btn-primary" onclick="window.print()">
            <i class="ti ti-printer"></i> {{ __('Print') }}
        </button>
    </div>
@endsection

@push('css-page')
<style>
    @media print {
        .dash-sidebar, .dash-header, .void-report-noprint, .page-header, footer, .dash-footer { display: none !important; }
        .dash-container { margin-left: 0 !important; top: 0 !important; }
        .void-report-print-title { display: block !important; }
        .card { box-shadow: none !important; border: 0 !important; }
        table { font-size: 11px; }
    }
    .void-report-print-title { display: none; }
</style>
@endpush

@section('content')
    <div class="row">
        <div class="col-12">
            <div class="card">
                <div class="card-body">
                    <h4 class="void-report-print-title">{{ __('POS voids report') }} — {{ \Auth::user()->dateFormat($from) }} – {{ \Auth::user()->dateFormat($to) }}</h4>

                    <form method="get" class="row g-3 mb-4 void-report-noprint">
                        <div class="col-auto">
                            <label class="form-label">{{ __('From') }}</label>
                            <input type="date" name="date_from" class="form-control form-control-sm" value="{{ $from }}">
                        </div>
                        <div class="col-auto">
                            <label class="form-label">{{ __('To') }}</label>
                            <input type="date" name="date_to" class="form-control form-control-sm" value="{{ $to }}">
                        </div>
                        <div class="col-auto">
                            <label class="form-label">{{ __('Type') }}</label>
                            <select name="type" class="form-select form-select-sm" style="min-width:150px;">
                                <option value="">{{ __('All') }}</option>
                                <option value="void" {{ $type === 'void' ? 'selected' : '' }}>{{ __('Voided') }}</option>
                                <option value="deleted" {{ $type === 'deleted' ? 'selected' : '' }}>{{ __('Deleted after sending') }}</option>
                            </select>
                        </div>
                        <div class="col-auto">
                            <label class="form-label">{{ __('User') }}</label>
                            <select name="user_id" class="form-select form-select-sm" style="min-width:180px;">
                                <option value="">{{ __('All') }}</option>
                                @foreach($users as $id => $name)
                                    <option value="{{ $id }}" {{ (int) $userId === (int) $id ? 'selected' : '' }}>{{ $name }}</option>
                                @endforeach
                            </select>
                        </div>
                        <div class="col-auto d-flex align-items-end">
                            <button type="submit" class="btn btn-sm btn-primary">{{ __('Filter') }}</button>
                        </div>
                    </form>

                    <div class="row mb-3">
                        <div class="col-md-3 col-6"><div class="border rounded p-2"><small class="text-muted">{{ __('Lines') }}</small><h5 class="mb-0">{{ $totals['count'] }}</h5><small>{{ __('Voided') }}: {{ $totals['voids'] }} · {{ __('Deleted') }}: {{ $totals['deleted'] }}</small></div></div>
                        <div class="col-md-3 col-6"><div class="border rounded p-2"><small class="text-muted">{{ __('Quantity') }}</small><h5 class="mb-0">{{ rtrim(rtrim(number_format($totals['qty'], 2, '.', ''), '0'), '.') }}</h5></div></div>
                        <div class="col-md-3 col-6"><div class="border rounded p-2"><small class="text-muted">{{ __('Value') }}</small><h5 class="mb-0 text-danger">{{ \Auth::user()->priceFormat($totals['value']) }}</h5></div></div>
                    </div>

                    <div class="table-responsive">
                        <table class="table table-hover table-sm">
                            <thead>
                                <tr>
                                    <th>{{ __('Date') }}</th>
                                    <th>{{ __('Type') }}</th>
                                    <th>{{ __('POS') }}</th>
                                    <th>{{ __('Table') }}</th>
                                    <th>{{ __('Item') }}</th>
                                    <th class="text-end">{{ __('Qty') }}</th>
                                    <th class="text-end">{{ __('Value') }}</th>
                                    <th>{{ __('Reason') }}</th>
                                    <th>{{ __('Done by') }}</th>
                                    <th>{{ __('Approved by') }}</th>
                                    <th>{{ __('Waiter') }}</th>
                                </tr>
                            </thead>
                            <tbody>
                                @forelse($lines as $l)
                                    <tr>
                                        <td class="text-nowrap">{{ \Carbon\Carbon::parse($l->date)->format('Y-m-d H:i') }}</td>
                                        <td>
                                            @if($l->type === 'void')
                                                <span class="badge bg-danger">{{ __('Voided') }}</span>
                                            @else
                                                <span class="badge bg-warning text-dark">{{ __('Deleted') }}</span>
                                            @endif
                                        </td>
                                        <td class="text-nowrap">{{ $l->pos_number }}</td>
                                        <td>{{ $l->table !== '' ? $l->table : '—' }}</td>
                                        <td>{{ $l->item }}</td>
                                        <td class="text-end">{{ rtrim(rtrim(number_format($l->qty, 2, '.', ''), '0'), '.') }}</td>
                                        <td class="text-end text-nowrap">{{ \Auth::user()->priceFormat($l->value) }}</td>
                                        <td style="min-width:240px; max-width:340px; white-space:normal;">{{ $l->reason !== '' ? $l->reason : '—' }}</td>
                                        <td>{{ $l->by }}</td>
                                        <td>{{ $l->approved_by }}</td>
                                        <td>{{ $l->waiter }}</td>
                                    </tr>
                                @empty
                                    <tr><td colspan="11" class="text-center text-muted">{{ __('No voids in this period.') }}</td></tr>
                                @endforelse
                            </tbody>
                        </table>
                    </div>
                </div>
            </div>
        </div>
    </div>
@endsection
