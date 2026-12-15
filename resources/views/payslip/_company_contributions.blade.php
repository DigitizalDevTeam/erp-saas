{{-- What the company pays on top of the salary. Not deducted from the net salary.
     Expects $payslip and $fmtUser (the user whose priceFormat is used). --}}
@php
    $companyPaid = \App\Services\PayrollTaxService::companyContributions($payslip);
@endphp
@if ($companyPaid['total'] > 0)
    <table class="table table-sm table-md mb-0">
        <tbody>
        <tr>
            <th colspan="2">{{ __('Paid by company') }} <small class="text-muted fw-normal">({{ __('not deducted from salary') }})</small></th>
        </tr>
        @if ($companyPaid['inss_company'] > 0)
            <tr>
                <td>{{ __('INSS company share (4%)') }}</td>
                <td class="text-end">{{ $fmtUser->priceFormat($companyPaid['inss_company']) }}</td>
            </tr>
        @endif
        @if ($companyPaid['inss_employee_by_company'] > 0)
            <tr>
                <td>{{ __('INSS employee share (3%) paid by company') }}</td>
                <td class="text-end">{{ $fmtUser->priceFormat($companyPaid['inss_employee_by_company']) }}</td>
            </tr>
        @endif
        @if ($companyPaid['irps_by_company'] > 0)
            <tr>
                <td>{{ __('IRPS paid by company') }}</td>
                <td class="text-end">{{ $fmtUser->priceFormat($companyPaid['irps_by_company']) }}</td>
            </tr>
        @endif
        <tr>
            <th>{{ __('Total paid by company') }}</th>
            <th class="text-end">{{ $fmtUser->priceFormat($companyPaid['total']) }}</th>
        </tr>
        </tbody>
    </table>
@endif
