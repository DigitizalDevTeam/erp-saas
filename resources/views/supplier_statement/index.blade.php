@extends('layouts.admin')
@section('page-title')
    {{ __('Supplier statement') }}
@endsection
@section('breadcrumb')
    <li class="breadcrumb-item"><a href="{{ route('dashboard') }}">{{ __('Dashboard') }}</a></li>
    <li class="breadcrumb-item">{{ __('Supplier statement') }}</li>
@endsection
@section('action-btn')
    <div class="float-end ms-2">
        <a href="{{ route('statement-balances.index') }}" class="btn btn-sm btn-outline-primary"><i class="ti ti-scale"></i> {{ __('Balances (clients and suppliers)') }}</a>
    </div>
    @if ($vendor)
        <div class="float-end">
            <a href="{{ route('supplier-statement.index', ['supplier' => $vendor->id, 'from' => $from, 'to' => $to, 'print' => 1]) }}" target="_blank"
               class="btn btn-sm btn-primary"><i class="ti ti-printer"></i> {{ __('Print') }}</a>
        </div>
    @endif
@endsection
@section('content')
    @include('customer_statement._style')
    <div class="row"><div class="col-sm-12"><div class="card"><div class="card-body">
        {{ Form::open(['route' => ['supplier-statement.index'], 'method' => 'GET']) }}
        <div class="row align-items-end g-2">
            <div class="col-md-5">
                {{ Form::label('supplier', __('Supplier'), ['class' => 'form-label']) }}
                {{ Form::select('supplier', $vendors, $vendor->id ?? '', ['class' => 'form-control select', 'required' => 'required']) }}
            </div>
            <div class="col-md-2">{{ Form::label('from', __('From'), ['class' => 'form-label']) }}{{ Form::date('from', $from, ['class' => 'form-control']) }}</div>
            <div class="col-md-2">{{ Form::label('to', __('To'), ['class' => 'form-label']) }}{{ Form::date('to', $to, ['class' => 'form-control']) }}</div>
            <div class="col-md-3"><button type="submit" class="btn btn-primary w-100"><i class="ti ti-search"></i> {{ __('Show statement') }}</button></div>
        </div>
        {{ Form::close() }}
    </div></div></div></div>

    @if ($vendor)
        <div class="row"><div class="col-sm-12"><div class="card"><div class="card-body">
            @include('supplier_statement._body')
        </div></div></div></div>
    @endif
@endsection