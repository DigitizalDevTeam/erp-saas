{{-- Customer statement body, shared by the page and its print version. --}}
<div class="cs-head">
    <div>
        <h4 class="mb-1">{{ $customer->name }}</h4>
        @if (!empty($customer->tax_number))<div class="text-muted small">{{ __('NUIT') }}: {{ $customer->tax_number }}</div>@endif
        @if (!empty($customer->billing_address))<div class="text-muted small">{{ $customer->billing_address }}</div>@endif
    </div>
    <div class="text-end">
        <div class="text-muted small">{{ __('Period') }}</div>
        <strong>{{ \Auth::user()->dateFormat($from) }} — {{ \Auth::user()->dateFormat($to) }}</strong>
    </div>
</div>

<div class="cs-cards">
    <div><span>{{ __('Opening balance') }}</span><strong>{{ \Auth::user()->priceFormat($opening) }}</strong></div>
    <div><span>{{ __('Invoiced') }}</span><strong>{{ \Auth::user()->priceFormat($totals['debit']) }}</strong></div>
    <div><span>{{ __('Received / credited') }}</span><strong>{{ \Auth::user()->priceFormat($totals['credit']) }}</strong></div>
    <div class="{{ $closing > 0.004 ? 'owed' : '' }}"><span>{{ __('Balance due') }}</span><strong>{{ \Auth::user()->priceFormat($closing) }}</strong></div>
</div>

<h5 class="cs-title">{{ __('Statement') }}</h5>
<table class="table cs-table">
    <thead>
    <tr>
        <th>{{ __('Date') }}</th><th>{{ __('Document') }}</th><th>{{ __('Details') }}</th>
        <th class="text-end">{{ __('Debit') }}</th><th class="text-end">{{ __('Credit') }}</th><th class="text-end">{{ __('Balance') }}</th>
    </tr>
    </thead>
    <tbody>
    <tr class="cs-muted"><td>{{ \Auth::user()->dateFormat($from) }}</td><td colspan="4">{{ __('Opening balance') }}</td><td class="text-end">{{ \Auth::user()->priceFormat($opening) }}</td></tr>
    @forelse ($lines as $l)
        <tr>
            <td>{{ \Auth::user()->dateFormat($l['date']) }}</td>
            <td>
                @if ($l['type'] === 'invoice')<span class="badge bg-primary">{{ __('Invoice') }}</span>
                @elseif ($l['type'] === 'receipt')<span class="badge bg-success">{{ __('Receipt') }}</span>
                @elseif ($l['type'] === 'credit_note')<span class="badge bg-info">{{ __('Credit Note') }}</span>
                @else<span class="badge bg-warning text-dark">{{ __('Debit Note') }}</span>@endif
                @if ($l['type'] === 'invoice' && !empty($l['invoice_id']))
                    <a href="{{ route('invoice.show', \Crypt::encrypt($l['invoice_id'])) }}" target="_blank" class="text-primary fw-semibold">{{ $l['number'] }}</a>
                @else
                    {{ $l['number'] }}
                @endif
            </td>
            <td>{{ $l['detail'] }}</td>
            <td class="text-end">{{ $l['debit'] > 0 ? \Auth::user()->priceFormat($l['debit']) : '' }}</td>
            <td class="text-end">{{ $l['credit'] > 0 ? \Auth::user()->priceFormat($l['credit']) : '' }}</td>
            <td class="text-end">{{ \Auth::user()->priceFormat($l['balance']) }}</td>
        </tr>
    @empty
        <tr><td colspan="6" class="text-center text-muted">{{ __('No movements in this period.') }}</td></tr>
    @endforelse
    </tbody>
    <tfoot>
    <tr><th colspan="3">{{ __('Balance due') }}</th>
        <th class="text-end">{{ \Auth::user()->priceFormat($totals['debit']) }}</th>
        <th class="text-end">{{ \Auth::user()->priceFormat($totals['credit']) }}</th>
        <th class="text-end">{{ \Auth::user()->priceFormat($closing) }}</th></tr>
    </tfoot>
</table>

<h5 class="cs-title">{{ __('Invoices and receipts') }}</h5>
<table class="table cs-table">
    <thead>
    <tr><th>{{ __('Invoice') }}</th><th>{{ __('Date') }}</th><th>{{ __('Due Date') }}</th><th class="text-end">{{ __('Total') }}</th>
        <th>{{ __('Receipts') }}</th><th class="text-end">{{ __('Balance') }}</th>@if (empty($print))<th></th>@endif</tr>
    </thead>
    <tbody>
    @forelse ($invoices as $inv)
        <tr>
            <td><a href="{{ route('invoice.show', \Crypt::encrypt($inv['id'])) }}" target="_blank" class="text-primary fw-semibold">{{ $inv['number'] }}</a></td>
            <td>{{ \Auth::user()->dateFormat($inv['date']) }}</td>
            <td>{{ \Auth::user()->dateFormat($inv['due']) }}</td>
            <td class="text-end">{{ \Auth::user()->priceFormat($inv['total']) }}</td>
            <td>
                @forelse ($inv['receipts'] as $r)
                    <div class="small">{{ $r['number'] }} · {{ \Auth::user()->dateFormat($r['date']) }} · {{ \Auth::user()->priceFormat($r['amount']) }}</div>
                @empty
                    <span class="text-muted small">—</span>
                @endforelse
                @if ($inv['credited'] != 0)<div class="small text-info">{{ __('Credit Note') }}: {{ \Auth::user()->priceFormat($inv['credited']) }}</div>@endif
            </td>
            <td class="text-end {{ $inv['balance'] > 0.004 ? 'text-danger fw-bold' : 'text-success' }}">{{ \Auth::user()->priceFormat($inv['balance']) }}</td>
            @if (empty($print))
                <td class="text-end">
                    {{-- Client point 8d: receive a payment from the statement (same form as on the invoice). --}}
                    @if ($inv['balance'] > 0.004 && in_array($inv['status'] ?? 0, [1, 2, 3], true))
                        @can('create payment invoice')
                            <a href="#" data-url="{{ route('invoice.payments', $inv['id']) }}" data-ajax-popup="true" data-title="{{ __('Add Payment') }}" class="btn btn-sm btn-success text-nowrap"><i class="ti ti-report-money"></i> {{ __('Receive payment') }}</a>
                        @endcan
                    @endif
                </td>
            @endif
        </tr>
    @empty
        <tr><td colspan="6" class="text-center text-muted">{{ __('No invoices in this period.') }}</td></tr>
    @endforelse
    </tbody>
</table>
