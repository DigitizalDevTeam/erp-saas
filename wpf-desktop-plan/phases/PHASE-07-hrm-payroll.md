# Phase 7 — HRM & Payroll

**Goal:** full HRM and a payroll that is correct for Mozambique and posts to the books.
**Size:** XL · 14–20 person-weeks.
**Before starting:** real erp-saas payslips as a test set; IRPS / INSS rules (part of D1); biometric device models.

## Module 20 — HRM & payroll
- [x] **Employees (full):** documents, weekly shifts / schedules — done: office hours / weekly roster / flexible with grace minutes, company hours
- [x] **Time:** attendance (manual, bulk, biometric import), leave types & requests (approval), holidays, overtime — done: day attendance for everyone (bulk) with late / early / overtime as erp-saas, own clock in / out, biometric CSV import (first punch in, last out), leave types (days per year) and requests with balance check, approval marks the days; Mozambique holidays seeded; monthly attendance and leave reports (print)
- [x] **Payroll setup:** set salary, payslip types, allowances, commissions, loans (schedules), deductions, other / benefit payments, all mapped to payroll mapping keys — done: set salary, allowances / commissions / other payments / deductions / overtime (fixed or % of basic, one month or every month), loans with monthly instalments (repaid on approval); payroll mapping keys 631 / 635 / 453 / 4441 / 4451 / 452 / 454. Payslip types and interest (EMI) loans still to do.
- [x] **Payroll run:** calculate → review → approve → **accrual journal** → payslips (PDF, email) → payment journal; cost-centre split; payroll dimensions — done: generate → recalculate → approve (accrual journal, reversed on reopen) → payslip PDF / payroll print → pay salaries and IRPS / INSS through treasury; salary cost tagged with the employee cost centre. Payslip email still to do.
- [x] IRPS brackets as data (official 2014 table, versioned by date), INSS employee + employer, burden modes as in erp-saas
- [ ] Tax reports: HRM tax report, monthly IRPS, Modelo 19 / 22 — monthly IRPS / INSS report and print done; Modelo 19 / 22 to do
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
