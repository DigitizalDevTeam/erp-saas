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
                var availH = (paperH - 2 * pageMargin) * mmToPx - 2;
                var availW = (paperW - 2 * pageMargin) * mmToPx;
                var measure = function () {
                    var oldMin = box.style.minHeight;
                    box.style.minHeight = '0';
                    var size = {h: box.scrollHeight, w: box.scrollWidth};
                    box.style.minHeight = oldMin;
                    return size;
                };
                var content = measure();
                // Too tall for one page: use the layout's tighter spacing
                // (fit-compact) so the page stays full width instead of
                // shrinking into a small block with wide white borders.
                if (content.h > availH) {
                    document.body.classList.add('fit-compact');
                    content = measure();
                }
                var scale = Math.min(1, availH / content.h, availW / content.w);
                // A small overflow is scaled onto one page; a long document
                // prints across pages at full size rather than tiny.
                if (scale < 1 && scale >= 0.85) {
                    box.style.zoom = scale;
                    box.style.minHeight = '0';
                } else if (scale < 0.85) {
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

        // Download = one page, like the print. The layout's forced
        // full-page height and outer margin pushed the footer onto a
        // second page, and long values (e.g. an email address) drew over
        // themselves because the PDF renderer does not support
        // overflow-wrap:anywhere.
        var fix = document.createElement('style');
        fix.textContent = '#boxes{min-height:0!important;margin:0 auto!important;box-shadow:none!important}'
            + '#boxes .line span:last-child,#boxes .detail{overflow-wrap:break-word!important;word-wrap:break-word!important;word-break:normal!important}';
        document.head.appendChild(fix);

        // Same page fitting as the print: tighter spacing when the document
        // is taller than the paper, so it fills the page width.
        var mmToPx = 96 / 25.4;
        var paperH = (paperFormat === 'A5' ? 210 : 297) * mmToPx;
        var paperW = (paperFormat === 'A5' ? 148 : 210) * mmToPx;
        if (element.scrollHeight > paperH) {
            document.body.classList.add('fit-compact');
        }
        var fitScale = Math.min(paperH / element.scrollHeight, paperW / element.scrollWidth);
        if (fitScale < 0.85) {
            // Long document: normal pages at full size, rows kept whole.
            html2pdf().set({
                margin: [6, 0, 6, 0],
                filename: '{{$invoice->displayNumber()}}',
                image: {type: 'jpeg', quality: 0.98},
                html2canvas: {scale: 3, dpi: 96, letterRendering: true, useCORS: true},
                jsPDF: {unit: 'mm', format: paperFormat, orientation: 'portrait'},
                pagebreak: {mode: ['css', 'legacy'], avoid: ['tr', '.top', '.info-grid', '.summary', '.payment', '.banks', '.bottom']}
            }).from(element).save().then(closeScript);
            return;
        }

        var opt = {
            margin: [0, 0, 0, 0],
            filename: '{{$invoice->displayNumber()}}',
            image: {type: 'jpeg', quality: 0.98},
            html2canvas: {scale: 3, dpi: 96, letterRendering: true, useCORS: true},
            jsPDF: {unit: 'mm', format: paperFormat, orientation: 'portrait'},
            pagebreak: {mode: []}
        };

        var canvas = null;
        var worker = html2pdf().set(opt).from(element);
        worker.toCanvas().get('canvas').then(function (c) { canvas = c; })
            .toPdf().get('pdf').then(function (pdf) {
                // Replace the split pages with the whole document scaled
                // onto a single page, centred horizontally.
                // The bundled jsPDF is 1.x: page count and size live on pdf.internal.
                var pages = pdf.getNumberOfPages ? pdf.getNumberOfPages() : pdf.internal.getNumberOfPages();
                pdf.addPage(paperFormat.toLowerCase(), 'portrait');
                var size = pdf.internal.pageSize;
                var pw = size.getWidth ? size.getWidth() : size.width;
                var ph = size.getHeight ? size.getHeight() : size.height;
                var ratio = Math.min(pw / canvas.width, ph / canvas.height);
                var w = canvas.width * ratio, h = canvas.height * ratio;
                pdf.addImage(canvas.toDataURL('image/jpeg', 0.98), 'JPEG', (pw - w) / 2, 0, w, h);
                for (var i = pages; i >= 1; i--) {
                    pdf.deletePage(i);
                }
            })
            .save().then(closeScript);
    });

</script>
@endif
