<script src="{{ asset('js/jquery.min.js') }} "></script>
@php
    $paperFormat = strtoupper((string) ((isset($paperSize) ? $paperSize : ($settings['invoice_layout_size'] ?? 'a4')) === 'a5' ? 'a5' : 'a4'));
@endphp
@if (request()->boolean('print'))
    {{-- Print: straight to the printer on one page, no download (before, printing meant downloading a PDF first). --}}
    <style>
        @page { size: {{ $paperFormat }}; margin: 6mm; }
        @media print {
            html, body { margin: 0 !important; padding: 0 !important; background: #fff !important; }
            #boxes { box-shadow: none !important; margin: 0 auto !important; }
            .no-print { display: none !important; }
        }
    </style>
    <script>
        // Shrink the invoice to fit one page when it is taller than the paper (it used to spill onto a second page).
        $(window).on('load', function () {
            var box = document.getElementById('boxes');
            if (box) {
                var pageHeightPx = ({{ $paperFormat === 'A5' ? 210 : 297 }} - 12) * 96 / 25.4;
                var pageWidthPx = ({{ $paperFormat === 'A5' ? 148 : 210 }} - 12) * 96 / 25.4;
                var scale = Math.min(1, pageHeightPx / box.scrollHeight, pageWidthPx / box.scrollWidth);
                if (scale < 1) { box.style.zoom = scale; }
            }
            setTimeout(function () { window.print(); }, 300);
        });
    </script>
@else
<script type="text/javascript" src="{{ asset('js/html2pdf.bundle.min.js') }}"></script>
<script>
    function closeScript() {
        setTimeout(function () {
            window.open(window.location, '_self').close();
        }, 1000);
    }

    $(window).on('load', function () {
        var element = document.getElementById('boxes');
        var paperFormat = @json($paperFormat);
        var opt = {
            margin: [0, 0, 0, 0],
            filename: '{{$invoice->displayNumber()}}',
            image: {type: 'jpeg', quality: 1},
            html2canvas: {scale: 4, dpi: 72, letterRendering: true},
            jsPDF: {unit: 'in', format: paperFormat, orientation: 'portrait'},
            pagebreak: {mode: ['avoid-all', 'css']}
        };
        html2pdf().set(opt).from(element).save().then(closeScript);
    });

</script>
@endif
