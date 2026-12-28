@extends('layouts.admin')
@section('page-title')
    {{ __('Loss / write-off') }}
@endsection
@section('breadcrumb')
    <li class="breadcrumb-item"><a href="{{ route('dashboard') }}">{{ __('Dashboard') }}</a></li>
    <li class="breadcrumb-item"><a href="{{ route('reports.product.transactions') }}">{{ __('Product transactions') }}</a></li>
    <li class="breadcrumb-item">{{ __('Loss / write-off') }}</li>
@endsection

@section('action-btn')
    <div class="float-end">
        <a href="#" onclick="window.print(); return false;" class="btn btn-sm btn-primary" title="{{ __('Print') }}"><i class="ti ti-printer"></i></a>
    </div>
@endsection

@section('content')
    <div class="card">
        <div class="card-body">
            <h4>{{ __('Loss / write-off') }} {{ $doc->write_off_no ?: ('#' . $doc->id) }}</h4>
            <p class="text-muted">{{ __('Date') }}: {{ $doc->date ? \Carbon\Carbon::parse($doc->date)->format('Y-m-d') : optional($doc->created_at)->format('Y-m-d') }}</p>
            <p><strong>{{ __('Product') }}:</strong> {{ $doc->product->name ?? ('#' . $doc->product_id) }}</p>
            <p><strong>{{ __('Quantity') }}:</strong> {{ number_format((float) $doc->quantity, 2) }}</p>
            <p><strong>{{ __('Warehouse') }}:</strong> {{ $doc->warehouse->name ?? ('#' . $doc->warehouse_id) }}</p>
            <p><strong>{{ __('Reason') }}:</strong> {{ $doc->reason ?: '—' }}</p>
            <p><strong>{{ __('Issued by') }}:</strong> {{ $doc->issuer_name ?: '—' }}</p>
            <p><strong>{{ __('Authorized by') }}:</strong> {{ $doc->authorized_by ?: '—' }}</p>
            <p><strong>{{ __('Witness') }}:</strong> {{ $doc->witness_name ?: '—' }}</p>
            <p><strong>{{ __('Unit cost') }}:</strong> {{ number_format((float) ($doc->unit_cost ?? 0), 2) }}
                &nbsp; <strong>{{ __('Cost of goods') }}:</strong> {{ number_format((float) ($doc->cost_of_goods ?? 0), 2) }}</p>
            <a href="{{ url()->previous() }}" class="btn btn-sm btn-outline-primary mt-3">{{ __('Back') }}</a>
        </div>
    </div>
@endsection