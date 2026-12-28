<?php

namespace App\Services;

use App\Models\Employee;
use App\Models\IrpsWithholdingRow;
use App\Models\PaySlip;
use App\Models\Utility;

class PayrollTaxService
{
    public const BURDEN_WORKER_PAYS = 'worker_pays';
    public const BURDEN_COMPANY_PAYS_INSS = 'company_pays_inss';
    public const BURDEN_COMPANY_PAYS_ALL = 'company_pays_all';
    // Worker pays 3% INSS; company pays 4% INSS and the IRPS. The employee
    // switch "Company pays employee INSS 3%" makes the company pay all for
    // that employee (Hoya Hoya, Dec 2026).
    public const BURDEN_WORKER_INSS_COMPANY_IRPS = 'worker_inss_company_irps';

    public static function burdenModeForCreator(int $creatorId): string
    {
        $settings = Utility::settingsById($creatorId);
        $mode = (string) ($settings['payroll_tax_burden_mode'] ?? self::BURDEN_WORKER_PAYS);

        if (!in_array($mode, [self::BURDEN_WORKER_PAYS, self::BURDEN_COMPANY_PAYS_INSS, self::BURDEN_COMPANY_PAYS_ALL, self::BURDEN_WORKER_INSS_COMPANY_IRPS], true)) {
            return self::BURDEN_WORKER_PAYS;
        }

        return $mode;
    }

    /**
     * True when the company setting already makes the company pay the
     * employee's 3% INSS for everyone, so the per-employee switch has no effect.
     */
    public static function companySettingPaysEmployeeInss(int $creatorId): bool
    {
        return in_array(self::burdenModeForCreator($creatorId), [self::BURDEN_COMPANY_PAYS_INSS, self::BURDEN_COMPANY_PAYS_ALL], true);
    }

    private static function resolvePayrollBurdenMode(Employee $employee): string
    {
        return self::burdenModeForCreator((int) $employee->created_by);
    }

    /**
     * True when the company, not the worker, pays this employee's IRPS.
     */
    public static function companyPaysIrps(Employee $employee): bool
    {
        return in_array(self::resolvePayrollBurdenMode($employee), [self::BURDEN_COMPANY_PAYS_ALL, self::BURDEN_WORKER_INSS_COMPANY_IRPS], true);
    }

    public static function calculateInss(Employee $employee, float $grossMonthly): array
    {
        $grossMonthly = max(0, $grossMonthly);

        $employeeRate = 0.03; // 3%
        $employerRate = 0.04; // 4%

        $employeePortion = round($grossMonthly * $employeeRate, 2);
        $employerPortion = round($grossMonthly * $employerRate, 2);

        $burdenMode = self::resolvePayrollBurdenMode($employee);
        $companyPaysEmployeeInss = ((bool) $employee->inss_employer_pays_all)
            || in_array($burdenMode, [self::BURDEN_COMPANY_PAYS_INSS, self::BURDEN_COMPANY_PAYS_ALL], true);

        if ($companyPaysEmployeeInss) {
            // Company pays employee share too (not deducted from employee net)
            return [
                'employee' => 0.0,
                'employer' => round($employeePortion + $employerPortion, 2),
            ];
        }

        return [
            'employee' => $employeePortion,
            'employer' => $employerPortion,
        ];
    }

    public static function calculateIrps(Employee $employee, float $grossMonthly): float
    {
        if (self::companyPaysIrps($employee)) {
            // Company absorbs IRPS in this mode, so no employee withholding on payslip.
            return 0.0;
        }

        return self::irpsFromTable($employee, $grossMonthly);
    }

    /**
     * IRPS due on the salary per the company's withholding table,
     * whoever pays it.
     */
    public static function irpsFromTable(Employee $employee, float $grossMonthly): float
    {
        $grossMonthly = max(0, $grossMonthly);
        $dependents = (int) ($employee->dependents ?? 0);

        $row = IrpsWithholdingRow::query()
            ->where('created_by', $employee->created_by)
            ->where('salary_from', '<=', $grossMonthly)
            ->where(function ($q) use ($grossMonthly) {
                $q->whereNull('salary_to')->orWhere('salary_to', '>=', $grossMonthly);
            })
            ->orderByDesc('salary_from')
            ->first();

        if (!$row) {
            return 0.0;
        }

        $base = match (true) {
            $dependents <= 0 => $row->base_dep0,
            $dependents === 1 => $row->base_dep1,
            $dependents === 2 => $row->base_dep2,
            $dependents === 3 => $row->base_dep3,
            default => $row->base_dep4plus,
        };

        // In the source table, "-" means no withholding and no coefficient.
        if ($base === null || $row->coefficient === null) {
            return 0.0;
        }

        $additional = ($grossMonthly - (float) $row->salary_from) * (float) $row->coefficient;
        $tax = (float) $base + $additional;

        return round(max(0, $tax), 2);
    }

    /**
     * Recompute the statutory amounts on a payslip from the employee's
     * current components and the company's withholding table, and set
     * the net payable. Does NOT save: the caller saves the payslip.
     *
     * INSS (employee 3% / employer 4%) and IRPS are both calculated on the
     * taxable pay (basic + allowance + commission + other payment + overtime
     * - absence deductions). Loans do not reduce it (Danilo point 1).
     */
    public static function recalculatePayslip(PaySlip $payslip, Employee $employee): void
    {
        $salaryMonth = $payslip->salary_month ?: date('Y-m');
        $netBeforeStatutory = (float) $employee->get_net_salary($salaryMonth);
        $irpsBase = (float) $employee->get_irps_base_salary($salaryMonth);

        $inss = self::calculateInss($employee, $irpsBase);
        $irps = self::calculateIrps($employee, $irpsBase);

        $payslip->inss_employee_amount = $inss['employee'];
        $payslip->inss_employer_amount = $inss['employer'];
        $payslip->irps_amount = $irps;
        $payslip->irps_company_amount = self::companyPaysIrps($employee)
            ? self::irpsFromTable($employee, $irpsBase)
            : 0.0;
        $payslip->net_payble = max(0, $netBeforeStatutory - (float) $payslip->inss_employee_amount - (float) $payslip->irps_amount);
    }

    /**
     * What the company pays on top of the salary, for the payslip:
     * INSS company share (4%), the employee's INSS 3% when the company
     * covers it, and IRPS when the company covers it.
     *
     * @return array{inss_company: float, inss_employee_by_company: float, irps_by_company: float, total: float}
     */
    public static function companyContributions(PaySlip $payslip): array
    {
        $employer = round((float) ($payslip->inss_employer_amount ?? 0), 2);
        $employeeWithheld = round((float) ($payslip->inss_employee_amount ?? 0), 2);

        // inss_employer_amount holds 4% + 3% when the company also pays the
        // employee share (nothing withheld from the employee).
        $employeeByCompany = 0.0;
        if ($employer > 0 && $employeeWithheld <= 0) {
            $employeeByCompany = round($employer * 3 / 7, 2);
        }
        $companyShare = round($employer - $employeeByCompany, 2);
        $irps = round((float) ($payslip->irps_company_amount ?? 0), 2);

        return [
            'inss_company' => $companyShare,
            'inss_employee_by_company' => $employeeByCompany,
            'irps_by_company' => $irps,
            'total' => round($companyShare + $employeeByCompany + $irps, 2),
        ];
    }
}
