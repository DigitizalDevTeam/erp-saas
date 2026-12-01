# ERPPOS (.NET desktop) — status

*Updated 1 December 2026 · latest installer: `installer\ERPPOS-Setup-0.9.2.msi` · 238 automated tests passing*

> All work up to Phase 7 is on the branch **`phase2/accounting-core`** (last commit "ok", 9d9bfa5). `main` only has Phases 0–2 until that branch is merged.

## Overview

| Phase | Scope | Status |
|---|---|---|
| 0 | Foundation: shell, users, permissions, devices, printers, backup, installer | ✅ Done |
| 1 | Products and inventory | ✅ Done |
| 2 | Retail POS | ✅ Done |
| 3 | Sales and purchases | ✅ Done |
| 4 | Accounting | ✅ Done |
| 5 | Restaurant and kitchen | ✅ Done |
| 6 | Finance: fixed assets, billing contracts, payments, cost centres, cash forecast | ✅ Done |
| 7 | HRM and payroll | 🟡 In progress (5 of 11 items) |
| 8 | Reports, statutory, management, transport, dashboard | ⬜ Not started |
| 9 | Hardening and release (includes the offline till) | ⬜ Not started |
| 10 | Cloud sync | ⬜ Not started |

## Recent UI work (matches erp-saas)
- Products: full-width list with filters; add / edit opens in its own window.
- Sidebar: same order as erp-saas, group labels, nested drop-downs, no icons on child items, compact rows.
- Restaurant POS: order panel on the left with table, print, invoice, discount, split and drawer options.

## Phase 7 — done
- **Salary setup:** basic salary, cost centre, allowances, commissions, other payments, deductions, overtime (fixed or % of basic, one month or every month), loans with monthly instalments.
- **IRPS / INSS:**
  - IRPS: the official 2014 table, stored as data with a start date.
  - INSS: 3% from the worker, 4% from the company.
  - Who pays (worker / company pays INSS / company pays all) works as in erp-saas.
- **Payroll run:** generate → recalculate → approve, which posts the salary journal (reopen reverses it) → payslip PDF and payroll print → pay salaries, IRPS and INSS from a bank or cash account.
- **Monthly IRPS / INSS report** with print.
- **Attendance:** daily sheet for everyone, own clock in / out, biometric CSV import. Late, left early and overtime are worked out as in erp-saas. Monthly report with print.
- **Schedules:** company hours, the employee's own hours, weekly shifts (including night shifts), flexible; grace minutes.
- **Leave:** leave types with days per year, requests with overlap and balance checks, approve / reject (marks the days on attendance), balances report.
- **Holidays:** Mozambique public holidays added at setup; one-day or multi-day.

## Phase 7 — left
- **Tax:** IRPS Modelo 19 / 22 (prints #59–60).
- **Payroll extras:** payslip types, loans with interest, emailing payslips.
- **Performance:** indicators, appraisals, goals, competencies.
- **Training:** trainings, trainers, training types.
- **Recruitment:** jobs, stages, applications, custom questions, interviews, onboarding, offer and joining letters.
- **Employee lifecycle:** awards, promotions, transfers, travel, complaints, warnings, resignations, terminations, experience certificate, NOC.
- **Company:** announcements, events, meetings, company policy.
- **Prints:** the rest of #75–87 (employee profile, letters, certificates, job application).
- **Exit test:** 3 months of payroll must match real erp-saas payslips to the cent. **Needs payslip exports from erp-saas.**

## Known limits
- Biometric attendance is imported from a CSV export; there is no direct link to the device.
- Leave requests are entered by HR; employees can't yet request their own.
- Attendance doesn't feed payroll (overtime and unpaid leave). erp-saas doesn't link them either.

## After Phase 7
- **Phase 8:**
  - IRPC report and guide, DRE, statutory file exports
  - management reporting
  - road transport
  - the remaining sales / purchase / POS / stock reports
  - full dashboard
- **Phase 9:** offline till, hardening, release.
- **Phase 10:** cloud sync.
