@extends('layouts.admin')
@section('page-title')
    {{ __('Balances (clients and suppliers)') }}
@endsection
@section('breadcrumb')
    <li class="breadcrumb-item"><a href="{{ route('dashboard') }}">{{ __('Dashboard') }}</a></li>
    <li class="breadcrumb-item">{{ __('Balances (clients and suppliers)') }}</li>
@endsection
@section('action-btn')
    <div class="float-end">
        <button type="button" onclick="window.print()" class="btn btn-sm btn-primary"><i class="ti ti-printer"></i> {{ __('Print') }}</button>
    </div>
@endsection
@section('content')
    @include('customer_statement._style')
    <div class="row"><div class="col-sm-12"><div class="card"><div class="card-body">
        {{ Form::open(['route' => ['statement-balances.index'], 'method' => 'GET']) }}
        <div class="row align-items-end g-2">
            <div class="col-md-3">{{ Form::label('to', __('As of'), ['class' => 'form-label']) }}{{ Form::date('to', $to, ['class' => 'form-control']) }}</div>
            <div class="col-md-4">
                <div class="form-check mb-2">
                    <input class="form-check-input" type="checkbox" name="all" value="1" id="sb-all" {{ $showAll ? 'checked' : '' }}>
                    <label class="form-check-label" for="sb-all">{{ __('Show all (also zero balance)') }}</label>
                </div>
            </div>
            <div class="col-md-2"><button type="submit" class="btn btn-primary w-100"><i class="ti ti-search"></i> {{ __('Apply') }}</button></div>
        </div>
        {{ Form::close() }}
    </div></div></div></div>

    <div class="row"><div class="col-sm-12"><div class="card"><div class="card-body">
        <div class="cs-cards">
            @if ($canClients)<div class="{{ $toReceive > 0.004 ? 'owed' : '' }}"><span>{{ __('To receive (clients)') }}</span><strong>{{ \Auth::user()->priceFormat($toReceive) }}</strong></div>@endif
            @if ($canSuppliers)<div><span>{{ __('To pay (suppliers)') }}</span><strong>{{ \Auth::user()->priceFormat($toPay) }}</strong></div>@endif
            @if ($canClients && $canSuppliers)<div><span>{{ __('Net') }}</span><strong>{{ \Auth::user()->priceFormat($toReceive - $toPay) }}</strong></div>@endif
        </div>

        @if ($canClients)
            <h5 class="cs-title">{{ __('Clients') }}</h5>
            <table class="table cs-table">
                <thead><tr><th>{{ __('Customer') }}</th><th class="text-end">{{ __('Invoiced') }}</th><th class="text-end">{{ __('Received / credited') }}</th><th class="text-end">{{ __('Balance due') }}</th><th></th></tr></thead>
                <tbody>
                @forelse ($clients as $c)
                    <tr>
                        <td>{{ $c->name }}</td>
                        <td class="text-end">{{ \Auth::user()->priceFormat($c->in) }}</td>
                        <td class="text-end">{{ \Auth::user()->priceFormat($c->out) }}</td>
                        <td class="text-end {{ $c->balance > 0.004 ? 'text-danger fw-bold' : '' }}">{{ \Auth::user()->priceFormat($c->balance) }}</td>
                        <td class="text-end"><a href="{{ route('customer-statement.index', ['customer' => $c->id, 'to' => $to]) }}" class="btn btn-sm btn-outline-primary">{{ __('Statement') }}</a></td>
                    </tr>
                @empty
                    <tr><td colspan="5" class="text-center text-muted">{{ __('No balances.') }}</td></tr>
                @endforelse
                @if ($walkIn['count'] > 0)
                    <tr class="table-warning">
                        <td>{{ __('Walk-in credit sales not assigned to a client') }} ({{ $walkIn['count'] }})</td>
                        <td></td><td></td>
                        <td class="text-end text-danger fw-bold">{{ \Auth::user()->priceFormat($walkIn['due']) }}</td>
                        <td class="text-end"><a href="{{ route('walk-in-credits.index') }}" class="btn btn-sm btn-outline-warning">{{ __('Assign to client') }}</a></td>
                    </tr>
                @endif
                </tbody>
                <tfoot><tr><th colspan="3">{{ __('To receive (clients)') }}</th><th class="text-end">{{ \Auth::user()->priceFormat($toReceive) }}</th><th></th></tr></tfoot>
            </table>
        @endif

        @if ($canSuppliers)
            <h5 class="cs-title">{{ __('Suppliers') }}</h5>
            <table class="table cs-table">
                <thead><tr><th>{{ __('Supplier') }}</th><th class="text-end">{{ __('Billed') }}</th><th class="text-end">{{ __('Paid / credited') }}</th><th class="text-end">{{ __('Balance owed') }}</th><th></th></tr></thead>
                <tbody>
                @forelse ($suppliers as $s)
                    <tr>
                        <td>{{ $s->name }}</td>
                        <td class="text-end">{{ \Auth::user()->priceFormat($s->in) }}</td>
                        <td class="text-end">{{ \Auth::user()->priceFormat($s->out) }}</td>
                        <td class="text-end {{ $s->balance > 0.004 ? 'text-danger fw-bold' : '' }}">{{ \Auth::user()->priceFormat($s->balance) }}</td>
                        <td class="text-end"><a href="{{ route('supplier-statement.index', ['supplier' => $s->id, 'to' => $to]) }}" class="btn btn-sm btn-outline-primary">{{ __('Statement') }}</a></td>
                    </tr>
                @empty
                    <tr><td colspan="5" class="text-center text-muted">{{ __('No balances.') }}</td></tr>
                @endforelse
                </tbody>
                <tfoot><tr><th colspan="3">{{ __('To pay (suppliers)') }}</th><th class="text-end">{{ \Auth::user()->priceFormat($toPay) }}</th><th></th></tr></tfoot>
            </table>
        @endif
    </div></div></div></div>
@endsection