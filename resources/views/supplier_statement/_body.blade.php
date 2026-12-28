{{-- Supplier statement body, shared by the page and its print version. Balance = what we owe the supplier. --}}
<div class="cs-head">
    <div>
        <h4 class="mb-1">{{ $vendor->name }}</h4>
        @php($nuit = $vendor->nuit ?: $vendor->tax_number)
        @if (!empty($nuit))<div class="text-muted small">{{ __('NUIT') }}: {{ $nuit }}</div>@endif
        @if (!empty($vendor->billing_address))<div class="text-muted small">{{ $vendor->billing_address }}</div>@endif
    </div>
    <div class="text-end">
        <div class="text-muted small">{{ __('Period') }}</div>
        <strong>{{ \Auth::user()->dateFormat($from) }} — {{ \Auth::user()->dateFormat($to) }}</strong>
    </div>
</div>

<div class="cs-cards">
    <div><span>{{ __('Opening balance') }}</span><strong>{{ \Auth::user()->priceFormat($opening) }}</strong></div>
    <div><span>{{ __('Billed') }}</span><strong>{{ \Auth::user()->priceFormat($totals['billed']) }}</strong></div>
    <div><span>{{ __('Paid / credited') }}</span><strong>{{ \Auth::user()->priceFormat($totals['paid']) }}</strong></div>
    <div class="{{ $closing > 0.004 ? 'owed' : '' }}"><span>{{ __('Balance owed') }}</span><strong>{{ \Auth::user()->priceFormat($closing) }}</strong></div>
</div>

<h5 class="cs-title">{{ __('Statement') }}</h5>
<table class="table cs-table">
    <thead>
    <tr>
        <th>{{ __('Date') }}</th><th>{{ __('Document') }}</th><th>{{ __('Details') }}</th>
        <th class="text-end">{{ __('Billed') }}</th><th class="text-end">{{ __('Paid / credited') }}</th><th class="text-end">{{ __('Balance') }}</th>
    </tr>
    </thead>
    <tbody>
    <tr class="cs-muted"><td>{{ \Auth::user()->dateFormat($from) }}</td><td colspan="4">{{ __('Opening balance') }}</td><td class="text-end">{{ \Auth::user()->priceFormat($opening) }}</td></tr>
    @forelse ($lines as $l)
        <tr>
            <td>{{ \Auth::user()->dateFormat($l['date']) }}</td>
            <td>
                @if ($l['type'] === 'bill')<span class="badge bg-primary">{{ __('Bill') }}</span>
                @elseif ($l['type'] === 'payment')<span class="badge bg-success">{{ __('Payment') }}</span>
                @elseif ($l['type'] === 'credit_note')<span class="badge bg-info">{{ __('Credit Note') }}</span>
                @else<span class="badge bg-warning text-dark">{{ __('Debit Note') }}</span>@endif
                {{ $l['number'] }}
            </td>
            <td>{{ $l['detail'] }}</td>
            <td class="text-end">{{ $l['billed'] > 0 ? \Auth::user()->priceFormat($l['billed']) : '' }}</td>
            <td class="text-end">{{ $l['paid'] > 0 ? \Auth::user()->priceFormat($l['paid']) : '' }}</td>
            <td class="text-end">{{ \Auth::user()->priceFormat($l['balance']) }}</td>
        </tr>
    @empty
        <tr><td colspan="6" class="text-center text-muted">{{ __('No movements in this period.') }}</td></tr>
    @endforelse
    </tbody>
    <tfoot>
    <tr><th colspan="3">{{ __('Balance owed') }}</th>
        <th class="text-end">{{ \Auth::user()->priceFormat($totals['billed']) }}</th>
        <th class="text-end">{{ \Auth::user()->priceFormat($totals['paid']) }}</th>
        <th class="text-end">{{ \Auth::user()->priceFormat($closing) }}</th></tr>
    </tfoot>
</table>

<h5 class="cs-title">{{ __('Bills and payments') }}</h5>
<table class="table cs-table">
    <thead>
    <tr><th>{{ __('Bill') }}</th><th>{{ __('Date') }}</th><th>{{ __('Due Date') }}</th><th class="text-end">{{ __('Total') }}</th>
        <th>{{ __('Payments') }}</th><th class="text-end">{{ __('Balance') }}</th>@if (empty($print))<th></th>@endif</tr>
    </thead>
    <tbody>
    @forelse ($bills as $b)
        <tr>
            <td>@if (empty($print))<a href="{{ route('bill.show', \Crypt::encrypt($b['id'])) }}">{{ $b['number'] }}</a>@else{{ $b['number'] }}@endif</td>
            <td>{{ \Auth::user()->dateFormat($b['date']) }}</td>
            <td>{{ \Auth::user()->dateFormat($b['due']) }}</td>
            <td class="text-end">{{ \Auth::user()->priceFormat($b['total']) }}</td>
            <td>
                @forelse ($b['payments'] as $p)
                    <div class="small">#{{ $p['id'] }} · {{ \Auth::user()->dateFormat($p['date']) }} · {{ \Auth::user()->priceFormat($p['amount']) }}</div>
                @empty
                    <span class="text-muted small">—</span>
                @endforelse
            </td>
            <td class="text-end {{ $b['balance'] > 0.004 ? 'text-danger fw-bold' : 'text-success' }}">{{ \Auth::user()->priceFormat($b['balance']) }}</td>
            @if (empty($print))
                <td class="text-end">
                    {{-- Client point 8d: pay the supplier from the statement (same form as on the bill). --}}
                    @if ($b['balance'] > 0.004 && $b['status'] !== 0)
                        @can('create payment bill')
                            <a href="#" data-url="{{ route('bill.payments', $b['id']) }}" data-ajax-popup="true" data-title="{{ __('Add Payment') }}" class="btn btn-sm btn-success text-nowrap"><i class="ti ti-report-money"></i> {{ __('Pay') }}</a>
                        @endcan
                    @endif
                </td>
            @endif
        </tr>
    @empty
        <tr><td colspan="7" class="text-center text-muted">{{ __('No bills in this period.') }}</td></tr>
    @endforelse
    </tbody>
</table>