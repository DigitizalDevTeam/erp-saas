<!DOCTYPE html>
<html lang="en">
<head>
<meta charset="utf-8">
<title>{{ __('Shift Report') }} #{{ $pos_shift->id }}</title>
@include('report.partials.pos_shift_a4_styles')
<style>
    body { margin: 0; }
    .shift-a4-page { padding: 0; }
    .noprint { display: none !important; }
    @page { size: A4; margin: 12mm; }
</style>
</head>
<body>
@include('pos_shift.partials.shift_report_a4_content')
</body>
</html>
