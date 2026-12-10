<script src="{{ asset('js/jquery.min.js') }} "></script>
@php
    $paperFormat = strtoupper((string) ((isset($paperSize) ? $paperSize : ($settings['invoice_layout_size'] ?? 'a4')) === 'a5' ? 'a5' : 'a4'));
@endphp
@if (request()->boolean('print'))
    {{-- Print: straight to the printer on one page, no download (before, printing meant downloading a PDF first). --}}
    <style>
        @media print {
            html, body { margin: 0 !important; padding: 0 !important; background: #fff !important; }
            #boxes { box-shadow: none !important; margin: 0 auto !important; }
            .no-print { display: none !important; }
        }
    </style>
    <script>
        // Print exactly like the preview. Layouts that are paper-width with
        // their own inner margins (Mozambique standard: 210mm + 16mm padding)
        // get no extra page margin — a 6mm margin made the browser shrink the
        // whole page and doubled the margins. Only content taller than the
        // paper is scaled down, measured without the layout's forced
        // full-page min-height.
        $(window).on('load', function () {
            var paperW = {{ $paperFormat === 'A5' ? 148 : 210 }}, paperH = {{ $paperFormat === 'A5' ? 210 : 297 }};
            var mmToPx = 96 / 25.4;
            var box = document.getElementById('boxes');
            var pageMargin = 6;
            if (box) {
                var cs = window.getComputedStyle(box);
                if (parseFloat(cs.paddingLeft) >= 8 * mmToPx && box.offsetWidth >= (paperW - 2) * mmToPx) {
                    pageMargin = 0;
                }
            }
            var st = document.createElement('style');
            st.textContent = '@page { size: {{ $paperFormat }} portrait; margin: ' + pageMargin + 'mm; }';
            document.head.appendChild(st);

            if (box) {
                var oldMin = box.style.minHeight;
                box.style.minHeight = '0';
                var contentH = box.scrollHeight, contentW = box.scrollWidth;
                box.style.minHeight = oldMin;
                var availH = (paperH - 2 * pageMargin) * mmToPx - 2;
                var availW = (paperW - 2 * pageMargin) * mmToPx;
                var scale = Math.min(1, availH / contentH, availW / contentW);
                if (scale < 1) {
                    box.style.zoom = scale;
                    box.style.minHeight = '0';
                }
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
