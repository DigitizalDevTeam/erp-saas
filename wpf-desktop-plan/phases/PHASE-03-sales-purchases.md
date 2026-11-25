# Phase 3 — Sales, Purchases & Expenses

**Goal:** the full trading cycle with professional A4 documents.
**Size:** L · 12–16 person-weeks.
**Before starting:** payments vs treasury (decision 12), **document life cycles** (D14), multi-currency (D29).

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
