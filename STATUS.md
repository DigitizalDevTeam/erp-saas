# ERPPOS (.NET desktop) — status

*Updated 8 December 2026 · branch `pos-only` · plan: [POS-LAN-PLAN.md](POS-LAN-PLAN.md)*

The scope changed on 8 December 2026: the app is now **POS only**: Retail POS, Restaurant POS, the production screen and login, working offline over the LAN and syncing sales to erp-saas. The full ERP (Phases 0–7) is kept on the branch **`archive/full-erp`**.

| Phase (POS-LAN-PLAN §9) | Status |
|---|---|
| P0 Strip down | ✅ Done 2026-12-08 |
| P1 erp-saas sync API (read side) + pairing | ⬜ Next |
| P2 Parity: Retail | ⬜ |
| P3 Parity: Restaurant + Production | ⬜ |
| P4 Sync (write side) | ⬜ |
| P5 Offline and failure drills | ⬜ |
| P6 Release | ⬜ |

## P0, done
- Removed the Accounting, HRM and Purchases modules, plus sales documents, invoices list, billing contracts, sales targets and restaurant reports, and ~20 back-office pages.
- Treasury stays: POS shifts keep their cash sessions there.
- Hub: removed the accounting error middleware and the billing, recurring, stock-check and email schedulers.
- New clean database schema: one migration `PosBaseline` (89 tables), database `erppos_pos`.
- New menu: POS (Retail, Restaurant, Production screen, Shifts, Day summary), Setup, Settings (Server & PCs, printers, backups, audit).
- **This PC opens** setting (Server & PCs page): Menu / Retail POS / Restaurant POS / Production screen. After login the PC opens that screen full screen.
- 178 tests pass; the build has no warnings.

## Known leftovers (cleaned up in later phases)
- The **Setup** menu (products, categories, tables, users, roles) stays until P1 brings master data down from erp-saas.
- `InvoiceService` stays because the POS sale path uses it; review in P2 against erp-saas (cash sale / credit sale).
- Sales-document and billing tables are still in the schema (unused); dropped with the next schema change.
- Unused text keys for removed pages are still in `Strings*.resx`.
- The production screen is still opened through the kitchen launcher; P3 adds a screen-only device mode and the zone choice at pairing.
