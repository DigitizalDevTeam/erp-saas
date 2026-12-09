<!DOCTYPE html>
<html lang="{{ app()->getLocale() }}">
<head>
    <meta charset="utf-8">
    <title>{{ __('Receipt') }} {{ $receipt['number'] }}</title>
    <style>
        body { font-family: Arial, Helvetica, sans-serif; color: #222; margin: 0; background: #f2f4f7; }
        .page { max-width: 760px; margin: 24px auto; background: #fff; padding: 36px 40px; box-shadow: 0 2px 12px rgba(0,0,0,.08); }
        .head { display: flex; justify-content: space-between; align-items: flex-start; border-bottom: 2px solid #1f3a5f; padding-bottom: 14px; }
        .company h2 { margin: 0 0 4px; font-size: 20px; color: #1f3a5f; }
        .company div { font-size: 12px; color: #555; line-height: 1.5; }
        .title { text-align: right; }
        .title h1 { margin: 0; font-size: 26px; letter-spacing: 2px; color: #1f3a5f; }
        .title .no { font-size: 15px; font-weight: bold; margin-top: 4px; }
        .voided { color: #c62828; font-weight: bold; font-size: 14px; margin-top: 6px; }
        table.kv { width: 100%; border-collapse: collapse; margin-top: 22px; font-size: 14px; }
        table.kv td { padding: 8px 6px; border-bottom: 1px solid #e6e8eb; vertical-align: top; }
        table.kv td.k { width: 34%; color: #666; }
        .amount { margin-top: 24px; background: #f5f8fc; border: 1px solid #d9e3f0; padding: 16px 18px; display: flex; justify-content: space-between; align-items: center; }
        .amount .label { color: #555; font-size: 14px; }
        .amount .value { font-size: 26px; font-weight: bold; color: #1f3a5f; }
        .sign { display: flex; justify-content: space-between; margin-top: 64px; font-size: 13px; color: #555; }
        .sign div { width: 42%; border-top: 1px solid #999; padding-top: 6px; text-align: center; }
        .foot { margin-top: 28px; font-size: 11px; color: #888; text-align: center; }
        .actions { text-align: center; margin: 16px 0 0; }
        .actions button { background: #1f3a5f; color: #fff; border: 0; padding: 9px 22px; font-size: 14px; border-radius: 4px; cursor: pointer; }
        @media print { body { background: #fff; } .page { box-shadow: none; margin: 0; } .actions { display: none; } }
    </style>
</head>
<body>
<div class="actions"><button onclick="window.print()">{{ __('Print') }}</button></div>
<div class="page">
    <div class="head">
        <div class="company">
            <h2>{{ $settings['company_name'] ?? '' }}</h2>
            <div>
                {{ $settings['company_address'] ?? '' }} {{ $settings['company_city'] ?? '' }}<br>
                @if (!empty($settings['company_telephone'])){{ __('Phone') }}: {{ $settings['company_telephone'] }}<br>@endif
                @if (!empty($settings['company_email'])){{ $settings['company_email'] }}<br>@endif
                @if (!empty($settings['vat_number'])){{ __('NUIT') }}: {{ $settings['vat_number'] }}@endif
            </div>
        </div>
        <div class="title">
            <h1>{{ mb_strtoupper(__('Receipt')) }}</h1>
            <div class="no">{{ $receipt['number'] }}</div>
            <div>{{ \Auth::user()->dateFormat($receipt['date']) }}</div>
            @if ($receipt['voided'])<div class="voided">{{ mb_strtoupper(__('Voided')) }}</div>@endif
        </div>
    </div>

    <table class="kv">
        <tr><td class="k">{{ __('Received from') }}</td><td><strong>{{ $receipt['customer'] }}</strong>
            @if ($customer && !empty($customer->tax_number))<br><span style="color:#666">{{ __('NUIT') }}: {{ $customer->tax_number }}</span>@endif</td></tr>
        <tr><td class="k">{{ __('For invoice') }}</td><td>{{ $receipt['invoice_number'] }}@if ($invoice) — {{ __('Issue Date') }} {{ \Auth::user()->dateFormat($invoice->issue_date) }}@endif</td></tr>
        <tr><td class="k">{{ __('Account') }}</td><td>{{ $receipt['account'] }}</td></tr>
        @if (!empty($receipt['reference']))<tr><td class="k">{{ __('Reference') }}</td><td>{{ $receipt['reference'] }}</td></tr>@endif
        @if ($invoice)
            <tr><td class="k">{{ __('Invoice total') }}</td><td>{{ \Auth::user()->priceFormat($invoice->getTotal()) }}</td></tr>
            <tr><td class="k">{{ __('Balance due after this receipt') }}</td><td>{{ \Auth::user()->priceFormat(max(0, $invoiceDue)) }}</td></tr>
        @endif
    </table>

    <div class="amount">
        <span class="label">{{ __('Amount received') }}</span>
        <span class="value">{{ \Auth::user()->priceFormat($receipt['amount']) }}</span>
    </div>

    <div class="sign">
        <div>{{ __('Received by') }}</div>
        <div>{{ __('Customer signature') }}</div>
    </div>

    <div class="foot">{{ __('Receipt') }} {{ $receipt['number'] }} · {{ $settings['company_name'] ?? '' }}</div>
</div>
</body>
</html>
