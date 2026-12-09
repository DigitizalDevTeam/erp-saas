<!DOCTYPE html>
<html lang="{{ app()->getLocale() }}">
<head>
    <meta charset="utf-8">
    <title>{{ __('Customer statement') }} — {{ $customer->name }}</title>
    <link rel="stylesheet" href="{{ asset('assets/css/style.css') }}">
    @include('customer_statement._style')
    <style>
        body { background: #fff; padding: 24px; font-family: Arial, Helvetica, sans-serif; }
        .doc-head { display: flex; justify-content: space-between; border-bottom: 2px solid #1f3a5f; padding-bottom: 10px; margin-bottom: 16px; }
        .doc-head h2 { margin: 0; color: #1f3a5f; font-size: 20px; }
        .noprint { text-align: center; margin-bottom: 14px; }
        @media print { .noprint { display: none; } }
    </style>
</head>
<body>
<div class="noprint"><button onclick="window.print()" class="btn btn-primary">{{ __('Print') }}</button></div>
<div class="doc-head">
    <div><h2>{{ $settings['company_name'] ?? '' }}</h2><div class="small text-muted">{{ $settings['company_address'] ?? '' }} {{ $settings['company_city'] ?? '' }}</div></div>
    <div class="text-end"><h2>{{ mb_strtoupper(__('Customer statement')) }}</h2><div class="small text-muted">{{ \Auth::user()->dateFormat(date('Y-m-d')) }}</div></div>
</div>
@include('customer_statement._body')
</body>
</html>
