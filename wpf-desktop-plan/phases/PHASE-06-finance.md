# Phase 6 — Finance extensions

**Goal:** cost centres, treasury, fixed assets and recurring billing on the one ledger.
**Size:** XL · 16–22 person-weeks.
**Before starting:** payments vs treasury confirmed (decision 12, D10), multi-currency (D29).

## Module 14 — Cost centres & dimensions
- [ ] Cost centres, budgets (approvals, delegations), commitments
- [ ] Allocation templates and runs, GL dimensions
- [ ] Dashboard, reports, audit trail

## Module 15 — Treasury
- [x] Financial accounts & opening balances, receipts, payment requests (approval steps), payment batches, transfers — *requests: draft → submitted → approved / rejected by another person (treasury.approve) → paid alone or in a batch; batches approved then paid in one go (series PDP / PB)*
- [x] Petty cash, advances (to employees), **cash sessions linked to POS shifts** (I7) — *petty cash = a cash account with transfers; advances paid into 452 and settled by justified expenses and cash returned (series AD); POS shifts are treasury cash sessions since Phase 2*
- [~] Recurring rules, cash-flow forecast & alerts, reconciliation, dimensions, settings, reports — *done: weekly cash-flow forecast with below-zero alerts, recurring journals and bank reconciliation (Phase 4); open: treasury dimensions, report prints #63–65*

## Module 16 — Fixed assets
- [x] Categories (mapped accounts), locations, register, acquisitions (costs, capitalization) — *acquisition Dr 32x / Cr 426 or bank; series AF*
- [~] Assignments / transfers (to employees, locations), depreciation (schedules, runs), maintenance, verification, disposal, import, reports — *done: transfers, maintenance, verification, monthly straight-line runs (Dr 662 / Cr 382), schedule, disposal with gain 784 / loss 684; open: import, asset tag #66 and reports #67–68*

## Module 7 — Recurring billing
- [x] Billing contracts (lines, revisions), occurrences → invoices, reminders, renewals, reports (Hub jobs) — *hourly Hub job, catch-up of missed dates, ordinary issued invoices, end and renewal, due-soon list (series CT)*

## Improvements over erp-saas
Treasury and payments on one path; one audit log; mapping keys instead of per-document account pickers; jobs run only in the Hub.

## Prints
\#63–65 treasury vouchers, #66 asset tag (label), #67–68 depreciation and asset reports, #69–70 billing (A4).

## Exit test
A POS shift closes into a treasury cash session; a payment batch is approved and paid; an asset is acquired, depreciated for 12 months and disposed; a contract generates invoices for 3 months. All posted and balanced.
