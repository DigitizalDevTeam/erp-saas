# Phase 4 — Accounting

**Goal:** complete books on one ledger, with closing.
**Spec:** [specs/ACCOUNTING.md](../specs/ACCOUNTING.md). **Size:** M · 8–10 person-weeks.

## Module 13 — Accounting
- [ ] Chart of accounts screens: tree, translations, postable/control flags, required dimensions
- [ ] Manual journals, recurring journals, journal import (Excel), reversal
- [ ] Bank & cash accounts (balance = ledger), bank transfers
- [ ] **Bank reconciliation** (statement import presets, matching)
- [ ] Budgets
- [ ] Fiscal years & periods (open / soft lock / closed), business-day lock
- [ ] Opening balances journal, **fiscal year closing** (retained earnings), carry forward
- [ ] VAT settlement
- [ ] Reports: trial balance, general ledger, P&L (3 views), balance sheet (2 views), cash flow, income/expense summaries, receivables/payables ageing; **report layouts mapped by account** (not by name)

## Improvements over erp-saas
One ledger (no `transaction_lines` + `journal_items` merge); posting rejected if unbalanced; no repair commands needed; balances calculated; account names in any language.

## Prints (A4)
\#41 journal voucher, #42–50 accounting reports.

## Exit test
A year of pilot data: trial balance balances, the balance sheet ties, bank reconciliation completes, the year closes and reopens the next year with correct opening balances.
