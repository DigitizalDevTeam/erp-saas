@php
    $logo=\App\Models\Utility::get_file('uploads/logo');
    $payslip_logo = \App\Models\Utility::getValByName('payslip_logo');
    $company_logo = !empty($payslip_logo) ? $payslip_logo : \App\Models\Utility::GetLogo();
@endphp

<div class="card bg-none card-box">
    <div class="card-body">

        <div class="text-end">
            <a title="{{ __('Print') }}" href="#" class="btn btn-sm btn-info me-1" data-bs-toggle="tooltip" data-bs-original-title="{{ __('Print') }}" onclick="printPayslip(); return false;"><span class="ti ti-printer"></span></a>
            <a title="{{ __('Download') }}" href="#" class="btn btn-sm btn-primary me-1" data-bs-toggle="tooltip" data-bs-original-title="{{ __('Download') }}" onclick="saveAsPDF()"><span class="ti ti-download"></span></a>
            <a title="{{ __('Mail Send') }}" href="{{route('payslip.send',[$employee->id,$payslip->salary_month])}}" class="btn btn-sm btn-warning" data-bs-toggle="tooltip" data-bs-original-title="{{ __('Mail Send') }}"><span class="ti ti-send"></span></a>
        </div>
        <div class="invoice" id="printableArea">
            <div class="invoice-number">
                <img src="{{$logo.'/'.(isset($company_logo) && !empty($company_logo)?$company_logo:'logo-dark.png')}}" width="120px;">
            </div>
            <div class="invoice-print">
                <div class="row">
                    <div class="col-lg-12">
                        <div class="invoice-title">
                        </div>
                        <hr>
                        <div class="row text-sm">
                            <div class="col-md-6">
                                <address>
                                    <strong>{{__('Name')}} :</strong> {{$employee->name}}<br>
                                    <strong>{{__('Position')}} :</strong> {{!empty($employee->designation)?$employee->designation->name:''}}<br>
                                    <strong>{{__('Salary Date')}} :</strong> {{\Auth::user()->dateFormat( $payslip->created_at)}}<br>
                                </address>
                            </div>
                            <div class="col-md-6 text-end">
                                <address>
                                    <strong>{{\Utility::getValByName('company_name')}} </strong><br>
                                    {{\Utility::getValByName('company_address')}} , {{\Utility::getValByName('company_city')}},<br>
                                    {{\Utility::getValByName('company_state')}}-{{\Utility::getValByName('company_zipcode')}}<br>
                                    <strong>{{__('Salary Slip')}} :</strong> {{ $payslip->salary_month}}<br>
                                </address>
                            </div>
                        </div>
                    </div>
                </div>

                <div class="row mt-2">
                    <div class="col-md-12">
                        <div class="card-body table-border-style">

                            <div class="table-responsive">
                                <table class="table table-md">
                                    <tbody>
                                    <tr class="font-weight-bold">
                                        <th>{{__('Earning')}}</th>
                                        <th>{{__('Title')}}</th>
                                        <th>{{__('Type')}}</th>
                                        <th class="text-end">{{__('Amount')}}</th>
                                    </tr>
                                    <tr>
                                        <td>{{__('Basic Salary')}}</td>
                                        <td>-</td>
                                        <td>-</td>
                                        <td class="text-end">{{  \Auth::user()->priceFormat( $payslip->basic_salary)}}</td>
                                    </tr>
                                    @foreach ($payslipDetail['earning']['allowance'] as $allowance)
                                        @php
                                            $employess = \App\Models\Employee::find($allowance->employee_id);
                                            $allowance = json_decode($allowance->allowance);
                                        @endphp
                                        @foreach ($allowance as $all)
                                            <tr>
                                                <td>{{ __('Allowance') }}</td>
                                                <td>{{ $all->title }}</td>
                                                <td>{{ ucfirst($all->type) }}</td>
                                                @if ($all->type != 'percentage')
                                                    <td class="text-end">
                                                        {{ \Auth::user()->priceFormat($all->amount) }}</td>
                                                @else
                                                    <td class="text-end">{{ $all->amount }}%
                                                        ({{ \Auth::user()->priceFormat(($all->amount * $payslip->basic_salary) / 100) }})
                                                    </td>
                                                @endif
                                            </tr>
                                        @endforeach
                                    @endforeach

                                    @foreach ($payslipDetail['earning']['commission'] as $commission)
                                        @php
                                            $employess = \App\Models\Employee::find($commission->employee_id);
                                            $commissions = json_decode($commission->commission);
                                        @endphp
                                        @foreach ($commissions as $empcom)
                                            <tr>
                                                <td>{{ __('Commission') }}</td>
                                                <td>{{ $empcom->title }}</td>
                                                <td>{{ ucfirst($empcom->type) }}</td>
                                                @if ($empcom->type != 'percentage')
                                                    <td class="text-end">
                                                        {{ \Auth::user()->priceFormat($empcom->amount) }}</td>
                                                @else
                                                    <td class="text-end">{{ $empcom->amount }}%
                                                        ({{ \Auth::user()->priceFormat(($empcom->amount * $payslip->basic_salary) / 100) }})
                                                    </td>
                                                @endif
                                            </tr>
                                        @endforeach
                                    @endforeach
                                    @foreach ($payslipDetail['earning']['otherPayment'] as $otherPayment)
                                        @php
                                            $employess = \App\Models\Employee::find($otherPayment->employee_id);
                                            $otherpay = json_decode($otherPayment->other_payment);
                                        @endphp
                                        @foreach ($otherpay as $op)
                                            <tr>
                                                <td>{{ __('Other Payment') }}</td>
                                                <td>{{ $op->title }}</td>
                                                <td>{{ ucfirst($op->type) }}</td>
                                                @if ($op->type != 'percentage')
                                                    <td class="text-end">
                                                        {{ \Auth::user()->priceFormat($op->amount) }}</td>
                                                @else
                                                    <td class="text-end">{{ $op->amount }}%
                                                        ({{ \Auth::user()->priceFormat(($op->amount * $payslip->basic_salary) / 100) }})
                                                    </td>
                                                @endif
                                            </tr>
                                        @endforeach
                                    @endforeach
                                    @foreach ($payslipDetail['earning']['overTime'] as $overTime)
                                        @php
                                            $arrayJson = json_decode($overTime->overtime);
                                            foreach ($arrayJson as $key => $overtime) {
                                                foreach ($arrayJson as $key => $overtimes) {
                                                    $overtitle = $overtimes->title;
                                                    $OverTime = $overtimes->number_of_days * $overtimes->hours * $overtimes->rate;
                                                }
                                            }
                                        @endphp
                                        @foreach ($arrayJson as $overtime)
                                            <tr>
                                                <td>{{ __('OverTime') }}</td>
                                                <td>{{ $overtime->title }}</td>
                                                <td>-</td>
                                                <td class="text-end">
                                                    {{ \Auth::user()->priceFormat($overtime->number_of_days * $overtime->hours * $overtime->rate) }}
                                                </td>
                                            </tr>
                                        @endforeach
                                    @endforeach
                                    </tbody>
                                </table>
                            </div>
                        </div>
                        <div class="card-body table-border-style">

                            <div class="table-responsive">
                                <table class="table table-striped table-hover table-md">
                                    <tbody>
                                    <tr class="font-weight-bold">
                                        <th>{{__('Deduction')}}</th>
                                        <th>{{__('Title')}}</th>
                                        <th>{{__('type')}}</th>
                                        <th class="text-end">{{__('Amount')}}</th>
                                    </tr>

                                    @if (!empty($payslip->inss_employee_amount) && (float) $payslip->inss_employee_amount > 0)
                                        <tr>
                                            <td>{{ __('INSS') }}</td>
                                            <td>{{ __('Employee (3%)') }}</td>
                                            <td>-</td>
                                            <td class="text-end">{{ \Auth::user()->priceFormat($payslip->inss_employee_amount) }}</td>
                                        </tr>
                                    @endif

                                    @if (!empty($payslip->irps_amount) && (float) $payslip->irps_amount > 0)
                                        <tr>
                                            <td>{{ __('IRPS') }}</td>
                                            <td>{{ __('Withholding') }}</td>
                                            <td>-</td>
                                            <td class="text-end">{{ \Auth::user()->priceFormat($payslip->irps_amount) }}</td>
                                        </tr>
                                    @endif

                                    @foreach ($payslipDetail['deduction']['loan'] as $loan)
                                        @php
                                            $employess = \App\Models\Employee::find($loan->employee_id);
                                            $loans = json_decode($loan->loan);
                                        @endphp
                                        @foreach ($loans as $emploanss)
                                            <tr>
                                                <td>{{ __('Loan') }}</td>
                                                <td>{{ $emploanss->title }}
                                                    @if (!empty($emploanss->schedule_mode ?? null) && ($emploanss->schedule_mode ?? '') === \App\Models\Loan::SCHEDULE_INSTALLMENT)
                                                        <br><small class="text-muted">{{ __('Principal') }} {{ \Auth::user()->priceFormat($emploanss->principal_component ?? 0) }}
                                                        · {{ __('Interest') }} {{ \Auth::user()->priceFormat($emploanss->interest_component ?? 0) }}</small>
                                                    @endif
                                                </td>
                                                <td>{{ ucfirst($emploanss->type) }}</td>
                                                @if ($emploanss->type != 'percentage')
                                                    <td class="text-end">
                                                        {{ \Auth::user()->priceFormat($emploanss->amount) }}</td>
                                                @else
                                                    <td class="text-end">{{ $emploanss->amount }}%
                                                        ({{ \Auth::user()->priceFormat(($emploanss->amount * $payslip->basic_salary) / 100) }})
                                                    </td>
                                                @endif
                                            </tr>
                                        @endforeach
                                    @endforeach

                                    @foreach ($payslipDetail['deduction']['deduction'] as $deduction)
                                        @php
                                            $employess = \App\Models\Employee::find($deduction->employee_id);
                                            $deductions = json_decode($deduction->saturation_deduction);
                                        @endphp
                                        @foreach ($deductions as $saturationdeduc)
                                            <tr>
                                                <td>{{ __('Saturation Deduction') }}</td>
                                                <td>{{ $saturationdeduc->title }}</td>
                                                <td>{{ ucfirst($saturationdeduc->type) }}</td>
                                                @if ($saturationdeduc->type != 'percentage')
                                                    <td class="text-end">
                                                        {{ \Auth::user()->priceFormat($saturationdeduc->amount) }}
                                                    </td>
                                                @else
                                                    <td class="text-end">{{ $saturationdeduc->amount }}%
                                                        ({{ \Auth::user()->priceFormat(($saturationdeduc->amount * $payslip->basic_salary) / 100) }})
                                                    </td>
                                                @endif
                                            </tr>
                                        @endforeach
                                    @endforeach
                                    </tbody>
                                </table>
                            </div>
                        </div>

                        <div class="row mt-4">
                            <div class="col-lg-8">
                                @include('payslip._company_contributions', ['payslip' => $payslip, 'fmtUser' => \Auth::user()])
                            </div>
                            <div class="col-lg-4 text-end text-sm">
                                <div class="invoice-detail-item pb-2">
                                    <div class="invoice-detail-name font-bold">{{__('Total Earning')}}</div>
                                    <div class="invoice-detail-value">{{ \Auth::user()->priceFormat($payslipDetail['totalEarning'])}}</div>
                                </div>
                                <div class="invoice-detail-item">
                                    <div class="invoice-detail-name font-bold">{{__('Total Deduction')}}</div>
                                    <div class="invoice-detail-value">{{ \Auth::user()->priceFormat($payslipDetail['totalDeduction'])}}</div>
                                </div>
                                <hr class="mt-2 mb-2">
                                <div class="invoice-detail-item">
                                    <div class="invoice-detail-name font-bold">{{__('Net Salary')}}</div>
                                    <div class="invoice-detail-value invoice-detail-value-lg">{{ \Auth::user()->priceFormat($payslip->net_payble)}}</div>
                                </div>
                            </div>
                        </div>
                    </div>
                </div>
            </div>
            <hr>
            <div class="text-md-right pb-2 text-sm">
                <div class="float-lg-left mb-lg-0 mb-3 ">
                    <p class="mt-2">{{__('Employee Signature')}}</p>
                </div>
                <p class="mt-2 "> {{__('Paid By')}}</p>
            </div>
        </div>
    </div>
</div>

<script type="text/javascript" src="{{ asset('js/html2pdf.bundle.min.js') }}"></script>
<script>

    var filename = $('#filename').val()

    function saveAsPDF() {
        var element = document.getElementById('printableArea');
        var opt = {
            margin: 0.3,
            filename: filename,
            image: {type: 'jpeg', quality: 1},
            html2canvas: {scale: 4, dpi: 72, letterRendering: true},
            jsPDF: {unit: 'in', format: 'letter'}
        };
        html2pdf().set(opt).from(element).save();
    }

    // Print the payslip twice on one Letter page: original + copy, with a
    // cutting line between them (saves paper; Hoya Hoya, Dec 2026).
    function printPayslip() {
        var element = document.getElementById('printableArea');
        if (!element) { return; }
        var labels = [@json(__('Payslip original label')), @json(__('Payslip copy label'))];
        var styles = '';
        document.querySelectorAll('link[rel="stylesheet"], style').forEach(function (el) { styles += el.outerHTML; });
        var slip = function (label) {
            return '<div class="ps-half"><div class="ps-label">' + label + '</div><div class="ps-fit">' + element.outerHTML + '</div></div>';
        };
        var css = '<style>'
            + '@page { size: letter; margin: 0.3in; }'
            + 'html, body { background: #fff !important; margin: 0; padding: 0; }'
            + 'body { -webkit-print-color-adjust: exact; print-color-adjust: exact; }'
            + '.ps-half { height: 5.05in; overflow: hidden; position: relative; box-sizing: border-box; padding-top: 0.05in; }'
            + '.ps-label { position: absolute; top: 0; right: 0; font: bold 11px Arial, sans-serif; letter-spacing: 2px; border: 1px solid #333; padding: 1px 8px; z-index: 2; background: #fff; }'
            + '.ps-fit { width: 7.9in; transform-origin: top left; }'
            + '.ps-fit .invoice { box-shadow: none !important; margin: 0 !important; }'
            + '.ps-cut { border-top: 1px dashed #777; margin: 0.08in 0; position: relative; height: 0; }'
            + '.ps-cut span { position: absolute; left: 50%; top: -8px; transform: translateX(-50%); background: #fff; padding: 0 6px; font: 10px Arial, sans-serif; color: #777; }'
            + '</style>';
        var w = window.open('', '_blank', 'width=900,height=1000');
        if (!w) { window.print(); return; }
        w.document.open();
        w.document.write('<!DOCTYPE html><html><head><meta charset="utf-8"><title>' + String(filename || 'Payslip').replace(/[<>&"]/g, '') + '</title>' + styles + css
            + '</head><body>' + slip(labels[0]) + '<div class="ps-cut"><span>&#9986;</span></div>' + slip(labels[1]) + '</body></html>');
        w.document.close();
        var done = false;
        var go = function () {
            if (done) { return; }
            done = true;
            // Shrink each copy so it fits in half a page.
            w.document.querySelectorAll('.ps-half').forEach(function (half) {
                var fit = half.querySelector('.ps-fit');
                var avail = half.clientHeight - 6;
                var need = fit.scrollHeight;
                if (need > avail && need > 0) {
                    var k = avail / need;
                    fit.style.transform = 'scale(' + k + ')';
                    fit.style.width = (7.9 / k) + 'in';
                    fit.style.transform = 'scale(' + k + ')';
                    // width grew, so height shrank: measure once more
                    var need2 = fit.scrollHeight;
                    if (need2 * k > avail) { fit.style.transform = 'scale(' + (avail / need2) + ')'; }
                }
            });
            w.focus();
            w.print();
            setTimeout(function () { w.close(); }, 500);
        };
        w.onload = function () { setTimeout(go, 300); };
        setTimeout(go, 2500);
    }
</script>
