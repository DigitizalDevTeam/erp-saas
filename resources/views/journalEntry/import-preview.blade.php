@extends('layouts.admin')
@section('page-title')
    {{ __('Import Preview') }}
@endsection

@section('breadcrumb')
    <li class="breadcrumb-item"><a href="{{ route('dashboard') }}">{{ __('Dashboard') }}</a></li>
    <li class="breadcrumb-item"><a href="{{ route('journal-entry.index') }}">{{ __('Journal Entry') }}</a></li>
    <li class="breadcrumb-item">{{ __('Import Preview') }}</li>
@endsection

@php
    $entries = $result['entries'] ?? [];
    $counts = ['new' => 0, 'update' => 0, 'duplicate' => 0, 'error' => 0];
    $lineCounts = ['new' => 0, 'update' => 0, 'duplicate' => 0, 'error' => 0];
    foreach ($entries as $entry) {
        $counts[$entry['status']]++;
        $lineCounts[$entry['status']] += $entry['lines'];
    }
    $statusLabels = [
        'new' => __('New'),
        'update' => __('Will update'),
        'duplicate' => __('Duplicate – ignored'),
        'error' => __('Error – not imported'),
    ];
    $statusClasses = ['new' => 'success', 'update' => 'info', 'duplicate' => 'warning', 'error' => 'danger'];
    $missing = array_values($result['missing_accounts'] ?? []);
    $created = array_values($result['accounts_created'] ?? []);
    $otherErrors = [];
    $groupErrors = [];
    foreach ($entries as $entry) {
        foreach ($entry['messages'] as $m) {
            $groupErrors[$m] = true;
        }
    }
    foreach ($result['errors'] ?? [] as $m) {
        if (! isset($groupErrors[$m])) {
            $otherErrors[] = $m;
        }
    }
    $willSave = $counts['new'] + $counts['update'];
@endphp

@section('content')
    <div class="card mb-3">
        <div class="card-body">
            <h5 class="mb-1">{{ __('Check the file before importing') }}</h5>
            <p class="text-muted mb-3">
                {{ $fileName }} — {{ count($entries) }} {{ __('entries') }}, {{ array_sum($lineCounts) }} {{ __('lines') }}.
                {{ __('Nothing has been saved yet.') }}
                @if ($updateExisting) <span class="badge bg-info">{{ __('Update entries already imported') }}</span> @endif
                @if ($createMissing) <span class="badge bg-secondary">{{ __('Create missing sub-accounts') }}</span> @endif
            </p>
            <div class="row g-2">
                @foreach ($statusLabels as $key => $label)
                    <div class="col-6 col-md-3">
                        <div class="border rounded p-2 border-{{ $statusClasses[$key] }}">
                            <div class="text-{{ $statusClasses[$key] }} fw-bold fs-4">{{ $counts[$key] }}</div>
                            <div class="small">{{ $label }}</div>
                            <div class="small text-muted">{{ $lineCounts[$key] }} {{ __('lines') }}</div>
                        </div>
                    </div>
                @endforeach
            </div>

            @if (! empty($missing))
                <div class="alert alert-danger mt-3 mb-0">
                    <strong>{{ __('Account codes not found in your chart of accounts (:count):', ['count' => count($missing)]) }}</strong>
                    {{ implode(', ', $missing) }}
                    <div class="small mt-1">{{ __('Create these accounts first, or upload again with "Create missing sub-accounts" ticked.') }}</div>
                </div>
            @endif
            @if (! empty($created))
                <div class="alert alert-info mt-3 mb-0">
                    <strong>{{ __('Sub-accounts that will be created (:count):', ['count' => count($created)]) }}</strong>
                    {{ implode(', ', $created) }}
                </div>
            @endif
            @if (! empty($otherErrors))
                <div class="alert alert-danger mt-3 mb-0">
                    @foreach (array_slice($otherErrors, 0, 20) as $m)
                        <div>{{ $m }}</div>
                    @endforeach
                </div>
            @endif

            <div class="d-flex gap-2 mt-3">
                {{ Form::open(['route' => 'journal-entry.import.confirm', 'method' => 'post']) }}
                    <input type="hidden" name="token" value="{{ $token }}">
                    <button type="submit" class="btn btn-primary" @if ($willSave === 0) disabled @endif
                        onclick="this.disabled=true; this.form.submit();">
                        <i class="ti ti-check"></i>
                        {{ __('Confirm import') }}:
                        {{ __(':new new, :update updated', ['new' => $counts['new'], 'update' => $counts['update']]) }}
                    </button>
                {{ Form::close() }}
                {{ Form::open(['route' => 'journal-entry.import.cancel', 'method' => 'post']) }}
                    <input type="hidden" name="token" value="{{ $token }}">
                    <button type="submit" class="btn btn-secondary">{{ __('Cancel') }}</button>
                {{ Form::close() }}
            </div>
            @if ($counts['duplicate'] + $counts['error'] > 0)
                <p class="small text-muted mt-2 mb-0">
                    {{ __(':duplicate duplicates and :error entries with errors will be ignored.', ['duplicate' => $counts['duplicate'], 'error' => $counts['error']]) }}
                </p>
            @endif
        </div>
    </div>

    <div class="card">
        <div class="card-body">
            <div class="btn-group btn-group-sm mb-3" role="group" id="je-preview-filter">
                <button type="button" class="btn btn-outline-dark active" data-status="all">{{ __('All') }} ({{ count($entries) }})</button>
                @foreach ($statusLabels as $key => $label)
                    <button type="button" class="btn btn-outline-{{ $statusClasses[$key] }}" data-status="{{ $key }}">{{ $label }} ({{ $counts[$key] }})</button>
                @endforeach
            </div>
            <div class="table-responsive">
                <table class="table table-sm table-hover" id="je-preview-table">
                    <thead>
                        <tr>
                            <th>{{ __('Rows') }}</th>
                            <th>{{ __('Reference') }}</th>
                            <th>{{ __('Date') }}</th>
                            <th>{{ __('Description') }}</th>
                            <th class="text-end">{{ __('Lines') }}</th>
                            <th class="text-end">{{ __('Amount') }}</th>
                            <th>{{ __('Status') }}</th>
                        </tr>
                    </thead>
                    <tbody>
                        @foreach ($entries as $entry)
                            <tr data-status="{{ $entry['status'] }}">
                                <td class="text-muted">{{ $entry['rows'] }}</td>
                                <td>{{ $entry['reference'] }}</td>
                                <td>{{ $entry['date'] !== '' ? \Auth::user()->dateFormat($entry['date']) : '—' }}</td>
                                <td>{!! $entry['description'] !== '' ? e($entry['description']) : '<span class="text-danger">'.e(__('(empty)')).'</span>' !!}</td>
                                <td class="text-end">{{ $entry['lines'] }}</td>
                                <td class="text-end">{{ \Auth::user()->priceFormat($entry['total']) }}</td>
                                <td>
                                    <span class="badge bg-{{ $statusClasses[$entry['status']] }}">{{ $statusLabels[$entry['status']] }}</span>
                                    @foreach ($entry['messages'] as $m)
                                        <div class="small text-danger">{{ $m }}</div>
                                    @endforeach
                                </td>
                            </tr>
                        @endforeach
                    </tbody>
                </table>
            </div>
        </div>
    </div>
@endsection

@push('script-page')
    <script>
        document.querySelectorAll('#je-preview-filter [data-status]').forEach(function (btn) {
            btn.addEventListener('click', function () {
                var status = btn.getAttribute('data-status');
                document.querySelectorAll('#je-preview-filter [data-status]').forEach(function (b) { b.classList.toggle('active', b === btn); });
                document.querySelectorAll('#je-preview-table tbody tr').forEach(function (tr) {
                    tr.style.display = (status === 'all' || tr.getAttribute('data-status') === status) ? '' : 'none';
                });
            });
        });
    </script>
@endpush
