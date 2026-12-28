@extends('layouts.admin')
@section('page-title')
    {{ __('Walk-in credit sales') }}
@endsection
@section('breadcrumb')
    <li class="breadcrumb-item"><a href="{{ route('dashboard') }}">{{ __('Dashboard') }}</a></li>
    <li class="breadcrumb-item"><a href="{{ route('customer-statement.index') }}">{{ __('Customer statement') }}</a></li>
    <li class="breadcrumb-item">{{ __('Walk-in credit sales') }}</li>
@endsection
@section('content')
    <div class="row"><div class="col-sm-12"><div class="card"><div class="card-body">
        <p class="text-muted mb-3">{{ __('POS credit sales saved on Walk-in, with no client. Choose the client for each one: the sale, its invoice and the debt move to that client\'s statement.') }}</p>
        <div class="table-responsive">
            <table class="table table-sm align-middle">
                <thead>
                    <tr>
                        <th>{{ __('POS') }}</th>
                        <th>{{ __('Date') }}</th>
                        <th>{{ __('Table') }}</th>
                        <th>{{ __('Waiter') }}</th>
                        <th>{{ __('Invoice') }}</th>
                        <th class="text-end">{{ __('Credit') }}</th>
                        <th class="text-end">{{ __('Still due') }}</th>
                        <th style="min-width: 320px;">{{ __('Assign to client') }}</th>
                    </tr>
                </thead>
                <tbody>
                    @forelse ($rows as $row)
                        @php($pos = $row->pos)
                        <tr>
                            <td><a href="{{ route('pos.show', \Crypt::encrypt($pos->id)) }}" target="_blank">{{ Auth::user()->posNumberFormat($pos->pos_id) }}</a></td>
                            <td>{{ Auth::user()->dateFormat($pos->pos_date) }}</td>
                            <td>{{ $pos->table->name ?? '—' }}</td>
                            <td>{{ $pos->posUser->name ?? '—' }}</td>
                            <td>
                                @if ($pos->invoice)
                                    <a href="{{ route('invoice.show', \Crypt::encrypt($pos->invoice->id)) }}" target="_blank">{{ $pos->invoice->ref_number ?: Auth::user()->invoiceNumberFormat($pos->invoice->invoice_id) }}</a>
                                @else
                                    —
                                @endif
                            </td>
                            <td class="text-end">{{ Auth::user()->priceFormat($row->credit) }}</td>
                            <td class="text-end">{{ Auth::user()->priceFormat($row->due) }}</td>
                            <td>
                                {{ Form::open(['route' => ['walk-in-credits.assign', $pos->id], 'method' => 'POST', 'class' => 'd-flex gap-1']) }}
                                    {{ Form::select('customer_id', $customers, null, ['class' => 'form-control form-control-sm', 'required' => 'required', 'placeholder' => __('Select customer')]) }}
                                    <button type="submit" class="btn btn-sm btn-primary text-nowrap">{{ __('Assign') }}</button>
                                {{ Form::close() }}
                            </td>
                        </tr>
                    @empty
                        <tr><td colspan="8" class="text-center text-muted">{{ __('No walk-in credit sales.') }}</td></tr>
                    @endforelse
                </tbody>
                @if ($rows->count())
                    <tfoot>
                        <tr class="fw-bold">
                            <td colspan="5">{{ __('Total') }} ({{ $rows->count() }})</td>
                            <td class="text-end">{{ Auth::user()->priceFormat($rows->sum('credit')) }}</td>
                            <td class="text-end">{{ Auth::user()->priceFormat($totalDue) }}</td>
                            <td></td>
                        </tr>
                    </tfoot>
                @endif
            </table>
        </div>
    </div></div></div></div>
@endsection