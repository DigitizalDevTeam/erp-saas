# Plan Audit v2 — Deep Dive: Gaps, Blockers & Issues

Deep audit of [PLAN.md](PLAN.md), [MODULES.md](MODULES.md) and [PRINT-DOCUMENTS.md](PRINT-DOCUMENTS.md) as they stand now, checked against the `erp-saas` code on 2026-11-25.

The plan audited is:
- **option C** (one MariaDB on the server PC, all PCs live through the Hub, offline queue on POS tills only)
- **HRM included**
- **document printing and kitchen/bar tickets included**

The work is split into phases in **[phases/](phases/README.md)**.

**Severity:**
- 🔴 **Blocker**: the phase named can't start or can't go live until it's solved.
- 🟠 **Gap**: missing from the plan; it costs rework if found late.
- 🟡 **Issue**: risk or inconsistency to keep an eye on.
- ✅ **Fixed**: corrected in the plan during this audit.

---

## Part A — Findings from audit v1 (full-offline design)

| v1 finding | Status |
|-----------|--------|
| B1 Receipts | ✅ Resolved: all documents printed through Windows printers ([PRINT-DOCUMENTS.md](PRINT-DOCUMENTS.md)) |
| B2 SQLite decimals | ✅ Resolved: MariaDB `DECIMAL` (POS cache uses integer minor units) |
| B3 Sync cursor skips rows | ✅ Resolved for LAN (no pull sync). Returns only in Phase 10 cloud sync. |
| B4 HRM `Employee` dependency | ✅ Resolved: HRM included, employee core in Phase 0 |
| B5 Mozambique fiscal rules | 🔴 Still open → **D1** below |
| B6 Open decisions | 🔴 Decision 2 (UI stack) and 3 (POS series format) still open → **D2** |
| B7 Super Admin global settings | 🔴 Still open → **D3** |
| G1 Scheduled jobs, G7 Hub trusts clients, G8 LAN HTTPS, G9 version mismatch, G11 files, G14 email, G17 admin rights | ✅ Designed in PLAN |
| G2 Accounting after POS | ✅ Posting engine moved to Phase 2 |
| G3 Document life cycle | 🟠 Still open → **D14** |
| G4–G6 offline sync problems | ✅ Gone with option C (POS-only rules in PLAN §3.3) |
| G10 Kitchen orders | ✅ Resolved: Production screen + tickets ported (PLAN §3.2a) |
| G12 Statutory exports, G13 licence issuer, G15 language, G16 estimate | 🟠 Still open → **D12, D20, D19, D23** |
| I1–I8 | Carried into the relevant new findings |

---

## Part B — Deep-dive findings

### Summary

| # | Finding | Sev. | Phase hit |
|---|---------|------|-----------|
| D1 | Mozambique fiscal rules / software certification unknown | 🔴 | 2 |
| D2 | Decisions 2 (UI stack) and 3 (POS series format) open | 🔴 | 0 / 2 |
| D3 | Super Admin global settings (`created_by = 1`) have no home | 🔴 | 0 |
| D4 | Phase 2 POS needs **customers + credit ledger + invoice**, but they're in Phase 3 | 🔴 ✅ | 2 |
| D5 | A shop live at Phase 2 must file **monthly VAT**, but VAT Modelo A is in Phase 8 | 🔴 ✅ | 2 |
| D6 | **Hotel code inside POS** ("charge to room", folio) and kitchen plans (hotel occupancy) | 🔴 ✅ | 2 / 5 |
| D7 | **Stock costing / COGS** method not defined | 🔴 | 1 |
| D8 | erp-saas numbering is `max + 1`, which gives **duplicate numbers** with several tills online | 🔴 | 0 |
| D9 | Journal lines need **dimension / cost-centre columns** from Phase 2, but cost centres come in Phase 6 | 🟠 ✅ | 2 |
| D10 | **Payments vs treasury receipts**: two ways to record money, decided in different phases | 🟠 | 3 |
| D11 | **Multi-branch at different sites** can't share one LAN server | 🟠 | 0 |
| D12 | Statutory exports (Excel/XML, SAF-T) not designed | 🟠 | 2 / 8 |
| D13 | Offline POS gaps: cash in/drop, manager overrides, customers, cost prices, till clock | 🟠 | 2 |
| D14 | Document life cycle (draft / posted / void) not written per document | 🟠 | 3 |
| D15 | **Branch-level access control** (`canAccessBranchForPos`) not in the plan | 🟠 | 0 |
| D16 | No **hardware minimums** (server PC, tills, printers, network) | 🟠 | 0 |
| D17 | One Hub process for everything: heavy reports can slow the tills | 🟠 | 0 / 8 |
| D18 | Schema upgrades: no automatic **backup before migration**, no rollback | 🟠 | 0 |
| D19 | **Portuguese text**: erp-saas has only `lang/en`; source of PT strings unknown | 🟠 | 0 |
| D20 | Licence issuer still undefined | 🟠 | 9 |
| D21 | **Code signing** missing: unsigned installer, service and updates get blocked by SmartScreen/antivirus | 🟠 | 0 / 9 |
| D22 | Thermal printing as page images: speed, quality, cash drawer support unproven | 🟠 | 0 / 2 |
| D23 | No estimate, team size or pilot / parallel-run plan | 🟠 ✅ | now |
| D24 | Expenses carry **project / task** fields (Project excluded) | 🟡 ✅ | 3 |
| D25 | SignalR messages are not durable; screens must refetch after reconnect | 🟡 | 0 |
| D26 | MariaDB must listen on **localhost only** (not stated) | 🟡 ✅ | 0 |
| D27 | Licences: QuestPDF revenue limit, MariaDB GPL notice | 🟡 | 0 |
| D28 | POS peripherals beyond scanner and printer (scales, customer display, card terminal) not checked | 🟡 | 2 |
| D29 | Multi-currency appears only in treasury (`exchange_rate`); rules elsewhere unknown | 🟡 | 6 |
| D30 | Custom fields need dynamic WPF forms | 🟡 | 0 / 3 |

### 🔴 Blockers

**D1 — Mozambique fiscal rules / certification.**
Invoice and receipt series (per till? per year?), whether the software must be **certified**, required fields and QR code, re-print marks ("2ª via"), cancellations, and SAF-T export. The numbering design (PLAN §3.4), receipt layouts (Talão, Factura) and VAT report all depend on this.
→ Get a written answer from an accountant or the AT **before Phase 2 starts**.

**D2 — Open decisions 2 and 3.**
- Decision 2 (.NET 10 + WPF + MaterialDesign) blocks Phase 0.
- Decision 3 (POS series format, e.g. `#PDV2-00008`) blocks Phase 2 and waits for D1.

**D3 — Super Admin global settings.**
`Utility` reads defaults from `settings where created_by = 1` and `settingsById(1)`: formats, email, storage, templates and more.
→ Phase 0 task: list every such key and move it to company settings or built-in defaults.

**D4 — Phase 2 POS depends on Phase 3 items.** ✅ *Fixed in phases.*
- The **Credit Sale** document type needs **customers, credit terms and the customer credit ledger** (`CustomerCreditService`).
- **POS → invoice** (`PosToInvoiceService`) needs the **invoice** entity and its posting.
- All three were planned for Phase 3.
→ **Moved to Phase 2:** customers (basic + credit limit), customer credit ledger, invoice entity created from POS. The full sales cycle stays in Phase 3.

**D5 — VAT filing from the first month.** ✅ *Fixed in phases.*
A shop that goes live after Phase 2 must file monthly VAT. VAT Modelo A and the tax summary were planned for Phase 8.
→ **Moved to Phase 2:** VAT Modelo A (#58) and tax summary (#49). IRPS reports go live with payroll in Phase 7.

**D6 — Hotel code inside included modules.** ✅ *Fixed in plan and phases.*
- **POS:** `PosController` has *charge to room* (`hotel_charge_enabled`, `hotel_folio_id`, `HotelPosChargeService`, `shouldSkipPosInvoiceForHotelRoom`), and the restaurant POS has the room-folio selector.
- **Kitchen:** production plans have *refresh occupancy* (`KitchenOccupancyService`), which takes guest counts from hotel bookings.
→ Do **not** port charge-to-room. Kitchen production plans use a **manual expected-guests field** instead of hotel occupancy.

**D7 — Stock costing and cost of goods sold (COGS) not defined.**
- erp-saas uses the product `purchase_price` (one cost per product) in kitchen costing, recipe cost, internal consumption and losses.
- It also uses **FIFO** by batch lot (`BatchLotDeductionService`, `InvoiceSaleDeductionService`).
- The plan never says how stock is valued or what COGS journal is posted. **Internal consumption at cost** (PLAN §3.4) and stock value reports depend on it.
→ Decide before Phase 1:
  - (a) keep erp-saas behaviour: product cost price + FIFO lots, or
  - (b) moving weighted average.

  Write the COGS posting rule into the posting engine design (Phase 2).

**D8 — Duplicate document numbers.**
erp-saas numbers documents with `max(pos_id) + 1` per type (`invoicePosNumber`). Two tills saving at the same moment can get the **same number**.
→ In the Hub, numbers come from the **Document Series** row, locked (`SELECT … FOR UPDATE`) inside the posting transaction. Add a unique index on (type, series, number). It's a Phase 0 platform item.

### 🟠 Gaps

**D9 — Dimensions on journal lines from Phase 2.** ✅ *Fixed in phases.*
`DimensionPostingService` and `JournalLineDimension` tag journal lines with cost centres and dimensions. Cost centres arrive in Phase 6, but POS/sales journals are posted from Phase 2. Adding the columns later means back-filling.
→ The journal-line schema has **dimension / cost-centre columns from Phase 2** (nullable). Phase 6 fills them.

**D10 — Payments vs treasury receipts.**
erp-saas has invoice/bill **payments** (Phase 3) *and* a full **Treasury** (receipts, payment requests, batches, cash sessions; Phase 6) that also records money in and out. POS shifts and treasury cash sessions both count cash (old I7).
→ Before Phase 3, write down the single path:
- *Which record moves the bank/cash balance?*
- *How does a POS shift feed a treasury cash session?*

Otherwise Phase 6 reworks Phase 3.

**D11 — Branches at other sites.**
erp-saas is multi-branch (`Branch`, `pos_type`, branch access). The desktop plan has one server on one LAN. A branch in another town can't reach it.
→ State the options:
- (a) one install per site until cloud sync (Phase 10)
- (b) a site-to-site **VPN** so the remote branch is "on the LAN"
- (c) a later remote-PC mode over the internet

Decide before selling to multi-site customers.

**D12 — Statutory exports.**
VAT, IRPS and IRPC forms may have to be submitted as files (Excel/XML), and SAF-T if D1 says so. General import/export is excluded, but these exports are **legal outputs** of module 18.
→ Design each with its report: VAT in Phase 2, the rest in Phases 7–8.

**D13 — Offline POS gaps** (PLAN §3.3 additions):
- **Cash in / cash drop offline:** queue them like sales.
- **Manager overrides offline** (void, cancel, discount above limit, "Manager password required to cancel order"): cache **manager PINs** (BCrypt) with the cashier cache.
- **Credit sale offline:** the cache has no customers. Either cache customers with credit limits, or **block Credit Sale offline** (recommended, simpler).
- **Internal consumption offline** needs **cost prices** in the cache. Allow it only for users with that permission.
- **Till clock:** offline sales use the till's clock. The Hub checks till time on each connection and flags sales with impossible dates (future, closed period).
- **Kitchen batch shortage check** (`checkShortages`) can't run offline. Accept and flag it in the offline review.

**D14 — Document life cycle.**
For each document type, write down the states (draft → issued/posted → partly paid → paid → void/credited), what can be edited in each state, and which fields are *calculated* (status, paid amount) rather than edited. → Phase 3 design note.

**D15 — Branch-level access.**
erp-saas limits users to branches (`User::branches`, `filterBranchIdsForPosAccess`, `canAccessBranchForPos`, used by the production screen and POS). The plan only covers roles and permissions.
→ Add **user ↔ branch access** to Phase 0 and enforce it in the Hub.

**D16 — Hardware minimums.**
The plan has no specs for:
- **Server PC:** CPU, RAM (MariaDB + Hub + PDF rendering), SSD, UPS, wired Ethernet
- **Tills:** Windows 10/11 x64, RAM, touch screen
- **Printers:** 80 mm with Windows driver and drawer kick
- **Network:** switch, Wi-Fi quality

→ Write a one-page hardware sheet in Phase 0, and test the minimum spec in Phase 9.

**D17 — Hub load.**
One Hub process serves POS sales, back-office screens, PDF rendering, scheduled jobs and heavy reports. erp-saas `ReportController` alone is 5,409 lines of queries. A big report must not slow a till sale.
→ Run heavy reports and exports as **background jobs** with progress, give POS endpoints priority, and add query timeouts. Tune MariaDB for a desktop-class PC.

**D18 — Schema upgrades.**
Each app update may change the database. → The Hub **always backs up before applying migrations**, applies them in one go, and refuses to start a half-migrated database. A failed update restores the backup.

**D19 — Portuguese text.**
erp-saas has only `lang/en`. It's unknown where Portuguese UI text comes from (database languages via `LanguageController`?).
→ Phase 0: find the translation source and set up `.resx` (PT/EN). Retro-fitting later touches every screen.

**D20 — Licence issuer.**
The Hub holds a licence, but nothing creates licences (Super Admin is excluded). → Build a small separate licence tool or server before Phase 9.

**D21 — Code signing.**
An unsigned `ERPPOS-Setup.exe`, Windows service and auto-update are often blocked or quarantined by SmartScreen and antivirus, especially when they open firewall ports.
→ Buy a **code-signing certificate** and sign the installer, executables and update packages from the first pilot build.

**D22 — Thermal printing.**
The plan prints receipts as page images through the Windows driver. On some 80 mm printers that's slow or blurry. "Open drawer on print" depends on the driver.
→ Phase 0 spike: test 2–3 common printer models (e.g. Epson TM-T20, Xprinter) for speed, quality and drawer. Keep a fallback: text-mode printing through the driver's device font.

**D23 — Estimate, team and pilot.** ✅ *Added in phases.*
There were no sizes and no go-live plan. → [phases/README.md](phases/README.md) now has **rough sizes per phase** and a **pilot**: the first shop runs in parallel with its current system for 2–4 weeks after Phase 2.

### 🟡 Issues

| # | Issue | Action |
|---|-------|--------|
| D24 | `expenses` has `project_id` / `task_id` (Project excluded) ✅ | Don't port these fields |
| D25 | SignalR messages are lost while disconnected | On reconnect every live screen refetches its data |
| D26 | MariaDB port exposed on the LAN would bypass the Hub ✅ | MariaDB bound to **127.0.0.1** only, no firewall rule for 3306 (added to PLAN §4) |
| D27 | QuestPDF Community licence has a revenue limit; MariaDB is GPL | Check QuestPDF terms for your company size; ship the MariaDB licence text with the installer |
| D28 | Peripherals not checked | Ask pilot shops: weighing scales (weight barcodes), customer display, card terminal integration. erp-saas only records the "card" method. |
| D29 | Multi-currency rules outside treasury unknown | Check whether invoices/POS need foreign currency before Phase 3 / 6 |
| D30 | Custom fields (`CustomFieldController`) need runtime-generated WPF form fields | Build one reusable custom-field control in Phase 0 |

---

## Part C — What must be cleared before each phase

| Phase | Must be cleared first |
|-------|-----------------------|
| 0 Foundation | D2 (decision 2), D3, D8 design, D15, D16, D19, D21 certificate ordered, D22 printer spike, D26 |
| 1 Products & inventory | **D7 costing method** |
| 2 Retail POS (go-live) | **D1 fiscal rules**, D2 (decision 3), D4, D5, D6 (POS part), D9, D12 (VAT), D13, D28 |
| 3 Sales & purchases | D10, D14, D24, D29 |
| 5 Restaurant & kitchen | D6 (kitchen occupancy) |
| 6 Finance extensions | D10 confirmed, D29 |
| 7 HRM & payroll | Payroll test set (real erp-saas payslips), biometric device models, IRPS/INSS rules (part of D1) |
| 9 Hardening / release | D20 licence issuer, D21 signed builds |
| 10 Cloud sync | D11 decision, sync design (cursor, conflicts) |

---

## Part D — Changes applied during this audit

- **Phases re-sequenced** ([phases/](phases/README.md)):
  - Phase 2 now includes customers (basic + credit), the customer credit ledger, the invoice entity from POS, VAT Modelo A and the tax summary (D4, D5).
  - Journal dimension columns are added from Phase 2 (D9).
- **Hotel leftovers removed:** POS charge-to-room is not ported; kitchen plans use manual expected guests (D6). Added to PLAN §1.2.
- **Project leftovers removed:** expense `project_id` / `task_id` dropped (D24).
- **MariaDB localhost-only** added to PLAN §4 (D26).
- **Sizes and a pilot** added to phases (D23).

---

## Part E — Deep dives into erp-saas behaviour (2026-11-25)

Each deep dive lists erp-saas behaviour, the problems found, and the new design in a spec. Summary of what they found and fixed in the plan:

| Area | Key problems found in erp-saas | Fixed in | Status |
|------|--------------------------------|----------|--------|
| **Products & stock** | Stock kept in 3 places that drift (repair commands prove it); movement history without warehouse, variant, lot or cost; **stock silently clamped to 0** when negative isn't allowed; transfers without variant/lot or approval; voids don't restore lots; deduction ladder copied in 5 places; one tax per product; integer alert thresholds; only 2 variant attributes | [specs/PRODUCTS-INVENTORY.md](specs/PRODUCTS-INVENTORY.md) §2–3: stock ledger + balances, one consumption resolver, reversals, never silent | ✅ designed |
| **Branches & warehouses** | Two overlapping access systems (user↔branch with "no rows = all", user↔warehouse + default fallback); POS warehouse fallback "first warehouse" | PRODUCTS-INVENTORY §3.6 | ✅ designed |
| **Restaurant warehouse picker** | Modal on **every** add; checks qty 1 only; rounds ingredients down to whole units; picking switches the whole order; no quantities or missing-ingredient info | PRODUCTS-INVENTORY §1.5, §3.7: modal only on shortage, per-line warehouse, decimal check with the real resolver, transfer request | ✅ designed |
| **Accounting** | **Two ledgers**; AR/AP **plugged with the difference**; **hard-coded account codes** (411/421/59); no single mapping screen; **VAT not posted** to VAT accounts; **no COGS / perpetual inventory**; payroll expensed only at payment, with plugs and an inverted bank sign; editable bank balance; per-language columns | [specs/ACCOUNTING.md](specs/ACCOUNTING.md): one ledger, posting engine, **Account Mapping** screen with resolution order, posting rules for every module, payroll accrual, VAT by tax code | ✅ designed; accountant must confirm defaults (decision 14) |
| **Login & POS security** | **PINs in plain text**, user found by PIN; approver not clearly recorded; hard-coded "admin only" rules; two switch-user paths; email login + public sign-up | [specs/LOGIN-POS-SECURITY.md](specs/LOGIN-POS-SECURITY.md): user tiles + PIN, no sign-up, recovery key / reset admin, configurable permission matrix, one approval dialog | ✅ designed |
| **Printing** | 13 templates × colours × logos × 4 paper sizes per document type, chosen by users; inconsistent quality | [PRINT-DOCUMENTS.md](PRINT-DOCUMENTS.md): one template per document, **fixed 80 mm / A4 / label**, one branding, golden-file tests | ✅ designed |

**Further gaps found during the deep dives, now added to the plan:**

| # | Gap | Fix |
|---|-----|-----|
| E1 | POS payment methods were a hard-coded list in the view (cash, card, visa, M-Pesa…) | Configurable payment methods mapped to accounts (ACCOUNTING `acc_payment_method`) |
| E2 | Tips had no accounting | `pos.tips_payable` mapping key |
| E3 | Several audit logs (POS audit, fixed-asset audit, treasury audit, cost-centre audit…) | One audit table for all modules (`iam_audit`) plus module views |
| E4 | No general in-app notifications (only low-stock notifications) | A notification centre in the platform (approvals waiting, low stock, transfers to receive, offline sales to review) in Phase 0 |
| E5 | Branch time zones exist (`branches.timezone`) but business dates weren't defined | The business date of every document uses the **branch time zone**; the day close is per branch |
| E6 | Document language not defined | Each document prints in the company document language (PT default), separate from the user's UI language |
| E7 | erp-saas permission names were the only permission catalogue | Each module registers its permissions (code, name, sensitive flag); the default role sets are copied from erp-saas roles and then cleaned up |
| E8 | Shift ownership on a shared till unclear | Open question in LOGIN-POS-SECURITY §5 (one shift per till, or per cashier) |

---

## Next actions (in order)

1. **Ask the accountant / AT** (D1): series per till and year, certification, SAF-T, IRPS/INSS.
2. **Decide:** decision 2 (UI stack), D7 (costing method), D10 (payments vs treasury), D11 (remote branches).
3. **Phase 0 spikes (2 weeks):** Hub + MariaDB + WPF shell, one screen end-to-end, the numbering lock (D8), thermal printer test (D22). Measure speed to confirm the sizes.
4. **Order a code-signing certificate** (D21).
5. **Pick a pilot shop** and collect its hardware and peripherals (D16, D28).
