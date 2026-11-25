# Phase 7 — HRM & Payroll

**Goal:** full HRM and a payroll that is correct for Mozambique and posts to the books.
**Size:** XL · 14–20 person-weeks.
**Before starting:** real erp-saas payslips as a test set; IRPS / INSS rules (part of D1); biometric device models.

## Module 20 — HRM & payroll
- [ ] **Employees (full):** documents, weekly shifts / schedules
- [ ] **Time:** attendance (manual, bulk, biometric import), leave types & requests (approval), holidays, overtime
- [ ] **Payroll setup:** set salary, payslip types, allowances, commissions, loans (schedules), deductions, other / benefit payments, all mapped to payroll mapping keys
- [ ] **Payroll run:** calculate → review → approve → **accrual journal** → payslips (PDF, email) → payment journal; cost-centre split; payroll dimensions
- [ ] IRPS brackets as data, INSS employee + employer
- [ ] Tax reports: HRM tax report, monthly IRPS, Modelo 19 / 22
- [ ] Performance: indicators, appraisals, goals, competencies
- [ ] Training: trainings, trainers, types
- [ ] Recruitment: jobs, stages, applications, custom questions, interviews, onboarding, offer / joining letters
- [ ] Employee lifecycle: awards, promotions, transfers, travel, complaints, warnings, resignations, terminations, experience certificate, NOC
- [ ] Company: announcements, events, meetings (no Zoom), company policy

## Improvements over erp-saas
Payroll accrued when the run is approved, not when it's paid; no plug lines; correct bank sign; payslip components as rows, not JSON; IRPS/INSS as data with yearly versions.

## Prints (A4)
\#75–87 payslips, bulk export, payroll / HRM tax / attendance / leave reports, employee profile, experience certificate, NOC, joining / offer letters, job application; #59–60 IRPS Modelo 19 / 22.

## Exit test
Payroll for 3 months matches the real erp-saas payslips to the cent; the journals balance; the IRPS return matches the payroll.
