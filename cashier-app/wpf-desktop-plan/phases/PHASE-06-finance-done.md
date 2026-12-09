# Phase 6 — Finance extensions

**Status:** done 2026-12-01.

**Goal:** cost centres, treasury, fixed assets and recurring billing on the one ledger.
**Size:** XL · 16–22 person-weeks.
**Before starting:** payments vs treasury confirmed (decision 12, D10), multi-currency (D29).

## Module 14 — Cost centres & dimensions
- [x] Cost centres, budgets (approvals, delegations), commitments — *cost centres (a branch's centre gets its income / expense lines automatically, manual lines can name one); yearly budgets per centre submitted and approved by someone else (budgets.approve); approved payment requests show as commitments in the cash-flow forecast*
- [x] Allocation templates and runs, GL dimensions — *templates spread an account's monthly balance to centres by % (one journal per month); cost centre column on every journal line, also carried from payment requests / treasury entries*
- [x] Dashboard, reports, audit trail — *report: income, expense, result, approved budget, variance per centre; budget vs actual per account and month; changes are in the audit log*

## Module 15 — Treasury
- [x] Financial accounts & opening balances, receipts, payment requests (approval steps), payment batches, transfers — *requests: draft → submitted → approved / rejected by another person (treasury.approve) → paid alone or in a batch; batches approved then paid in one go (series PDP / PB)*
- [x] Petty cash, advances (to employees), **cash sessions linked to POS shifts** (I7) — *petty cash = a cash account with transfers; advances paid into 452 and settled by justified expenses and cash returned (series AD); POS shifts are treasury cash sessions since Phase 2*
- [x] Recurring rules, cash-flow forecast & alerts, reconciliation, dimensions, settings, reports — *weekly cash-flow forecast with below-zero alerts; recurring journals and bank reconciliation (Phase 4); cost centre on payment requests and treasury entries; vouchers #63–65 (receipt, payment, transfer)*

## Module 16 — Fixed assets
- [x] Categories (mapped accounts), locations, register, acquisitions (costs, capitalization) — *acquisition Dr 32x / Cr 426 or bank; series AF*
- [x] Assignments / transfers (to employees, locations), depreciation (schedules, runs), maintenance, verification, disposal, import, reports — *transfers, maintenance, verification, monthly straight-line runs (Dr 662 / Cr 382), schedule, disposal with gain 784 / loss 684; CSV import with depreciation to date (opening journal against 591); asset tag #66, register #67, schedule #68*

## Module 7 — Recurring billing
- [x] Billing contracts (lines, revisions), occurrences → invoices, reminders, renewals, reports (Hub jobs) — *hourly Hub job, catch-up of missed dates, ordinary issued invoices, end and renewal, due-soon list (series CT)*

## Improvements over erp-saas
Treasury and payments on one path; one audit log; mapping keys instead of per-document account pickers; jobs run only in the Hub.

## Prints
\#63–65 treasury vouchers, #66 asset tag (label), #67–68 depreciation and asset reports, #69–70 billing (A4).

## Exit test
A POS shift closes into a treasury cash session; a payment batch is approved and paid; an asset is acquired, depreciated for 12 months and disposed; a contract generates invoices for 3 months. All posted and balanced.
