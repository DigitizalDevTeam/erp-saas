# Phase 6 — Finance extensions

**Goal:** cost centres, treasury, fixed assets and recurring billing on the one ledger.
**Size:** XL · 16–22 person-weeks.
**Before starting:** payments vs treasury confirmed (decision 12, D10), multi-currency (D29).

## Module 14 — Cost centres & dimensions
- [ ] Cost centres, budgets (approvals, delegations), commitments
- [ ] Allocation templates and runs, GL dimensions
- [ ] Dashboard, reports, audit trail

## Module 15 — Treasury
- [ ] Financial accounts & opening balances, receipts, payment requests (approval steps), payment batches, transfers
- [ ] Petty cash, advances (to employees), **cash sessions linked to POS shifts** (I7)
- [ ] Recurring rules, cash-flow forecast & alerts, reconciliation, dimensions, settings, reports

## Module 16 — Fixed assets
- [ ] Categories (mapped accounts), locations, register, acquisitions (costs, capitalization)
- [ ] Assignments / transfers (to employees, locations), depreciation (schedules, runs), maintenance, verification, disposal, import, reports

## Module 7 — Recurring billing
- [ ] Billing contracts (lines, revisions), occurrences → invoices, reminders, renewals, reports (Hub jobs)

## Improvements over erp-saas
Treasury and payments on one path; one audit log; mapping keys instead of per-document account pickers; jobs run only in the Hub.

## Prints
\#63–65 treasury vouchers, #66 asset tag (label), #67–68 depreciation and asset reports, #69–70 billing (A4).

## Exit test
A POS shift closes into a treasury cash session; a payment batch is approved and paid; an asset is acquired, depreciated for 12 months and disposed; a contract generates invoices for 3 months. All posted and balanced.
