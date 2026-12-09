@extends('layouts.admin')
@section('page-title')
    {{ __('Receipts') }}
@endsection

@section('breadcrumb')
    <li class="breadcrumb-item"><a href="{{ route('dashboard') }}">{{ __('Dashboard') }}</a></li>
    <li class="breadcrumb-item">{{ __('Receipts') }}</li>
@endsection

@section('content')
    {{-- Every payment received on an invoice: invoice "Add payment", POS, Treasury receipts, online payments. --}}
    <div class="row">
        <div class="col-sm-12">
            <div class="card">
                <div class="card-body">
                    {{ Form::open(['route' => ['invoice-receipts.index'], 'method' => 'GET']) }}
                    <div class="row align-items-end g-2">
                        <div class="col-md-2">
                            {{ Form::label('from', __('From'), ['class' => 'form-label']) }}
                            {{ Form::date('from', $from, ['class' => 'form-control']) }}
                        </div>
                        <div class="col-md-2">
                            {{ Form::label('to', __('To'), ['class' => 'form-label']) }}
                            {{ Form::date('to', $to, ['class' => 'form-control']) }}
                        </div>
                        <div class="col-md-2">
                            {{ Form::label('customer', __('Customer'), ['class' => 'form-label']) }}
                            {{ Form::select('customer', $customers, request('customer'), ['class' => 'form-control select']) }}
                        </div>
                        <div class="col-md-2">
                            {{ Form::label('account', __('Account'), ['class' => 'form-label']) }}
                            {{ Form::select('account', $accounts, request('account'), ['class' => 'form-control select']) }}
                        </div>
                        <div class="col-md-2">
                            {{ Form::label('source', __('Source'), ['class' => 'form-label']) }}
                            {{ Form::select('source', $sources, request('source'), ['class' => 'form-control select']) }}
                        </div>
                        <div class="col-md-2">
                            {{ Form::label('search', __('Receipt / Invoice / Ref'), ['class' => 'form-label']) }}
                            {{ Form::text('search', request('search'), ['class' => 'form-control', 'placeholder' => __('Search…')]) }}
                        </div>
                        <div class="col-12 d-flex justify-content-end gap-2 mt-2">
                            <button type="submit" class="btn btn-sm btn-primary"><i class="ti ti-search"></i> {{ __('Apply') }}</button>
                            <a href="{{ route('invoice-receipts.index') }}" class="btn btn-sm btn-danger"><i class="ti ti-trash-off"></i> {{ __('Reset') }}</a>
                        </div>
                    </div>
                    {{ Form::close() }}
                </div>
            </div>
        </div>
    </div>

    <div class="row">
        <div class="col-md-4">
            <div class="card"><div class="card-body">
                <h6 class="text-muted mb-1">{{ __('Receipts issued') }}</h6>
                <h3 class="mb-0">{{ $count }}</h3>
            </div></div>
        </div>
        <div class="col-md-4">
            <div class="card"><div class="card-body">
                <h6 class="text-muted mb-1">{{ __('Total received') }}</h6>
                <h3 class="mb-0">{{ \Auth::user()->priceFormat($total) }}</h3>
            </div></div>
        </div>
        <div class="col-md-4">
            <div class="card"><div class="card-body">
                <h6 class="text-muted mb-1">{{ __('By account') }}</h6>
                @forelse ($byAccount as $account => $sum)
                    <div class="d-flex justify-content-between small"><span>{{ $account }}</span><strong>{{ \Auth::user()->priceFormat($sum) }}</strong></div>
                @empty
                    <span class="text-muted small">—</span>
                @endforelse
            </div></div>
        </div>
    </div>

    <div class="row">
        <div class="col-md-12">
            <div class="card">
                <div class="card-body table-border-style">
                    <div class="table-responsive">
                        <table class="table datatable">
                            <thead>
                            <tr>
                                <th>{{ __('Receipt') }}</th>
                                <th>{{ __('Date') }}</th>
                                <th>{{ __('Customer') }}</th>
                                <th>{{ __('Invoice') }}</th>
                                <th>{{ __('Source') }}</th>
                                <th>{{ __('Account') }}</th>
                                <th>{{ __('Reference') }}</th>
                                <th class="text-end">{{ __('Amount') }}</th>
                                <th>{{ __('Action') }}</th>
                            </tr>
                            </thead>
                            <tbody>
                            @foreach ($receipts as $r)
                                <tr class="{{ $r['voided'] ? 'text-decoration-line-through text-muted' : '' }}">
                                    <td>
                                        <a href="{{ route('invoice-receipts.show', $r['id']) }}" class="btn btn-outline-primary">{{ $r['number'] }}</a>
                                        @if ($r['voided'])<span class="badge bg-danger ms-1">{{ __('Voided') }}</span>@endif
                                    </td>
                                    <td>{{ \Auth::user()->dateFormat($r['date']) }}</td>
                                    <td>{{ $r['customer'] }}</td>
                                    <td><a href="{{ route('invoice.show', \Crypt::encrypt($r['invoice_row_id'])) }}">{{ $r['invoice_number'] }}</a></td>
                                    <td>
                                        @if ($r['source'] === 'pos')<span class="badge bg-info">{{ __('POS') }}</span>
                                        @elseif ($r['source'] === 'treasury')<span class="badge bg-warning text-dark">{{ __('Treasury receipt') }}</span>
                                        @else<span class="badge bg-primary">{{ __('Invoice payment') }}</span>@endif
                                    </td>
                                    <td>{{ $r['account'] }}</td>
                                    <td>{{ $r['reference'] ?: '—' }}</td>
                                    <td class="text-end">{{ \Auth::user()->priceFormat($r['amount']) }}</td>
                                    <td>
                                        <a href="{{ route('invoice-receipts.show', $r['id']) }}" target="_blank" class="btn btn-sm bg-warning"
                                           data-bs-toggle="tooltip" title="{{ __('Print receipt') }}"><i class="ti ti-printer text-white"></i></a>
                                    </td>
                                </tr>
                            @endforeach
                            </tbody>
                        </table>
                    </div>
                </div>
            </div>
        </div>
    </div>
@endsection
