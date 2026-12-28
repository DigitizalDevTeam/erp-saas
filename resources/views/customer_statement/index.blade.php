@extends('layouts.admin')
@section('page-title')
    {{ __('Customer statement') }}
@endsection
@section('breadcrumb')
    <li class="breadcrumb-item"><a href="{{ route('dashboard') }}">{{ __('Dashboard') }}</a></li>
    <li class="breadcrumb-item">{{ __('Customer statement') }}</li>
@endsection
@section('action-btn')
    <div class="float-end ms-2">
        <a href="{{ route('statement-balances.index') }}" class="btn btn-sm btn-outline-primary"><i class="ti ti-scale"></i> {{ __('Balances (clients and suppliers)') }}</a>
        <a href="{{ route('walk-in-credits.index') }}" class="btn btn-sm btn-outline-warning"><i class="ti ti-user-question"></i> {{ __('Walk-in credit sales') }}</a>
    </div>
    @if ($customer)
        <div class="float-end">
            <a href="{{ route('customer-statement.index', ['customer' => $customer->id, 'from' => $from, 'to' => $to, 'print' => 1]) }}" target="_blank"
               class="btn btn-sm btn-primary"><i class="ti ti-printer"></i> {{ __('Print') }}</a>
        </div>
    @endif
@endsection
@section('content')
    @include('customer_statement._style')
    <div class="row"><div class="col-sm-12"><div class="card"><div class="card-body">
        {{ Form::open(['route' => ['customer-statement.index'], 'method' => 'GET']) }}
        <div class="row align-items-end g-2">
            <div class="col-md-5">
                {{ Form::label('customer', __('Customer'), ['class' => 'form-label']) }}
                {{ Form::select('customer', $customers, $customer->id ?? '', ['class' => 'form-control select', 'required' => 'required']) }}
            </div>
            <div class="col-md-2">{{ Form::label('from', __('From'), ['class' => 'form-label']) }}{{ Form::date('from', $from, ['class' => 'form-control']) }}</div>
            <div class="col-md-2">{{ Form::label('to', __('To'), ['class' => 'form-label']) }}{{ Form::date('to', $to, ['class' => 'form-control']) }}</div>
            <div class="col-md-3"><button type="submit" class="btn btn-primary w-100"><i class="ti ti-search"></i> {{ __('Show statement') }}</button></div>
        </div>
        {{ Form::close() }}
    </div></div></div></div>

    @if ($customer)
        <div class="row"><div class="col-sm-12"><div class="card"><div class="card-body">
            @include('customer_statement._body')
        </div></div></div></div>
    @endif
@endsection
