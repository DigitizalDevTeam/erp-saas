@extends('layouts.admin')
@section('page-title')
    {{ __('Store Check') }} #{{ $audit->id }}
@endsection
@section('breadcrumb')
    <li class="breadcrumb-item"><a href="{{ route('dashboard') }}">{{ __('Dashboard') }}</a></li>
    <li class="breadcrumb-item"><a href="{{ route('reports.product.store-check.history') }}">{{ __('Store Check History') }}</a></li>
    <li class="breadcrumb-item">#{{ $audit->id }}</li>
@endsection

@section('action-btn')
    <div class="float-end d-flex gap-2">
        <a href="{{ route('reports.product.store-check.show', ['id' => $audit->id, 'print' => 1, 'show' => $show]) }}" target="_blank" class="btn btn-sm btn-secondary">
            <i class="ti ti-printer"></i> {{ __('Print') }}
        </a>
        <a href="{{ route('reports.product.store-check.show', ['id' => $audit->id, 'export' => 'xlsx', 'show' => $show]) }}" class="btn btn-sm btn-success">
            <i class="ti ti-file-spreadsheet"></i> {{ __('Export Excel') }}
        </a>
        <a href="{{ route('reports.product.store-check.history', array_filter(['warehouse_id' => $audit->warehouse_id])) }}" class="btn btn-sm btn-outline-primary">{{ __('Back to history') }}</a>
    </div>
@endsection

@section('content')
    <div class="card">
        <div class="card-body">
            <div class="row mb-3">
                <div class="col-md-3">
                    <div class="text-muted small text-uppercase">{{ __('Check Date') }}</div>
                    <div class="fw-semibold">{{ $audit->check_date ? Auth::user()->dateFormat($audit->check_date) : Auth::user()->dateFormat($audit->created_at) }}</div>
                </div>
                <div class="col-md-3">
                    <div class="text-muted small text-uppercase">{{ __('Warehouse') }}</div>
                    <div class="fw-semibold">{{ $audit->warehouse->name ?? '—' }}</div>
                </div>
                <div class="col-md-3">
                    <div class="text-muted small text-uppercase">{{ __('Period') }}</div>
                    <div class="fw-semibold">{{ ucfirst($audit->period_type) }}</div>
                </div>
                <div class="col-md-3">
                    <div class="text-muted small text-uppercase">{{ __('Saved At') }}</div>
                    <div class="fw-semibold">{{ Auth::user()->dateFormat($audit->created_at) }}</div>
                </div>
            </div>
            @if($audit->notes)
                <p><strong>{{ __('Notes') }}:</strong> {{ $audit->notes }}</p>
            @endif

            @php
                $diffCount = $audit->lines->filter(fn ($l) => $l->difference !== null && (float) $l->difference != 0)->count();
                $counted = $audit->lines->filter(fn ($l) => $l->physical_quantity !== null)->count();
                $canApplyStock = \App\Services\StockAuditAdjustmentService::canApply(Auth::user());
                $newerApplied = $audit->applied_at ? null : \App\Services\StockAuditAdjustmentService::newerAppliedCheck($audit);
                $outOfDate = \App\Services\StockAuditAdjustmentService::isOutOfDate($audit);
            @endphp

            @if($audit->applied_at)
                <div class="alert alert-success py-2">
                    {{ __('Applied to the stock on :date by :user.', ['date' => Auth::user()->dateFormat($audit->applied_at) . ' ' . $audit->applied_at->format('H:i'), 'user' => optional($audit->appliedByUser)->name ?? '—']) }}
                </div>
            @elseif($newerApplied)
                <div class="alert alert-secondary py-2">
                    {{ __('Out of date: a newer store check of this warehouse (#:id) is already applied. This count can no longer be applied; count again instead.', ['id' => $newerApplied->id]) }}
                </div>
            @elseif($diffCount > 0)
                @if($outOfDate)
                    <div class="alert alert-danger py-2 mb-2">
                        {{ __('Warning: this count is more than :days days old. Sales and deliveries since then are not in it, so applying it may make the stock wrong. Counting again is safer.', ['days' => \App\Services\StockAuditAdjustmentService::STALE_AFTER_DAYS]) }}
                    </div>
                @endif
                <div class="alert alert-warning py-2 d-flex flex-wrap align-items-center justify-content-between gap-2">
                    <span>{{ __('This count is not applied to the stock yet. Applying adds or removes each difference in :warehouse.', ['warehouse' => $audit->warehouse->name ?? '—']) }}</span>
                    @if($canApplyStock)
                        <form method="POST" action="{{ route('reports.product.store-check.apply', $audit->id) }}" class="m-0"
                              onsubmit="return confirm('{{ __('Apply :count difference(s) to the stock of :warehouse? This can be done once only.', ['count' => $diffCount, 'warehouse' => addslashes($audit->warehouse->name ?? '')]) }}');">
                            @csrf
                            <button type="submit" class="btn btn-sm btn-primary"><i class="ti ti-check"></i> {{ __('Apply adjustment to stock') }}</button>
                        </form>
                    @endif
                </div>
            @endif
            <div class="row g-2 mb-3">
                <div class="col-md-4">
                    <div class="border rounded p-2">
                        <div class="text-muted small">{{ __('Products') }}</div>
                        <div class="fw-semibold">{{ $audit->lines->count() }}</div>
                    </div>
                </div>
                <div class="col-md-4">
                    <div class="border rounded p-2">
                        <div class="text-muted small">{{ __('Counted') }}</div>
                        <div class="fw-semibold">{{ $counted }}</div>
                    </div>
                </div>
                <div class="col-md-4">
                    <div class="border rounded p-2">
                        <div class="text-muted small">{{ __('Differences') }}</div>
                        <div class="fw-semibold {{ $diffCount ? 'text-danger' : '' }}">{{ $diffCount }}</div>
                    </div>
                </div>
            </div>

            <div class="d-flex flex-wrap align-items-center gap-2 mb-2">
                <span class="text-muted small">{{ __('Show') }}:</span>
                @foreach(['counted' => __('Counted'), 'diff' => __('Differences only'), 'all' => __('All products')] as $key => $label)
                    <a href="{{ route('reports.product.store-check.show', ['id' => $audit->id, 'show' => $key]) }}"
                       class="btn btn-sm {{ $show === $key ? 'btn-primary' : 'btn-outline-primary' }}">{{ $label }}</a>
                @endforeach
                <span class="text-muted small ms-2">{{ $visibleLines->count() }} / {{ $audit->lines->count() }}</span>
            </div>

            <div class="table-responsive">
                <table class="table table-striped">
                    <thead>
                        <tr>
                            <th>{{ __('Product') }}</th>
                            <th>{{ __('SKU') }}</th>
                            <th>{{ __('Row') }}</th>
                            <th>{{ __('Column') }}</th>
                            <th class="text-end">{{ __('System quantity') }}</th>
                            <th class="text-end">{{ __('Physical quantity') }}</th>
                            <th class="text-end">{{ __('Difference') }}</th>
                            @if($audit->applied_at)
                                <th class="text-end">{{ __('Adjusted') }}</th>
                            @endif
                        </tr>
                    </thead>
                    <tbody>
                        @forelse($visibleLines as $line)
                            <tr>
                                <td>{{ $line->product_name }}</td>
                                <td>{{ $line->sku ?: '—' }}</td>
                                <td>{{ $line->row_no ?: '—' }}</td>
                                <td>{{ $line->shelf_no ?: '—' }}</td>
                                <td class="text-end">{{ number_format((float) $line->system_quantity, 2) }}</td>
                                <td class="text-end">{{ $line->physical_quantity !== null ? number_format((float) $line->physical_quantity, 2) : '—' }}</td>
                                <td class="text-end {{ (float) ($line->difference ?? 0) < 0 ? 'text-danger' : ((float) ($line->difference ?? 0) > 0 ? 'text-success' : '') }}">
                                    {{ $line->difference !== null ? number_format((float) $line->difference, 2) : '—' }}
                                </td>
                                @if($audit->applied_at)
                                    <td class="text-end">
                                        @if ($line->adjusted_quantity !== null)
                                            {{ number_format((float) $line->adjusted_quantity, 2) }}
                                        @elseif ((float) ($line->difference ?? 0) != 0)
                                            <span class="badge bg-danger" title="{{ __('This line was not adjusted. Count it again in a new store check.') }}">{{ __('Not adjusted') }}</span>
                                        @else
                                            —
                                        @endif
                                    </td>
                                @endif
                            </tr>
                        @empty
                            <tr><td colspan="{{ $audit->applied_at ? 8 : 7 }}" class="text-center text-muted">{{ __('No products to show.') }}</td></tr>
                        @endforelse
                    </tbody>
                </table>
            </div>
        </div>
    </div>
@endsection
