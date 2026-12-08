# ERP SAAS CASHIER APP: phases

*Written 8 December 2026. Companion to [POS-LAN-PLAN.md](POS-LAN-PLAN.md), which has the design. This file is the work list: tick the boxes as items are done.*

**What we are building:** a Windows cashier app with Retail POS, Restaurant POS and a kitchen / bar production screen. One **Server PC** per shop runs the database. All tills and production screens work over the **LAN with no internet**. Sales **sync automatically to erp-saas** whenever the internet is up, and erp-saas then updates stock, accounting, cash and bank, customer balances and all reports, as the web POS does today.

| Phase | Name | Size | Status |
|---|---|---|---|
| P0 | Strip down to POS only | 1 wk | ✅ Done 2026-12-08 |
| P1 | erp-saas sync API (read side) + pairing | 2–3 wks | ⬜ Next |
| P2 | Retail POS parity | 2 wks | ⬜ |
| P3 | Restaurant POS + production screen parity | 2–3 wks | ⬜ |
| P4 | Sales sync to erp-saas (write side) | 2–3 wks | ⬜ |
| P5 | Offline and failure drills | 1–2 wks | ⬜ |
| P6 | Release | 1 wk | ⬜ |
| P7 | Optional extras | — | ⬜ |

**Total P0–P6:** about 11–14 weeks for one developer. P2 and P3 can run in parallel with P1 if a second developer is available.

**Repositories:**
- **erppos** (.NET): branch `pos-only`. The full ERP is kept on `archive/full-erp`.
- **erp-saas** (Laravel): one branch per phase, e.g. `feature/pos-sync-p1`.

---

## P0: Strip down to POS only ✅

**Goal:** the app contains only login, Retail POS, Restaurant POS, the production screen, shifts and the admin pages a shop needs.

- [x] Commit the unfinished UI work; branches `archive/full-erp` and `pos-only`
- [x] Remove the Accounting, HRM and Purchases modules (projects, Hub registration, tests)
- [x] Sales: remove sales documents, billing contracts, sales targets and restaurant reports
- [x] Hub: remove the accounting error middleware and the billing, recurring, stock-check and email schedulers
- [x] Desktop: remove ~20 back-office pages; new short menu
- [x] New clean schema: one migration `PosBaseline` (89 tables), database `erppos_pos`
- [x] **This PC opens** setting: Menu / Retail POS / Restaurant POS / Production screen. The PC opens that screen full screen after login.
- [x] **POS Home** screen after login: two big buttons, **Retail POS** and **Restaurant POS**, each opening its full-screen window; below them Production screen (if allowed), Admin menu (admins) and Switch user
- [x] App renamed **ERP SAAS CASHIER APP** (window titles, messages, texts EN/PT, product name)
- [x] Dev overrides `ERPPOS_DESKTOP_DIR` and `ERPPOS_HUB_PORT`, so a dev build runs next to an installed copy
- [x] **Server tray app** (`ErpPos.ServerTray`): icon in the notification area (hidden icons) whose colour shows the server state (green running, amber starting/stopping, red stopped, grey not installed); a balloon warns when the server stops; menu and **Server Manager** window with Start / Stop / Restart, service and database status, server answers (ms), name, version, port, addresses for other PCs, running since, logs and data folders, Open cashier app, Start with Windows
- [x] README and STATUS updated

**Exit test:** ✅ the build has no warnings; 178 tests pass; a fresh database is created and the server starts.

**Leftovers, to be cleaned up later:**
- The Setup menu (until P1).
- `InvoiceService` (review in P2).
- Unused sales-document and billing tables (next schema change).
- Unused text keys.

---

## P1: erp-saas sync API (read side) + pairing

**Goal:** a Server PC pairs with erp-saas, downloads everything the POS needs, and keeps it up to date. Cashier PCs and production screens pair with the Server PC over the LAN, and erp-saas can see them all.

### erp-saas (Laravel)
- [x] Migration `pos_hubs` (ID, company, name, branches, token ID, version, last heartbeat, queue size, last error, revoked at)
- [x] Migration `pos_hub_devices` (Hub, device ID, app ID, name, type retail / restaurant / production / server, branch, zones, status, last seen, revoked at)
- [x] Migration: `branches.pos_mode` (`web` / `lan`, default `web`) — column only; the setting and the web-POS refusal are below
- [~] **PIN hashing:** `pos_pin_hash` added, filled on save and backfilled; the restaurant PIN check and dropping the plain PIN are still to do
  - add `users.pos_pin_hash` (bcrypt) and migrate the existing PINs;
  - change `validateRestaurantPin` to check the hash;
  - keep PINs unique per company;
  - stop storing plain PINs.
- [x] Sanctum token with ability `pos-hub`; middleware that limits a Hub token to its company and branches; rate limit
- [x] Page **POS → LAN servers**: list, add server (pairing code, 15 minutes, single use; no QR yet), replace server, revoke, status (online, version, last sync, queue)
- [x] Page **POS → LAN servers → Devices**: list PCs, rename, revoke
- [ ] Branch setting **POS mode: Web / LAN**; for a LAN branch the web POS sale, table and shift actions are refused with a clear message
- [x] API `api/pos-sync/v1`:
  - [x] `POST /hubs/pair`, `POST /hubs/heartbeat` (with device status); replace is a new pairing code for the same server, issued on the LAN servers page
  - [x] `GET /bootstrap?entity=&page=` and `GET /changes?entity=&cursor=` (`updated_at` + ID high-water mark, 2-minute safety lag, tombstones)
  - [x] `GET /stock?branch_id=`
  - [x] Revocations come back in the heartbeat answer (`revoked_devices`), so no separate endpoint
  - [x] `POST /auth/verify` (online password check)
- [~] Entities served (still missing: payment methods, credit terms, operational shifts):
  - branches, warehouses;
  - users (hashes only), roles and permissions;
  - categories, products (prices, taxes, units, variants, options, kits, recipes and ingredients, barcodes, `show_on_pos`, `pos_printer_id`);
  - customers, taxes, payment methods, bank accounts, credit terms;
  - pos areas (with layout), pos tables, pos printers and zones, branch print configs;
  - POS settings and receipt template settings;
  - operational shifts, daily specials, day-closed dates.
- [x] Feature tests for each endpoint (scoping, pagination, cursor, tombstones)

### ERP SAAS CASHIER APP (.NET)
- [x] Hub: cloud connection settings (erp-saas address, pairing code); token stored encrypted (DPAPI)
- [x] Hub `CloudPullService`: bootstrap on first pair, then `/changes` every 60 s when online, and stock every 5 minutes
- [x] Local tables keyed by the cloud ID for master data; a `cloud_id_map` table; tombstones become soft deletes
- [x] Local stock = cloud stock − unsynced local sales
- [x] Offline login from the cached hashes: PIN tiles (bcrypt from erp-saas) and "Sign in with e-mail and password" on the login screen
- [ ] LAN pairing extended: when a PC pairs, choose **device type, branch, warehouse, printer, zones** (production) and get an **app ID** (`T01`, `K01`…, never reused)
- [x] Device heartbeat to the Hub; the Hub forwards the device list and status to erp-saas
- [x] Revocations from erp-saas log out the PC at once
- [x] Hub status page: last pull, connection state, errors (Settings → Server & devices → ERP SaaS card; admins see a banner until the server is connected)
- [~] Importers: price levels (linked to customers) and daily specials done. Not imported, on purpose: printers and print configs (each PC sets up its own Windows printers), day-closed dates (checked by erp-saas when sales upload, P4), bank accounts (P4 payments), custom roles (users map onto the built-in roles)
- [ ] Setup pages (products, categories, tables, users, roles) become **read-only** ("managed in erp-saas") and leave the menu

**Exit test:**
- A Server PC pairs with erp-saas and downloads a real company's catalog, users, tables and settings.
- A price changed in erp-saas reaches the tills in under 1 minute.
- 2 restaurant PCs, 1 retail PC and 1 production screen pair with no internet and then appear in erp-saas → Devices.
- Revoking one in erp-saas logs it out.

---

## P2: Retail POS parity

**Goal:** the Retail POS does everything erp-saas `pos/retail` does (plan §4.2), with the same totals, tax and receipt.

- [ ] Branch and warehouse selector; branch locked to the user's branch
- [ ] Category bar with subcategories (`show_on_pos` only), load more, stock badges
- [ ] Search by name, SKU and barcode; scanner input
- [ ] Variant picker; **measurement modal** (weight / length); options and modifiers modal with price add-ons
- [ ] Cart: qty, remove, empty (confirm), line and cart discount up to `pos_max_discount_percent`
- [ ] Customer: walk-in or search, **Add new customer** (works offline, temporary ID); balance card
- [ ] **Pay balance** modal (outstanding invoices from the last sync, method, bank account; works offline, D5)
- [ ] Negative stock: manager approval modal
- [ ] **Payment modal** with every field:
  - Cash sale / Credit sale (credit terms, `give_pos_credit`) / Internal consumption;
  - cash, card, Visa, M-Pesa, cheque, bank transfer, credit, **mixed payment**;
  - cash received and change, tip, transaction ID, notes, bank account.
- [ ] **Receipt numbering with the app ID**: `FR T03/2026/000123`, no gaps per app ID, type and year (D1); user printed on the receipt
- [ ] Receipt templates as in erp-saas (compact1–3, standard invoice, 80 mm / A4, logo, QR, footer); automatic printing; open drawer
- [ ] **Pay receipts**: search and reprint
- [ ] Shift: open (operational shift, opening balance), cash drop, cash in, cash out (expense), close with count, **shift report 80 mm and A4** (D4)
- [ ] EOD warning, **close all shifts and end of day**, day closed blocks selling, reopen day (permission)
- [ ] Banner showing "waiting to sync"; full screen; printer settings shortcut
- [ ] Review `InvoiceService` against erp-saas document types; remove what erp-saas doesn't have
- [ ] **Parity test script:** 30 retail cases run on erp-saas and on the app give the same totals, VAT and receipt lines

**Exit test:** the 30 parity cases match to the cent; every row of plan §4.2 is ticked.

---

## P3: Restaurant POS + production screen parity

> Control-by-control checklist and work list: [RESTAURANT-PARITY.md](RESTAURANT-PARITY.md).

**Goal:** the Restaurant POS and the production screen do everything erp-saas `pos-restaurant` and `pos-production` do (plan §4.3, §4.4), live across many PCs.

### Restaurant
- [ ] PIN screen, switch user (audit row "A → B"), **idle lock**
- [ ] Floor plan per area (zoom, area selector) and table grid; statuses, seats, guests, amount, waiter; set available; search
- [ ] Only the waiter's assigned tables; **reassign or transfer tables** between waiters' shifts
- [ ] **Open table** modal (guests, guest name, phone, email, waiter)
- [ ] Order types: dine-in, takeaway, delivery, kiosk; **New delivery** and **New takeaway** lists; customer details required for delivery
- [ ] Add items with options, line notes, and a warehouse prompt when stock is short
- [ ] **Cart drafts** on the Hub (unsent items survive switch user, crash or reboot)
- [ ] Prep-time modal → **Send to production** (new lines only; kitchen / bar slips by product printer or zone; add-on slip); print slip again
- [ ] Line states on the till live (not sent → pending → in preparation → ready → served / cancelled)
- [ ] **Void line** (reason, manager password unless allowed, void ticket); delete-select mode (sent lines admin only); **cancel order**
- [ ] **Join**, **move**, **transfer items**, **split bill** (by items, equal N parts, **guest checks**)
- [ ] **View bill** (pre-bill), pay (same modal as retail), close table when paid
- [ ] **Table management** modal; discount, open drawer, empty cart
- [ ] Concurrency: version check on orders ("changed by X, reloaded"); join and move in one transaction

### Production screen
- [ ] Screen-only device mode (no till on the PC); zones chosen at pairing; one window per zone or all zones
- [ ] Live from **all tills** (SignalR group `branch:{id}:zone:{zoneId}`); sound on new lines
- [ ] Cards: table, waiter, order type, time sent, prep minutes, timer, colour when late; options, notes and ingredients
- [ ] In preparation → Ready (the till sees it live) → served; auto-bump time
- [ ] Substitute ingredient; voided or cancelled lines crossed out

**Exit test:**
- 3 restaurant tills and 2 production screens: send, split, join, move, transfer, void, pay; the screens update in under 1 s.
- Pulling a till's network cable mid-order loses nothing.
- Every row of plan §4.3 and §4.4 is ticked.

---

## P4: Sales sync to erp-saas (write side)

**Goal:** every transaction made on the LAN reaches erp-saas exactly once, and erp-saas updates stock, the chart of accounts, cash and bank, customer balances and all reports, under the sale's real date.

### erp-saas
- [~] **Move the web POS logic into services** — first slice: LAN sales are applied through `PosController::processOneSale` itself (via `applySyncedSale` and a sync context set only by the sync API), so stock, invoice, journal, cash/bank, customer balances and reports update exactly as for a web sale. Moving it into `app/Services/Pos/*` is still to do (`app/Services/Pos/*`): sale (`processOneSale`), send to production, void line, delete lines, join, move, transfer items, split, cancel order, shift actions (open, cash drop, cash in, cash out expense, close, assign and transfer tables), pay customer balance, day close and reopen. The web controllers and the sync API both call these services.
- [ ] Remove the session and request swap in `PosController::sync()`
- [x] Migration `pos_sync_inbox` (Hub ID, event ID UNIQUE, seq, type, payload, status, error, applied at)
- [~] Columns: `pos.pos_hub_id` and `pos.hub_document_no` (the receipt number from the till) done; `device_id`/`app_id` and the other tables, and `sync_warning`, still to do — columns `hub_id`, `device_id`, `app_id` on `pos`, `pos_shifts`, `pos_payments`, `pos_audit_logs`; `sync_warning` on `pos`
- [x] `POST /push`: store first, apply in a DB transaction, result per event (applied with cloud IDs / duplicate / rejected); events of one order in order
- [ ] `GET /events/{id}`, `GET /reconcile?branch_id=&date=` (counts and totals per day, gap check per app ID series)
- [ ] `POST /series/register` (app ID series)
- [~] The Hub's numbers win: amounts and date are stored as sent and the till's number is kept in `hub_document_no`; ERP SaaS still gives the sale its own `pos_id`. `sync_warning` still to do —: amount, number and date are stored as sent; a difference over 0.01 → `sync_warning`
- [~] Each event type applied — done: `sale.completed` (cash, credit, internal; retail and restaurant). Recorded on the Hub, waiting until ERP SaaS applies them: `sale.voided`, `sale.returned`. Still to do: customer.created, shift.*, order.*, sale.completed, sale.voided, customer.balance_paid, day.closed / reopened, negative_stock.authorized, audit.logged, user.switched, device.*
- [ ] Page **Sync issues**: quarantined events (view payload, fix, retry, mark resolved); alert when reconciliation fails
- [ ] LAN sales show their app ID and PC name in POS lists and reports

### ERP SAAS CASHIER APP
- [x] `sync_outbox` table, written **in the same DB transaction** as each business change (sales, voids, returns)
- [x] `CloudSyncService`: push batches of 200 (every cycle, before the catalog pull; offline → next cycle) in seq order, backoff 5 s → 5 min, starts at once when the internet returns
- [x] Per-event ack handling; quarantine (blocks only its own order); cloud IDs recorded through `cloud_id_map`
- [ ] Temporary customer IDs replaced everywhere after sync
- [ ] Retention: acked rows kept 180 days, then archived to a file
- [~] Hub status page: waiting count, refused (quarantine) with reasons, **Send refused sales again**, **Sync now** — till badge still to do
- [x] Local stock = ERP SaaS figure + movements ERP SaaS doesn't know yet (oldest unsent sale / open restaurant order), minus sales it already applied

**Exit test:**
- 500 mixed events applied; pushing them 3 times gives no duplicates.
- For the same cases, erp-saas sales, stock, journal entries, cash and bank, customer balances and reports match a web POS run.
- An offline Monday sale synced on Tuesday counts on Monday.

---

## P5: Offline and failure drills

**Goal:** prove zero data loss under real failures.

- [ ] **Till offline mode** (Hub down): local SQLite queue (WAL, fsync), the till's own counter for its app ID, local receipt printing, upload to the Hub with the same idempotency keys
- [ ] Restaurant till with the Hub down: "server down" banner, quick takeaway sales with direct kitchen printing (D6)
- [ ] Daily reconciliation job (Hub ↔ erp-saas); a difference re-sends the missing events and raises an alert
- [ ] Backups: hourly and end-of-day MariaDB dumps, 30 days, optional second disk or USB; backup before every update; restore drill
- [ ] MariaDB durability settings (`innodb_flush_log_at_trx_commit=1`, `sync_binlog=1`)
- [ ] Clock checks (Hub time is the business time; warn on device clock drift)
- [ ] Load: 10 tills, 2 production screens, 100k products, slow Wi-Fi, minimum-spec PCs

**Exit test:**
- **72 hours with no internet**, 10 tills and 2,000 sales, then reconnect: every sale, payment, void and shift is in erp-saas; reconciliation is 100%; 0 lost and 0 duplicated.
- A power cut on the Server PC mid-sale leaves no half-saved sale.
- Restoring from backup works.

---

## P6: Release

- [ ] Installer with 3 choices: **Server PC** / **Cashier PC** (Retail or Restaurant) / **Production screen**
- [ ] Rename the technical names to the new product name: service names, install folder, firewall rules, installer file name, with an upgrade path from ERPPOS 0.9.x
- [ ] Installer puts the **server tray** on the Server PC and starts it with Windows; grant the Users group the right to start and stop the ErpPos services, so Start / Stop / Restart no longer ask for an administrator
- [ ] Auto-update from the Hub (signed packages; PCs update without internet)
- [ ] Security review: PIN lockout, pairing brute force, certificate pinning, permissions checked on the Hub, Hub token scope
- [ ] UI review at 1280×800 / 1366×768 / 1920×1080, 100–150% scaling, touch only
- [ ] User guide PT / EN (cashier, waiter, kitchen), admin guide (pairing, backup, restore, replacing the server), setup sheet
- [ ] Library licence check (QuestPDF, MariaDB GPL notice)

**Exit test:** a clean install on minimum-spec PCs runs a simulated busy day with no errors; an update rolls out from the Hub; restore works.

---

## P7: Optional extras
- [ ] Standby Hub with MariaDB replication (a second PC takes over if the Server PC dies)
- [ ] Floor layout editing from the desktop
- [ ] Customer display (second screen at the till)
- [ ] Licences per PC from erp-saas (number of tills and production screens)

---

## Decisions (all made 2026-12-08)
| # | Decision |
|---|---|
| D1 | Offline receipt numbers use the **app ID prefix**, e.g. `FR T03/2026/000123`; the user is stored and printed on each receipt |
| D2 | A LAN branch can't sell from the web POS (`pos_mode = lan` makes it read-only) |
| D3 | One Hub can serve several branches |
| D4 | The shift report stays (80 mm and A4) |
| D5 | Customer invoices can be paid offline against the last synced list; any overpayment becomes customer credit |
| D6 | Restaurant till with the Server PC down: quick takeaway sales only, plus a banner |
| D7 | The floor layout designer stays in erp-saas |
| — | App name: **ERP SAAS CASHIER APP** |
