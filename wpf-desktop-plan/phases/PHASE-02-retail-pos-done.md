# Phase 2 — Retail POS + go-live core → PILOT

**Status:** done 2026-11-29, except the offline till, which moved to Phase 9 (the shops run a LAN server).

**Goal:** a shop can sell on several tills (online and **offline**), with correct stock, correct books and the monthly VAT return. Ends with the **pilot shop** running in parallel for 2–4 weeks.
**Specs:** PLAN §3.3 (offline), §3.4 (document types and series), [ACCOUNTING](../specs/ACCOUNTING.md), [LOGIN-POS-SECURITY](../specs/LOGIN-POS-SECURITY.md), [PRODUCTS-INVENTORY](../specs/PRODUCTS-INVENTORY.md) §3.5/3.7. **Size:** XL · 14–18 person-weeks.
**Before starting:** **Mozambique fiscal rules** (D1), POS series format (decision 3), **account mapping defaults** (decision 14), VAT tax codes, shift per till or per cashier.

## Progress (build order)
- [x] **Part 1 — sales core (server):**
  - New Sales module (`sal_` / `pos_` tables). Rules from erp-saas `PosController::store`, with the plan's fixes.
  - **Documents:** cash sale #PDV (mixed payments, change from cash only, references for card / mobile), credit sale #CRD (named customer; over the limit or with overdue invoices → "pos.credit.over_limit"), internal consumption #INT (valued at average cost, no tax, no payment), return #DEV (share of the original line, same lots and cost back; refund in cash or credit to the account).
  - **Numbering:** per document type + till + year with the till number in the prefix (`#PDV1-00001`, decision 3), under a row lock. Tills are registered on first use; branch and warehouse set in POS setup.
  - **Prices:** branch price overrides the product price (decision 15), customer price level (percent / amount, erp-saas), options keep their price; price change → "pos.price.override".
  - **Discounts:** line + cart (spread over lines); above the limit (default 10 %, erp-saas) → "pos.discount.over_limit".
  - **Tax per line and per code** (inclusive or exclusive prices; rounding kept on the last tax).
  - **Stock** through the consumption resolver (options, kits, recipes) via a new Inventory gateway; short stock → "pos.stock.negative"; voids reverse the exact movements.
  - Customers (NUIT, credit limit and days, price level), customer account ledger with outstanding / overdue; seeded payment methods (cash, card, M-Pesa, e-Mola, transfer, credit) and the walk-in customer.
  - A sale sent twice (same client order id) is saved once (retries, offline upload).
  - 13 tests (173 in total). Checked live on MySQL: #PDV1-00001, #CRD1-00001/2, #INT1-00001 (voided), #DEV1-00001; stock and ledger match.
- [x] **Part 2 — POS screen:**
  - **Own full-screen window** (as erp-saas): no sidebar; top bar with till, clock, user, Back office (keeps the POS open) and Exit POS. One window per PC; it closes on logout. Branch type decides the mode: retail, restaurant or both (switch shown; restaurant screens come in Phase 5).
  - Product tiles by POS category, search, barcode scan (incl. box barcodes and weighed EAN-13 "2" labels: 6-digit code + grams).
  - Variants and options picker; cart with qty, line and cart discount; park / recall; walk-in or named customer (quick new customer); balance shown for credit customers.
  - Payment panel: cash / credit / internal, mixed payments, quick amounts, tip, change; the server asks for a manager (discount, price, credit, negative stock) and the till sends the approval and retries.
  - **Warehouse picker (PRODUCTS-INVENTORY §3.7):** before a line goes in, the Hub checks every selling warehouse of the till's branch with the same resolver as the deduction (options, kits, recipes). Zone source or the till's warehouse has enough → straight in; else the picker shows each warehouse with "can sell" and the limiting component, pre-selects the best one, applies to this line only (or "rest of this order"); none enough → sell anyway, the manager approves negative stock at payment. Lines from another warehouse show a tag and keep their own warehouse.
  - Tills: a new till goes to the main branch with its first selling warehouse; a till's warehouse must belong to its branch (found a till with mixed branch/warehouse in the dev data).
  - 80 mm receipt per document type (printed straight away or previewed, per the PC's receipt slot), re-print marked "2ª VIA"; today's sales with re-print, void and return.
  - Panels are solid cards and lock the screen behind them. EN/PT strings. 15 Sales tests.
  - Later: "Request transfer" from the picker, live low/out badges on tiles (SignalR), narrow layout.
- [x] **Part 3 — shifts and cash:**
  - **Treasury module (`trs_`), one money path (decision 12):** money accounts (cash / safe, bank, mobile money, till drawers) and one movement table that is the only thing moving a balance. Receipts RT, payments PT and transfers TT (cash accounts can't go below zero); statement with running balance. Back-office **Treasury** page: accounts with balances, statement, receipt / payment / transfer.
  - **A shift is a cash session on the till's drawer** (one per till, other cashiers join; decision 15). Open with a float (the drawer's balance is suggested; a different float is recorded as an adjustment, never hidden); cash in (optionally from another account), cash drop (optionally into the safe / bank), expense from the drawer; X report; counted close (Z) — a difference needs a reason and is posted as over / short, so the drawer always holds what was counted.
  - **Day close per branch:** refused while a shift is open (erp-saas closed them silently with "counted = expected"); after it, no new shift or sale for that day until a manager reopens it.
  - **Sales:** no sale without an open shift; cash goes to the drawer, card / mobile / transfer to the payment method's account; refunds and voids give the money back from the drawer open now.
  - Prints: #25 shift X / Z, #26 end of day (80 mm, EN / PT). #27 cash slip: the moves are listed on the X / Z.
  - POS screen: open-shift panel (blocks selling), shift panel (cash in / drop / expense, X print, close Z with count and live difference), end of day. Back-office **POS setup** page: payment methods with their money account, tills (branch, warehouse), discount limit and walk-in customer.
  - Permissions `pos.day.close`, `treasury.view`, `treasury.manage`. 18 Sales tests (178 in total). Checked live: #TUR00001 (float 1 000, sale, drop 300, expense 25 → expected 725, counted 725), #TUR00002 opened with the suggested 725; RT00001 / TT00001 / PT00001, overdraw of the safe refused.
  - Later: cash slip print per move, denominations count, blind count option, shift handover between cashiers.
- [x] **Part 4 — accounting core:**
  - New Accounting module (`acc_`): chart of accounts (seeded condensed PGC-NIRF, classes 1–8, names per language in their own table), journals + lines (one ledger: debit or credit per line, branch / cost centre / party / tax code + tax base / product on each line), account mapping, journal counter.
  - **Posting engine as a save hook:** every save that adds POS documents, stock movements, money movements or customer entries gets balanced journals in the same transaction; no module picks an account. Each record posts against its own counter account, so journals balance by construction; a POS document's money side and revenue side meet in the POS clearing account (459), netted inside the journal. A journal that doesn't balance or hits a header / inactive account is refused (the save fails), never plugged.
  - Rules: POS sale (cash / card / mobile into their money accounts; card without a money account → 133 payment clearing; credit → 411 with the customer as party; revenue per line, VAT per tax code with tax base, tips 451), return and void (reverse their share), internal consumption (expense at cost, no revenue), stock (receipt → 261 / 428, loss 681, count ± 781 / 683, transfer via 262, cost of goods sold 611 on every sale movement — perpetual, decision 11), treasury (cash in / drop paired or via 132, till expense 621, receipts 788, payments 688, over / short 782 / 682).
  - **Account mapping:** 27 keys grouped by area with a company account each (seeded), overrides per product / category / warehouse / branch / payment method / tax code / money account (most specific wins). Mapping check: missing keys and clearing accounts not at zero.
  - Manual journals (balanced, no control accounts, opening-balance flag) and their reversal; journals from documents are reversed only by voiding the document.
  - Reports: trial balance (opening / period / closing, per branch), account ledger with running balance. Journal numbers POS / INV / TRS / GEN / OPN + 6 digits from one atomic counter.
  - Desktop **Accounting** page: trial balance (double-click → ledger), ledger (double-click → journal), journals with lines and reversal, manual journal entry, chart of accounts, account mapping with overrides and the check. EN / PT. Permissions `accounting.view`, `accounting.manage`, `accounting.journal`.
  - 11 tests (10 in-memory + 1 on real MySQL, opt-in with `ERPPOS_TEST_DB`); 192 in total. Checked on MySQL: INV000001, POS000002 (sale), POS000003 (void), trial balance balanced, clearing at zero.
  - Later: cost centres (Phase 6), period lock / fiscal years (Phase 4), report layouts (balance sheet, P&amp;L, DRE — Phase 4/8), restaurant kitchen loss as its own account (now inside cost of goods sold), posting of sales made before the module existed.
- [~] **Part 5 — offline till (moved to Phase 9):** local cache (products, prices, users + PIN hashes, managers, costs), sale queue with the till's own series, upload, offline sales review (shortages).
  - **Deferred (2026-11-29, owner's decision):** the pilot shops run a LAN server, so tills work online. The server side is already ready for it (a sale sent twice with the same client order id is saved once). Pick up before shops with unreliable networks, or in Phase 9.
- [x] **Part 6 — invoices and VAT:** invoice entity from POS / credit sales, POS → invoice, VAT Modelo A + tax summary from ledger tax lines, POS audit; exit test.
  - [x] **VAT Modelo A + tax summary (#58, #49):** read from the ledger tax lines (tax code + tax base on the VAT output accounts), net of returns and voids, so the return always matches account 4433. Boxes 01–03 calculated (03 = 0 % sales unless typed), 04–10 / 16 / 19 typed until purchases exist, 11–21 same arithmetic as erp-saas. A4 prints, Accounting → VAT return tab. Box wording to confirm with the accountant.
  - [x] **Invoices:** FT issued with every credit sale, FR for a cash sale on request (named customer, not walk-in); one per document, customer name / NUIT / address kept as issued; no postings of its own (the sale posted); voided with its sale. A4 print (#1 style) with lines, VAT per rate and due date. POS today's sales → invoice button (customer on the cart); back-office **Invoices** page with re-print.
  - [x] **POS audit:** voids, returns, discounts / credit / negative stock that needed a manager, with who did and who approved (Invoices page → POS audit).
  - [x] Exit test, online part (several tills at once without duplicate numbers, credit above the limit → approval, shift Z = payments, trial balance balanced, VAT Modelo A = sales) as xunit tests. The offline 20 sales part moves to Phase 9 with part 5. Later: credit notes for returns of invoiced sales (Phase 3).

## Module 10 — Retail POS
- [x] POS screen: landscape and narrow layouts, touch + barcode, quick product grid, search, park/recall cart
- [x] **Payment modal:** document type (cash sale / credit sale / internal consumption) + payment methods (configurable; mixed payments), tip, cash received/change, credit terms. Rules: internal = cost price + no payment, credit = customer + limit.
- [x] **Own prefix + series per document type and till** (#PDV, #CRD, #INT)
- [x] Shifts (open / close, X/Z), cash in / drop / cash-out expense, day close per branch
- [x] Returns / refunds, voids, discounts, negative stock with **approval dialog**; permission matrix (LOGIN-POS-SECURITY §3.5)
- [x] Warehouse picker for shortages (PRODUCTS-INVENTORY §3.7)
- [~] **Offline (moved to Phase 9):** cache (products, prices, users + PIN hashes, managers, cost prices for internal use), sale queue, own series, upload, **offline sales review** (D13)
- [x] POS → invoice
- [x] POS audit (through `iam_audit`)

## Go-live core (moved into Phase 2, AUDIT D4/D5/D9)
- [x] **Customers (basic):** name, NUIT, contacts, price level, **credit limit**, customer credit ledger
- [x] **Invoice entity** (created from POS and credit sales; full sales screens come in Phase 3)
- [x] **Chart of accounts (seeded PGC)** + **posting engine** + **Account Mapping screen** + mapping check
- [x] Payment methods ↔ accounts, tax codes ↔ VAT accounts
- [x] Journal dimensions (branch, cost centre columns) from day one
- [x] Perpetual stock posting (COGS) if decision 11 says so
- [x] **VAT Modelo A** + tax summary (#58, #49) from ledger tax lines

## Improvements over erp-saas
Locked series instead of `max + 1`; payment methods as data; no AR plug; VAT posted by tax code; offline that actually queues and reviews; approvals record the approver.

## Prints
\#21 POS receipt (80 mm, per document type), #23 re-print (marked copy), #25–27 shift / EOD / cash slips (80 mm), #11 customer receipt re-print, #49 tax summary, #58 VAT Modelo A (A4).

## Exit test
3 tills sell at once (no duplicate numbers). One till goes offline, sells 20 sales, comes back, uploads, and the review list shows the shortages. Credit sale above the limit → approval. Shift Z matches the payments. Trial balance balances. VAT Modelo A matches the sales. **Pilot shop runs in parallel for 2–4 weeks** with matching daily totals.
