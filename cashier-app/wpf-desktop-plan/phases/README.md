# Phases & Modules — work plan

The rebuild split into **11 phases**, done **one by one**. Each phase file lists:
- its modules and features (parity with erp-saas)
- the **improvements** over erp-saas
- the prints, dependencies and decisions needed first
- the exit test

Background: [PLAN.md](../PLAN.md) · [MODULES.md](../MODULES.md) (feature checklist) · [PRINT-DOCUMENTS.md](../PRINT-DOCUMENTS.md) · [AUDIT.md](../AUDIT.md) · specs in [../specs/](../specs/).

**Rule for every module** (PLAN §6.1):
1. Feature inventory from erp-saas
2. Feature spec with the improved flows
3. New ERD
4. Domain + use cases + tests
5. API + live updates
6. Compact, responsive WPF screens
7. All prints
8. Parity check against erp-saas, plus a test at 1280×800 / 1366×768 / 1920×1080

## Overview

| Phase | Name | Modules (MODULES.md #) | Go-live result | Size* |
|-------|------|------------------------|----------------|-------|
| [0](PHASE-00-foundation-done.md) | Foundation | Platform, 1 Company setup, 2 Users & roles, 21 Document engine, 20 (employee core) | Server + clients installed, login with user tiles + PIN, live updates, branding, printing works | XL · 12–16 |
| [1](PHASE-01-products-inventory-done.md) | Products & inventory | 4 Products, 5 Inventory, warehouses & access | Products and stock managed from any PC | L · 8–12 |
| [2](PHASE-02-retail-pos-done.md) | Retail POS + go-live core | 10 Retail POS, customers (basic), posting engine + account mapping, VAT report | **First shop goes live** (pilot) | XL · 14–18 |
| [3](PHASE-03-sales-purchases-done.md) | Sales & purchases | 6 Sales, 8 Purchases, 9 Expenses | Full trading cycle | L · 12–16 |
| [4](PHASE-04-accounting-done.md) | Accounting | 13 Accounting | Complete books, closing | M · 8–10 |
| [5](PHASE-05-restaurant-kitchen-done.md) | Restaurant & kitchen | 11 Restaurant POS, 12 Kitchen | Restaurant goes live | L · 12–16 |
| [6](PHASE-06-finance-done.md) | Finance extensions | 14 Cost centres, 15 Treasury, 16 Fixed assets, 7 Recurring billing | Full finance | XL · 16–22 |
| [7](PHASE-07-hrm-payroll.md) | HRM & payroll | 20 HRM & payroll | Payroll runs and posts | XL · 14–20 |
| [8](PHASE-08-reports-statutory.md) | Reports & statutory | 17 Management, 18 Tax & statutory, 19 Transport, 3 Dashboard (full) | All reports and tax forms | M · 8–12 |
| [9](PHASE-09-hardening-release.md) | Hardening & release | Platform | General release | M · 6–8 |
| [10](PHASE-10-cloud-sync.md) | Cloud sync | Platform | Multi-site, remote access | L · 10–14 |

\*Size = rough **person-weeks** for experienced .NET developers, including tests and prints. Total ≈ **120–165 person-weeks**: about **10–14 months with 3 developers**, or 15–20 months with 2. Confirm after the Phase 0 spike (AUDIT next actions).

## Order and dependencies

```
0 Foundation ─► 1 Products & inventory ─► 2 Retail POS (+ customers, posting, VAT) ══► PILOT GO-LIVE
                                             │
                                             ├─► 3 Sales & purchases ─► 4 Accounting ─► 6 Finance ─┐
                                             ├─► 5 Restaurant & kitchen                            ├─► 8 Reports ─► 9 Release ─► 10 Cloud
                                             └─► 7 HRM & payroll (needs 4 for posting) ────────────┘
```

- Phases 3/5 and 7 can run **in parallel** with a 3-person team, once Phase 2 is done.
- **Pilot:** after Phase 2, one shop runs the new POS **in parallel** with its current system for 2–4 weeks. Daily totals, stock and VAT are compared before switching over.

## Decisions to clear before each phase (from AUDIT Part C + PLAN §8)

| Phase | Decisions / inputs |
|-------|--------------------|
| 0 | UI toolkit (decision 2); Super Admin settings list (D3); hardware sheet (D16); Portuguese source (D19); code-signing certificate (D21); thermal printer spike (D22) |
| 1 | **Costing method** (decision 11); per-branch prices?; weighed items?; central warehouses? |
| 2 | **Mozambique fiscal rules** (D1); POS series format (decision 3); **account mapping defaults** (decision 14); VAT tax codes; shift per till or per cashier |
| 3 | **Payments vs treasury** (decision 12); document life cycles (D14); multi-currency (D29) |
| 5 | Kitchen expected-guests field (replaces hotel occupancy) |
| 7 | Real payslips for testing; IRPS / INSS rules; biometric device models |
| 9 | Licence issuer (D20) |
| 10 | Remote branches (decision 13); cloud sync design |
