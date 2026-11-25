# Phase 2 — Retail POS + go-live core → PILOT

**Goal:** a shop can sell on several tills (online and **offline**), with correct stock, correct books and the monthly VAT return. Ends with the **pilot shop** running in parallel for 2–4 weeks.
**Specs:** PLAN §3.3 (offline), §3.4 (document types and series), [ACCOUNTING](../specs/ACCOUNTING.md), [LOGIN-POS-SECURITY](../specs/LOGIN-POS-SECURITY.md), [PRODUCTS-INVENTORY](../specs/PRODUCTS-INVENTORY.md) §3.5/3.7. **Size:** XL · 14–18 person-weeks.
**Before starting:** **Mozambique fiscal rules** (D1), POS series format (decision 3), **account mapping defaults** (decision 14), VAT tax codes, shift per till or per cashier.

## Module 10 — Retail POS
- [ ] POS screen: landscape and narrow layouts, touch + barcode, quick product grid, search, park/recall cart
- [ ] **Payment modal:** document type (cash sale / credit sale / internal consumption) + payment methods (configurable; mixed payments), tip, cash received/change, credit terms. Rules: internal = cost price + no payment, credit = customer + limit.
- [ ] **Own prefix + series per document type and till** (#PDV, #CRD, #INT)
- [ ] Shifts (open / close, X/Z), cash in / drop / cash-out expense, day close per branch
- [ ] Returns / refunds, voids, discounts, negative stock with **approval dialog**; permission matrix (LOGIN-POS-SECURITY §3.5)
- [ ] Warehouse picker for shortages (PRODUCTS-INVENTORY §3.7)
- [ ] **Offline:** cache (products, prices, users + PIN hashes, managers, cost prices for internal use), sale queue, own series, upload, **offline sales review** (D13)
- [ ] POS → invoice
- [ ] POS audit (through `iam_audit`)

## Go-live core (moved into Phase 2, AUDIT D4/D5/D9)
- [ ] **Customers (basic):** name, NUIT, contacts, price level, **credit limit**, customer credit ledger
- [ ] **Invoice entity** (created from POS and credit sales; full sales screens come in Phase 3)
- [ ] **Chart of accounts (seeded PGC)** + **posting engine** + **Account Mapping screen** + mapping check
- [ ] Payment methods ↔ accounts, tax codes ↔ VAT accounts
- [ ] Journal dimensions (branch, cost centre columns) from day one
- [ ] Perpetual stock posting (COGS) if decision 11 says so
- [ ] **VAT Modelo A** + tax summary (#58, #49) from ledger tax lines

## Improvements over erp-saas
Locked series instead of `max + 1`; payment methods as data; no AR plug; VAT posted by tax code; offline that actually queues and reviews; approvals record the approver.

## Prints
\#21 POS receipt (80 mm, per document type), #23 re-print (marked copy), #25–27 shift / EOD / cash slips (80 mm), #11 customer receipt re-print, #49 tax summary, #58 VAT Modelo A (A4).

## Exit test
3 tills sell at once (no duplicate numbers). One till goes offline, sells 20 sales, comes back, uploads, and the review list shows the shortages. Credit sale above the limit → approval. Shift Z matches the payments. Trial balance balances. VAT Modelo A matches the sales. **Pilot shop runs in parallel for 2–4 weeks** with matching daily totals.
