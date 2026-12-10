@extends('layouts.admin')
@section('page-title')
    {{ __('Settings') }}
@endsection
@section('breadcrumb')
    <li class="breadcrumb-item"><a href="{{ route('dashboard') }}">{{ __('Dashboard') }}</a></li>
    <li class="breadcrumb-item">{{ __('Print-Settings') }}</li>
@endsection
@php
    $logo = \App\Models\Utility::get_file('uploads/logo');
    $company_logo = Utility::getValByName('company_logo');
    $company_favicon = Utility::getValByName('company_favicon');
    $lang = Utility::getValByName('default_language');
    $templateCatalog = Utility::templateData();
    $templateSizes = $templateCatalog['template_sizes'] ?? [];
@endphp
@push('script-page')
    <style>
        /* Template preview: the whole page, scaled to the panel width, centred on grey. */
        .print-preview { display: flex; }
        .print-preview .print-preview-frame {
            display: block; width: 100%; min-height: 520px; height: 75vh;
            background: #e9eceb; border: 1px solid #dfe3e1; border-radius: 8px;
        }
        @media (max-width: 767.98px) {
            .print-preview { margin-top: 1rem; }
            .print-preview .print-preview-frame { height: 70vh; }
        }
    </style>
    <script>
        var scrollSpy = new bootstrap.ScrollSpy(document.body, {
            target: '#useradd-sidenav',
            offset: 300
        })

        // Scale the previewed page to the frame width so the whole document is
        // visible (it showed only the top of an A4 page, cut on the right).
        function fitPrintPreview(frame) {
            try {
                var doc = frame.contentDocument;
                if (!doc || !doc.body || frame.clientWidth === 0) {
                    return;
                }
                var root = doc.documentElement;
                root.style.zoom = '';
                doc.body.style.zoom = '';
                doc.body.style.margin = '0';
                doc.body.style.background = 'transparent';
                root.style.background = 'transparent';
                var page = doc.getElementById('boxes') || doc.querySelector('.page, .invoice, .container') || doc.body;
                page.style.marginLeft = 'auto';
                page.style.marginRight = 'auto';
                var pageWidth = Math.max(page.scrollWidth, page.offsetWidth, 1);
                var available = frame.clientWidth - 32;
                var scale = Math.min(1, available / pageWidth);
                doc.body.style.padding = '16px 0';
                doc.body.style.zoom = scale;
            } catch (e) {
                // Cross-origin or not loaded yet: leave the preview as it is.
            }
        }

        function fitAllPrintPreviews() {
            document.querySelectorAll('.print-preview-frame').forEach(fitPrintPreview);
        }

        document.querySelectorAll('.print-preview-frame').forEach(function (frame) {
            frame.addEventListener('load', function () { fitPrintPreview(frame); });
        });
        // Hidden tabs have no width until shown: fit when a tab opens, and on resize.
        document.querySelectorAll('#pills-tab a[data-bs-toggle="pill"]').forEach(function (tab) {
            tab.addEventListener('shown.bs.tab', fitAllPrintPreviews);
        });
        var printPreviewResizeTimer = null;
        window.addEventListener('resize', function () {
            clearTimeout(printPreviewResizeTimer);
            printPreviewResizeTimer = setTimeout(fitAllPrintPreviews, 150);
        });

        function filterPrintTemplates(prefix, previewUrl) {
            var size = ($("select[name='" + prefix + "_layout_size']").val() || 'a4').toLowerCase();
            var $select = $("select[name='" + prefix + "_template']");
            var current = $select.val();
            var firstVisible = null;
            var currentStillValid = false;

            $select.find('option').each(function() {
                var optSize = ($(this).data('size') || 'a4').toString().toLowerCase();
                var match = optSize === size;
                $(this).prop('disabled', !match).toggle(match);
                if (match) {
                    if (!firstVisible) {
                        firstVisible = $(this).val();
                    }
                    if ($(this).val() === current) {
                        currentStillValid = true;
                    }
                }
            });

            if (!currentStillValid && firstVisible) {
                $select.val(firstVisible);
            }

            if ($select.hasClass('select2-hidden-accessible')) {
                $select.trigger('change.select2');
            }

            refreshPrintPreview(prefix, previewUrl);
        }

        function refreshPrintPreview(prefix, previewUrl) {
            var template = $("select[name='" + prefix + "_template']").val();
            var color = $("input[name='" + prefix + "_color']:checked").val() || 'ffffff';
            if (!template) {
                return;
            }
            $('#' + prefix + '_frame').attr('src', previewUrl + '/' + template + '/' + color);
        }

        $(function() {
            filterPrintTemplates('proposal', '{{ url('/proposal/preview') }}');
            filterPrintTemplates('invoice', '{{ url('/invoices/preview') }}');
            filterPrintTemplates('bill', '{{ url('/bill/preview') }}');
        });

        $(document).on("change", "select[name='proposal_layout_size']", function() {
            filterPrintTemplates('proposal', '{{ url('/proposal/preview') }}');
        });
        $(document).on("change", "select[name='invoice_layout_size']", function() {
            filterPrintTemplates('invoice', '{{ url('/invoices/preview') }}');
        });
        $(document).on("change", "select[name='bill_layout_size']", function() {
            filterPrintTemplates('bill', '{{ url('/bill/preview') }}');
        });

        $(document).on("change", "select[name='invoice_template'], input[name='invoice_color']", function() {
            refreshPrintPreview('invoice', '{{ url('/invoices/preview') }}');
        });

        $(document).on("change", "select[name='proposal_template'], input[name='proposal_color']", function() {
            refreshPrintPreview('proposal', '{{ url('/proposal/preview') }}');
        });

        $(document).on("change", "select[name='bill_template'], input[name='bill_color']", function() {
            refreshPrintPreview('bill', '{{ url('/bill/preview') }}');
        });

        document.getElementById('proposal_logo').onchange = function() {
            var src = URL.createObjectURL(this.files[0])
            document.getElementById('proposal_image').src = src
        }
        document.getElementById('invoice_logo').onchange = function() {
            var src = URL.createObjectURL(this.files[0])
            document.getElementById('invoice_image').src = src
        }
        document.getElementById('bill_logo').onchange = function() {
            var src = URL.createObjectURL(this.files[0])
            document.getElementById('bill_image').src = src
        }
    </script>
@endpush
@section('content')
    <div class="col-sm-12 mt-4">
        <div class="card">
            <div class="card-body">

                <ul class="nav nav-pills mb-3" id="pills-tab" role="tablist">
                    <li class="nav-item">
                        <a class="nav-link active" id="pills-proposal-tab" data-bs-toggle="pill" href="#pills-proposal"
                            role="tab" aria-controls="pills-proposal"
                            aria-selected="true">{{ __('Proposal Print Setting') }}</a>

                    </li>
                    <li class="nav-item">
                        <a class="nav-link" id="pills-invoice-tab" data-bs-toggle="pill" href="#pills-invoice"
                            role="tab" aria-controls="pills-invoice"
                            aria-selected="false">{{ __('Invoice Print Setting') }}</a>

                    </li>
                    <li class="nav-item">
                        <a class="nav-link" id="pills-bill-tab" data-bs-toggle="pill" href="#pills-bill" role="tab"
                            aria-controls="pills-bill" aria-selected="false">{{ __('Bill Print Setting') }}</a>

                    </li>
                </ul>



                <div class="tab-content" id="pills-tabContent">

                    <!--Proposal Print Setting-->
                    <div class="tab-pane fade show active" id="pills-proposal" role="tabpanel"
                        aria-labelledby="pills-proposal-tab">

                        <div class="bg-none">
                            <div class="row company-setting">
                                <div class="col-md-3">
                                    <div class="card-body px-0">

                                        <form id="setting-form" method="post"
                                            action="{{ route('proposal.template.setting') }}"
                                            enctype="multipart/form-data">
                                            @csrf
                                            <div class="form-group">
                                                <label for="proposal_layout_size"
                                                    class="col-form-label pt-0">{{ __('Layout Size') }}</label>
                                                <select class="form-control" name="proposal_layout_size"
                                                    id="proposal_layout_size">
                                                    @php $pls = strtolower((string) ($settings['proposal_layout_size'] ?? 'a4')); @endphp
                                                    <option value="a4" {{ $pls === 'a4' ? 'selected' : '' }}>A4</option>
                                                    <option value="a5" {{ $pls === 'a5' ? 'selected' : '' }}>A5</option>
                                                </select>
                                            </div>
                                            <div class="row">
                                                <div class="col-md-8">
                                                    <div class="form-group">
                                                        <label for="address"
                                                            class="col-form-label pt-0">{{ __('Proposal Template') }}</label>
                                                        <select class="form-control select2" name="proposal_template">
                                                            @foreach ($templateCatalog['templates'] as $key => $template)
                                                                <option value="{{ $key }}"
                                                                    data-size="{{ $templateSizes[$key] ?? 'a4' }}"
                                                                    {{ isset($settings['proposal_template']) && $settings['proposal_template'] == $key ? 'selected' : '' }}>
                                                                    {{ $template }}</option>
                                                            @endforeach
                                                        </select>
                                                    </div>
                                                </div>
                                                <div class="col-md-4">
                                                    <div class="form-group">
                                                        <label for="address"
                                                            class="col-form-label pt-0">{{ __('QR Display?') }}</label>
                                                        <div class="d-flex align-items-center">
                                                            <div class="form-check form-switch custom-switch-v1 mt-2">
                                                                <input type="hidden" name="qr_display" value="off">
                                                                <input type="checkbox"
                                                                    class="form-check-input input-primary"
                                                                    id="customswitchv1-1 qr_display" name="qr_display"
                                                                    {{ isset($settings['qr_display']) && $settings['qr_display'] == 'on' ? 'checked="checked"' : '' }}>
                                                            </div>
                                                        </div>
                                                    </div>
                                                </div>
                                            </div>


                                            <div class="form-group">
                                                <label class="col-form-label pt-0">{{ __('Color Input') }}</label>
                                                <div class="row gutters-xs">
                                                    @foreach ($templateCatalog['colors'] as $key => $color)
                                                        <div class="col-auto">
                                                            <label class="colorinput">
                                                                <input name="proposal_color" type="radio"
                                                                    value="{{ $color }}" class="colorinput-input"
                                                                    {{ isset($settings['proposal_color']) && $settings['proposal_color'] == $color ? 'checked' : '' }}>
                                                                <span class="colorinput-color"
                                                                    style="background: #{{ $color }}"></span>
                                                            </label>
                                                        </div>
                                                    @endforeach
                                                </div>
                                            </div>
                                            <div class="form-group">
                                                <label class="col-form-label pt-0">{{ __('Proposal Logo') }}</label>
                                                <div class="choose-files">
                                                    <label for="proposal_logo">
                                                        <div class=" bg-primary proposal_logo_update"> <i
                                                                class="ti ti-upload px-1"></i>{{ __('Choose file here') }}
                                                        </div>
                                                        <input type="file" class="form-control file" name="proposal_logo"
                                                            id="proposal_logo" data-filename="proposal_logo_update">
                                                        <img id="proposal_image" class="mt-2" style="width:25%;" />
                                                    </label>
                                                </div>
                                            </div>
                                            <div class="form-group mt-2 text-end mb-0">
                                                <input type="submit" value="{{ __('Save') }}"
                                                    class="btn btn-print-invoice  btn-primary ">
                                            </div>
                                        </form>
                                    </div>
                                </div>
                                <div class="col-md-9 print-preview">
                                    @if (isset($settings['proposal_template']) && isset($settings['proposal_color']))
                                        <iframe id="proposal_frame" class="print-preview-frame" frameborder="0"
                                            src="{{ route('proposal.preview', [$settings['proposal_template'], $settings['proposal_color']]) }}"></iframe>
                                    @else
                                        <iframe id="proposal_frame" class="print-preview-frame" frameborder="0"
                                            src="{{ route('proposal.preview', ['template1', 'fffff']) }}"></iframe>
                                    @endif
                                </div>
                            </div>
                        </div>

                    </div>

                    <!--Invoice Setting-->
                    <div class="tab-pane fade" id="pills-invoice" role="tabpanel" aria-labelledby="pills-invoice-tab">

                        <div class="bg-none">
                            <div class="row company-setting">
                                <div class="col-md-3">
                                    <div class="card-body px-0">

                                        <form id="setting-form" method="post" action="{{ route('template.setting') }}"
                                            enctype="multipart/form-data">
                                            @csrf
                                            <div class="form-group">
                                                <label for="invoice_layout_size"
                                                    class="col-form-label pt-0">{{ __('Layout Size') }}</label>
                                                <select class="form-control" name="invoice_layout_size"
                                                    id="invoice_layout_size">
                                                    @php $ils = strtolower((string) ($settings['invoice_layout_size'] ?? 'a4')); @endphp
                                                    <option value="a4" {{ $ils === 'a4' ? 'selected' : '' }}>A4</option>
                                                    <option value="a5" {{ $ils === 'a5' ? 'selected' : '' }}>A5</option>
                                                </select>
                                            </div>
                                            <div class="row">
                                                <div class="col-md-8">
                                                    <div class="form-group">
                                                        <label for="address"
                                                            class="col-form-label pt-0">{{ __('Invoice Template') }}</label>
                                                        <select class="form-control select2" name="invoice_template">
                                                            @foreach ($templateCatalog['templates'] as $key => $template)
                                                                <option value="{{ $key }}"
                                                                    data-size="{{ $templateSizes[$key] ?? 'a4' }}"
                                                                    {{ isset($settings['invoice_template']) && $settings['invoice_template'] == $key ? 'selected' : '' }}>
                                                                    {{ $template }}</option>
                                                            @endforeach
                                                        </select>
                                                    </div>
                                                </div>
                                                <div class="col-md-4">
                                                    <div class="form-group">
                                                        <label for="address"
                                                            class="col-form-label pt-0">{{ __('QR Display?') }}</label>
                                                        <div class="d-flex align-items-center">
                                                            <div class="form-check form-switch custom-switch-v1 mt-2">
                                                                <input type="hidden" name="invoice_qr_display"
                                                                    value="off">
                                                                <input type="checkbox"
                                                                    class="form-check-input input-primary"
                                                                    id="customswitchv1-1 invoice_qr_display"
                                                                    name="invoice_qr_display"
                                                                    {{ isset($settings['invoice_qr_display']) && $settings['invoice_qr_display'] == 'on' ? 'checked="checked"' : '' }}>
                                                            </div>
                                                        </div>
                                                    </div>
                                                </div>
                                            </div>

                                            <div class="form-group">
                                                <label class="col-form-label pt-0">{{ __('Color Input') }}</label>
                                                <div class="row gutters-xs">
                                                    @foreach ($templateCatalog['colors'] as $key => $color)
                                                        <div class="col-auto">
                                                            <label class="colorinput">
                                                                <input name="invoice_color" type="radio"
                                                                    value="{{ $color }}" class="colorinput-input"
                                                                    {{ isset($settings['invoice_color']) && $settings['invoice_color'] == $color ? 'checked' : '' }}>
                                                                <span class="colorinput-color"
                                                                    style="background: #{{ $color }}"></span>
                                                            </label>
                                                        </div>
                                                    @endforeach
                                                </div>
                                            </div>
                                            <div class="form-group">
                                                <label class="col-form-label pt-0">{{ __('Invoice Logo') }}</label>
                                                <div class="choose-files">
                                                    <label for="invoice_logo">
                                                        <div class=" bg-primary invoice_logo_update"> <i
                                                                class="ti ti-upload px-1"></i>{{ __('Choose file here') }}
                                                        </div>
                                                        <input type="file" class="form-control file"
                                                            name="invoice_logo" id="invoice_logo"
                                                            data-filename="invoice_logo_update">
                                                        <img id="invoice_image" class="mt-2" style="width:25%;" />

                                                    </label>
                                                </div>
                                            </div>
                                            <div class="form-group mt-2 text-end mb-0">
                                                <input type="submit" value="{{ __('Save') }}"
                                                    class="btn btn-print-invoice  btn-primary ">
                                            </div>
                                        </form>
                                    </div>
                                </div>
                                <div class="col-md-9 print-preview">
                                    @if (isset($settings['invoice_template']) && isset($settings['invoice_color']))
                                        <iframe id="invoice_frame" class="print-preview-frame" frameborder="0"
                                            src="{{ route('invoice.preview', [$settings['invoice_template'], $settings['invoice_color']]) }}"></iframe>
                                    @else
                                        <iframe id="invoice_frame" class="print-preview-frame" frameborder="0"
                                            src="{{ route('invoice.preview', ['template1', 'fffff']) }}"></iframe>
                                    @endif
                                </div>
                            </div>
                        </div>


                    </div>

                    <!--Bill Setting-->
                    <div class="tab-pane fade" id="pills-bill" role="tabpanel" aria-labelledby="pills-bill-tab">

                        <div class="bg-none">
                            <div class="row company-setting">
                                <div class="col-md-3">
                                    <div class="card-body px-0">

                                        <form id="setting-form" method="post"
                                            action="{{ route('bill.template.setting') }}" enctype="multipart/form-data">
                                            @csrf
                                            <div class="form-group">
                                                <label for="bill_layout_size"
                                                    class="col-form-label pt-0">{{ __('Layout Size') }}</label>
                                                <select class="form-control" name="bill_layout_size"
                                                    id="bill_layout_size">
                                                    @php $bls = strtolower((string) ($settings['bill_layout_size'] ?? 'a4')); @endphp
                                                    <option value="a4" {{ $bls === 'a4' ? 'selected' : '' }}>A4</option>
                                                    <option value="a5" {{ $bls === 'a5' ? 'selected' : '' }}>A5</option>
                                                </select>
                                            </div>
                                            <div class="row">
                                                <div class="col-md-8">
                                                    <div class="form-group">
                                                        <label for="address"
                                                            class="form-label">{{ __('Bill Template') }}</label>
                                                        <select class="form-control" name="bill_template">
                                                            @foreach ($templateCatalog['templates'] as $key => $template)
                                                                <option value="{{ $key }}"
                                                                    data-size="{{ $templateSizes[$key] ?? 'a4' }}"
                                                                    {{ isset($settings['bill_template']) && $settings['bill_template'] == $key ? 'selected' : '' }}>
                                                                    {{ $template }}</option>
                                                            @endforeach
                                                        </select>
                                                    </div>
                                                </div>
                                                <div class="col-md-4">
                                                    <div class="form-group">
                                                        <label for="address"
                                                            class="col-form-label pt-0">{{ __('QR Display?') }}</label>
                                                        <div class="d-flex align-items-center">
                                                            <div class="form-check form-switch custom-switch-v1 mt-2">
                                                                <input type="hidden" name="bill_qr_display"
                                                                    value="off">
                                                                <input type="checkbox"
                                                                    class="form-check-input input-primary"
                                                                    id="customswitchv1-1 bill_qr_display"
                                                                    name="bill_qr_display"
                                                                    {{ isset($settings['bill_qr_display']) && $settings['bill_qr_display'] == 'on' ? 'checked="checked"' : '' }}>
                                                            </div>
                                                        </div>
                                                    </div>
                                                </div>
                                            </div>

                                            <div class="form-group">
                                                <label class="col-form-label pt-0">{{ __('Color Input') }}</label>
                                                <div class="row gutters-xs">
                                                    @foreach ($templateCatalog['colors'] as $key => $color)
                                                        <div class="col-auto">
                                                            <label class="colorinput">
                                                                <input name="bill_color" type="radio"
                                                                    value="{{ $color }}" class="colorinput-input"
                                                                    {{ isset($settings['bill_color']) && $settings['bill_color'] == $color ? 'checked' : '' }}>
                                                                <span class="colorinput-color"
                                                                    style="background: #{{ $color }}"></span>
                                                            </label>
                                                        </div>
                                                    @endforeach
                                                </div>
                                            </div>
                                            <div class="form-group">
                                                <label class="col-form-label pt-0">{{ __('Bill Logo') }}</label>
                                                <div class="choose-files">
                                                    <label for="bill_logo">
                                                        <div class=" bg-primary bill_logo_update"> <i
                                                                class="ti ti-upload px-1"></i>{{ __('Choose file here') }}
                                                        </div>
                                                        <input type="file" class="form-control file" name="bill_logo"
                                                            id="bill_logo" data-filename="bill_logo_update">
                                                        <img id="bill_image" class="mt-2" style="width:25%;" />

                                                    </label>
                                                </div>
                                            </div>
                                            <div class="form-group mt-2 text-end mb-0">
                                                <input type="submit" value="{{ __('Save') }}"
                                                    class="btn btn-print-invoice  btn-primary ">
                                            </div>
                                        </form>
                                    </div>
                                </div>
                                <div class="col-md-9 print-preview">
                                    @if (isset($settings['bill_template']) && isset($settings['bill_color']))
                                        <iframe id="bill_frame" class="print-preview-frame" frameborder="0"
                                            src="{{ route('bill.preview', [$settings['bill_template'], $settings['bill_color']]) }}"></iframe>
                                    @else
                                        <iframe id="bill_frame" class="print-preview-frame" frameborder="0"
                                            src="{{ route('bill.preview', ['template1', 'fffff']) }}"></iframe>
                                    @endif
                                </div>
                            </div>
                        </div>
                    </div>
                </div>
            </div>
        </div>
    </div>
@endsection
