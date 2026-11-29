# Phase 4 — Accounting

**Goal:** complete books on one ledger, with closing.
**Spec:** [specs/ACCOUNTING.md](../specs/ACCOUNTING.md). **Size:** M · 8–10 person-weeks.

## Build order
- [x] **Part 1 — periods and closing:** fiscal years with monthly periods (open / soft lock / closed) enforced on every posting, year-end closing to retained earnings, reopen, opening balances (journal type OPN, already in Phase 2).
  - `acc_fiscal_year` + `acc_period` (12 months, no overlap). The ledger writer checks every journal date: closed month → refused for everyone (POS, documents, manual); soft-locked → only manual journals of users with `accounting.period_override`. The Hub answers such refusals (and unbalanced / unmapped postings) as a normal failed result, so the PC shows the reason.
  - Year-end closing (`accounting.close`): one CLS journal on the last day takes every income / expense account (per branch) to zero against retained earnings (new key `closing.retained_earnings`, account 592); all months closed; next year created. Earlier years must be closed first. Reopen (last closed year only): closing journal reversed, months soft-locked. Balance-sheet balances carry forward by themselves (sums from the start).
  - Accounting page → Fiscal years tab. 1 test (205 in total).
- [x] **Part 2 — statements:** balance sheet, P&L, cash flow, receivables / payables ageing (layouts by the account tree, not by name); A4 prints #41–50.
  - One report shape for all: balance sheet (assets vs equity + liabilities, the unclosed result of the period shown, ties by construction), P&L (income / expenses by second-level account, closing journals left out, optional previous-period column), cash flow (direct, from the treasury movements: opening, in / out by kind, closing), receivables / payables ageing (not due, 1–30, 31–60, 61–90, > 90; credits pay oldest first; from the customer / supplier accounts), trial balance. Per branch where it applies.
  - One A4 print for every report; journal voucher (#41). Accounting page → Statements tab (kind, dates, branch, compare, show, print); Journals tab → print journal. 1 test (206 in total).
  - Later: configurable report layouts (DRE, management report — Phase 8), indirect cash flow.
- [x] **Part 3 — bank reconciliation, VAT settlement, recurring journals, journal import, budgets; exit test.**
  - VAT settlement per month (output and input VAT to 4435, key `vat.settlement`, once per month, not counted by Modelo A). Bank reconciliation: CSV statement import (3 layouts, date format, decimal comma / point), auto-match to the bank account's ledger lines (same amount, ± 5 days), manual match / unmatch, statement vs books difference.
  - Recurring journals (monthly / quarterly / yearly templates, saved from the manual journal screen; the Hub posts due ones every hour, catching up; a refused one stays due and is reported). Journal import from CSV (date; reference; description; account code; debit; credit — one journal per reference; references already imported are listed as duplicates in red and skipped; each journal checked on its own). Budgets (12 months per income / expense account, budget vs actual without closing journals).
  - Accounting page: Settle VAT, Bank reconciliation, Recurring journals, Budgets tabs; import button on Manual journal. 3 tests.
  - **Exit test (2026-11-29):** a year of data → trial balance balances, balance sheet ties (assets = equity + liabilities incl. the unclosed result), bank statement reconciles to zero difference, the year closes to retained earnings (income / expense at zero, next year created) and reopens with the balances back. 208 tests.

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
