# Phase 3 — Sales, Purchases & Expenses

**Goal:** the full trading cycle with professional A4 documents.
**Size:** L · 12–16 person-weeks.
**Before starting:** payments vs treasury (decision 12), **document life cycles** (D14), multi-currency (D29).

## Build order
Decisions taken: payments go through Treasury (decision 12, one money path, already built); one currency (MZN) for now (D29 later); document life cycles below.
- [ ] **Part 1 — purchases core (server):** vendors (with supplier ledger), one purchase document model (quotation → proforma → order → goods received → bill → bill credit / debit note), goods received = the only stock-in (lots / serials), bill with VAT input by tax code, supplier payments through Treasury, posting rules (GRNI 428, payable 421, VAT input 4432), Modelo A boxes 05–07 from the ledger.
- [ ] **Part 2 — purchases screens + prints** (#12–#19).
- [ ] **Part 3 — sales documents (server):** customers (full), one sales document model (quotation → proforma → proposal → invoice → delivery note → credit note), state machine, stock on delivery / invoice, customer receipts with allocation, credit notes, posting rules.
- [ ] **Part 4 — sales screens + prints** (#1–#10), statements.
- [ ] **Part 5 — expenses** (categories mapped to accounts, vouchers #20, payments) and other income.
- [ ] **Part 6 — email outbox, sales targets; exit test.**

## Module 6 — Sales
- [ ] Customers (full): addresses, contacts, price levels, credit, statements
- [ ] **One sales document model:** quotation → proforma → proposal → invoice → delivery note → credit note. Conversions are links, with a state machine per type.
- [ ] Customer receipts / payments, allocation to invoices, customer credit, refunds
- [ ] Revenue (other income), branch sales targets
- [ ] Email documents (Hub outbox)

## Module 8 — Purchases
- [ ] Vendors
- [ ] **One purchase document model:** purchase quotation → purchase proforma → purchase order → **goods received** (the only stock-in) → bill → bill credit note / debit note
- [ ] Supplier payments, purchase commitments
- [ ] Lots and serials captured at goods received

## Module 9 — Expenses
- [ ] Expense categories (mapped to accounts), expenses, expense records, payments
- [ ] No project / task fields (D24)

## Improvements over erp-saas
One document model instead of copied tables per type; statuses and paid amounts calculated, not edited; VAT and AR/AP posted correctly with no plugs; goods received is the only stock-in (no double stock from legacy flags).

## Prints (A4)
\#1 invoice, #2 shipping, #3 quotation, #4 proposal, #5 proforma, #6 delivery note, #7 credit note, #8 refund slip, #10 statement, #12 purchase order, #13 bill, #14, #15 purchase quotation, #16 purchase proforma, #17 goods received, #18 debit note, #19 bill credit note, #20 expense voucher.

## Exit test
Quotation → proforma → invoice → partial payment → credit note, with correct AR, VAT and stock. PO → goods received (lots) → bill → payment with correct GRNI / AP. All prints pass golden-file tests.
