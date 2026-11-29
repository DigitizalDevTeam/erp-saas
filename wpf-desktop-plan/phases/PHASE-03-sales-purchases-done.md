# Phase 3 — Sales, Purchases & Expenses

**Goal:** the full trading cycle with professional A4 documents.
**Size:** L · 12–16 person-weeks.
**Before starting:** payments vs treasury (decision 12), **document life cycles** (D14), multi-currency (D29).

## Build order
Decisions taken: payments go through Treasury (decision 12, one money path, already built); one currency (MZN) for now (D29 later); document life cycles below.
- [x] **Part 1 — purchases core (server):** vendors (with supplier ledger), one purchase document model (quotation → proforma → order → goods received → bill → bill credit / debit note), goods received = the only stock-in (lots / serials), bill with VAT input by tax code, supplier payments through Treasury, posting rules (GRNI 428, payable 421, VAT input 4432), Modelo A boxes 05–07 from the ledger.
  - New Purchases module (`pur_`): vendor + supplier account (`pur_vendor_entry`), one document table for all 7 types with lines and taxes per line (prices without VAT), supplier payments with allocations.
  - Life cycle: draft (editable, no number) → issued (numbered from its series: PC, PFC, EC, GRC, FC, NCF, NDF) → closed (fully received / billed / paid) or voided. Conversions per line keep a link; open quantities are calculated (order line − received, received line − billed); over-receiving / over-billing refused. Voids blocked while a later document or a payment depends on it.
  - Goods received → stock through the new `IStockGateway.ReceiveAsync` (unit conversion, lots, expiry, serials), movement type PurchaseReceipt → Dr 261 / Cr 428.
  - Bill issued → Dr 428 at the received cost + price variance (611) for the difference, Dr 623 for service lines, Dr 4432 per tax code (tax base, product), Cr 421 with the supplier as party; credit note the other way; void reverses. Supplier payment (Treasury movement kind 12) → Dr 421 / Cr bank, allocated to bills (given or oldest first), extra = advance; voiding a payment reopens its bills.
  - Modelo A: box 06 = input VAT on stock products, 07 = other, from the ledger (typed values still override). Seed now adds new chart accounts on existing databases (623).
  - Permissions `purchases.view`, `purchases.manage`, `purchases.pay`. 2 end-to-end tests (196 in total). Checked on MySQL: tables, seed, mapping.
  - Later: fixed-asset purchases (box 05, Phase 6), purchase returns of goods on a credit note, landed costs.
- [x] **Part 2 — purchases screens + prints** (#12–#19).
  - Desktop **Purchases** page (Accounting group): documents list (type / dates / search) with an editor below — supplier, dates, supplier reference, warehouse for goods received, lines (product or free text, qty, unit, cost, discount, tax, lot), live totals; Save draft, Issue (saves first), Convert to the next type (open quantities), Void (reason), Print. Suppliers tab (editable table with balance and overdue). Payments tab (supplier → open invoices → account, amount, date, reference → Pay; list with void).
  - One A4 layout for all 7 types (supplier block, lot column on goods received, VAT per rate, totals, signature lines on goods received; drafts / voided marked). EN / PT.
  - Later: supplier statement print (#10 style), serial entry on goods received lines, golden-file print tests.
- [x] **Part 3 — sales documents (server):** customers (full), one sales document model (quotation → proforma → proposal → invoice → delivery note → credit note), state machine, stock on delivery / invoice, customer receipts with allocation, credit notes, posting rules.
  - `sal_document` / `_line` / `_tax` for all 6 types (prices with or without VAT per line, product price / taxes by default), draft → issued (OR, FP, PR, FT, GR, NC series) → closed / voided; conversions per line with open quantities (delivery ↔ invoice); credit limit checked when an invoice is issued.
  - Stock: a delivery note takes the goods; an invoice takes them when it delivers now (not for lines that came from a delivery note); a credit note can bring them back against the document they left with (same cost); voids reverse the exact movements.
  - Books (posting hook): invoice → Dr 411 (customer as party) / Cr revenue per line / Cr 4433 per tax code with base; credit note the other way; void reverses; cost of goods from the stock movements. Customer receipts (Treasury kind 13) → Dr bank / Cr 411, allocated to invoices (given or oldest first), credit notes reduce what's owed on their invoice; voiding a receipt reopens. Customer entries of documents now feed the same account the POS uses (balance, overdue, credit limit) — the POS-only rule no longer books them twice.
  - A4 prints for all types (delivery note without prices, signatures) and the customer statement (#10). Permissions `sales.view`, `sales.manage`, `sales.receive`. 3 tests (199 in total). Migration checked on MySQL.
- [x] **Part 4 — sales screens + prints** (#1–#10), statements.
  - Desktop **Sales** page (Accounting group): documents list + editor (customer, dates, customer reference, warehouse, "goods go now" / "goods come back", lines with product or free text, price with or without VAT, discount, tax or the product's own), Save draft, Issue, Convert, Void, Print. Receipts tab (customer → open invoices → account, amount → Receive; list with void). Statements tab (running balance, overdue, print).
  - Later: refund slip (#8), shipping label (#2), email from the document (part 6).
- [x] **Part 5 — expenses** (categories mapped to accounts, vouchers #20, payments) and other income.
  - Expense categories; each can have its own account (new mapping key `expenses.expense`, override per category; default 623). Expenses (DSP series): date, category, description, amount, VAT code, supplier, reference; paid now from a treasury account (money out) or owed to the supplier (supplier account + Cr 421). Posting: Dr category account, Dr 4432 (Modelo A box 07), Cr bank / payable; void reverses. Expense voucher A4 (#20). Purchases page → Expenses tab (form, categories, list with print / void). 1 test (200 in total).
  - Other income: Treasury receipts (RT, account 788) cover it for now; income categories like expense ones later if needed.
- [x] **Part 6 — email outbox, sales targets; exit test.**
  - **Email (Hub outbox):** SMTP settings in Settings → Email (password encrypted at rest with the Hub's data-protection keys, never sent back to PCs), test button, outbox list with status / error / retry. Messages are saved first and sent by the Hub every 30 s with back-off (1, 5, 15, 60 min, then failed). Email buttons on sales documents, statements and purchase documents (PDF attached).
  - **Sales targets:** monthly target per branch or for the whole company vs actual net sales (POS + invoices − returns − credit notes), Sales page → Targets tab.
  - **Exit test (2026-11-29):** quotation → proforma → invoice → partial payment → credit note with AR 428, VAT 128 (= Modelo A box 02), stock back, trial balance balanced; PO → goods received (lot) → bill at a different price → payment with GRNI at zero, price variance and AP right (PurchaseTests). 204 tests. Golden-file print tests not done yet (moved to Phase 9).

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
