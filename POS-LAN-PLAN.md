# ERPPOS: POS-only LAN plan (Retail, Restaurant and Production screen)

*Written 8 December 2026. This replaces the full-ERP scope in `STATUS.md` and `wpf-desktop-plan/`.*

## 1. What we are building

The .NET application now does **only these four things**:

1. **Login**: user login, waiter PIN, switch user.
2. **POS Retail** screen: the same features and actions as erp-saas `pos/retail` (`resources/views/pos/index.blade.php`).
3. **POS Restaurant** screen: the same features and actions as erp-saas `pos-restaurant` (`index-restaurant.blade.php`, `restaurant.blade.php`, `pin-entry.blade.php`), including tables, join, move, split, transfer, void, guest checks, delivery and takeaway.
4. **Production screen** (kitchen and bar display): the same as erp-saas `pos-production`. It receives orders live from **every** till on the LAN.

Everything else goes: accounting, HRM, purchases, treasury, sales documents, billing contracts, fixed assets, kitchen planning and buffets, dashboards and reports. **erp-saas stays the main system** for master data, accounting, stock, reports and back office.

### Hard requirements
| # | Requirement | How the plan meets it |
|---|---|---|
| R1 | Works 100% offline over the LAN | One **Server PC** (the Hub) holds a full local copy of everything the POS needs. Tills and production screens only talk to the Hub. |
| R2 | Many restaurant and retail tills on one server | Hub with MariaDB and SignalR. Any number of tills per branch. Live table status on every till. |
| R3 | Production screen receives from all PCs in real time | Hub pushes each **Send to production** to every production screen over SignalR in under 1 second. |
| R4 | Syncs to the cloud automatically when internet is available | A Hub background service pushes an outbox and pulls changes from new erp-saas sync API endpoints. |
| R5 | Zero data loss, every transaction kept | Transactional outbox, idempotent upload, per-event acks, daily reconciliation, failed events kept in quarantine (never deleted), backups. See §7. |
| R6 | Uses the erp-saas API, with new endpoints as needed | New `api/pos-sync/v1/*` group in erp-saas (§6). Its business logic is shared with the web POS, not copied. |
| R7 | Nothing missing compared with erp-saas | Feature checklist in §4, taken from the erp-saas code. Each row gets a parity test. |

---

## 2. Architecture

```
                         ┌───────────────────────────────┐
                         │  erp-saas (cloud, Laravel)    │
                         │  master data · accounting ·   │
                         │  stock · reports · back office│
                         │  NEW: /api/pos-sync/v1        │
                         └──────────────▲────────────────┘
                                        │ HTTPS, when internet is up
                                        │ push outbox ↑ / pull changes ↓
┌───────────────────────── shop LAN ────┼──────────────────────────────────┐
│                         ┌─────────────┴──────────────┐                   │
│                         │  SERVER PC (ErpPos Hub)    │                   │
│                         │  ASP.NET Core + MariaDB    │                   │
│                         │  SignalR · outbox · backup │                   │
│                         │  printer routing           │                   │
│                         └──▲──────▲──────▲──────▲────┘                   │
│            HTTPS + SignalR │      │      │      │ (pinned certificate)   │
│        ┌───────────────────┘      │      │      └──────────────┐         │
│  ┌─────┴─────┐  ┌─────────────────┴┐  ┌──┴──────────────┐  ┌───┴───────┐ │
│  │Restaurant │  │Restaurant till 2 │  │ Retail till 1…n │  │Production │ │
│  │till 1     │  │/ waiter tablet   │  │                 │  │screen(s)  │ │
│  └───────────┘  └──────────────────┘  └─────────────────┘  │kitchen/bar│ │
│                                                            └───────────┘ │
└──────────────────────────────────────────────────────────────────────────┘
```

**What we keep from the current .NET code:** Hub (`ErpPos.Platform.Hub`), discovery (`DiscoveryResponder`), PC pairing and pinned certificate (`PinnedServer`), SignalR (`LiveUpdatesHub`, `LiveConnection`), printing, backups, the installer and server setup (`ErpPos.ServerSetup`), and the Phase 2 and Phase 5 POS and restaurant code (`RestaurantEndpoints`, `PosPage`, `PosWindow`, `KitchenWindow`).

### Who owns which data
| Data | Owner | Direction |
|---|---|---|
| Products, categories, prices, taxes, units, variants, options and modifiers, recipes and ingredients, barcodes | erp-saas | cloud → Hub (read-only on the LAN) |
| Customers | erp-saas | cloud → Hub. A customer added at the till goes Hub → cloud as a "customer created" event. |
| Users, roles, permissions, PINs (hashed), branch assignment | erp-saas | cloud → Hub |
| Branches, warehouses, areas, tables, floor layout, printers and zones, payment methods, bank accounts, POS settings, receipt template settings, document series | erp-saas | cloud → Hub |
| Stock on hand | erp-saas | Cloud snapshot → Hub. The Hub also keeps its own unsynced sale deductions, so shortage checks stay correct offline. |
| Sales, lines, payments, tips, voids, cancellations, shifts, cash drops, cash in, cash out (expense), day close, table assignments, audit log, ingredient substitutions | **Hub (LAN)** | Hub → cloud. Append-only, never edited after sync. |
| Table status, open orders, unsent cart drafts | **Hub (LAN)** | LAN only. Each final result goes to the cloud as an event. |
| Accounting entries, stock movements in erp-saas | erp-saas | Created **by erp-saas** when it applies a synced sale, using the same code as the web POS. |

**Branch mode rule (stops two systems fighting over one restaurant):** in erp-saas each branch gets a new setting, `pos_mode = web | lan`. For a `lan` branch the web POS screens are **read-only** (view, reprint, reports). Selling, table actions and shift actions are refused with a message to use the desktop POS. Back-office edits (products, prices, users) still happen in erp-saas and flow down.

---

## 3. What gets removed from the .NET app

Work on a new branch `pos-only`. The current full ERP is kept untouched on the branch `archive/full-erp`.

| Area | Action |
|---|---|
| `Modules/Accounting`, `Modules/Hrm`, `Modules/Purchases`, `Modules/Treasury` | Remove from the solution and the Hub (they stay on the archive branch). |
| `Modules/Sales` | Keep the POS sale, restaurant and shift parts. Remove sales documents, invoices, billing contracts, statements and reports (`SalesDocEndpoints`, `Billing.cs`, `/restaurant/reports/*`). |
| `Modules/Inventory` | Keep the read model (products, categories, units, variants, options, recipes, barcodes, stock levels) and the local stock deduction. Remove transfers, counts, batches screens, product editing and import. |
| `Modules/Identity` | Keep: login, PIN, switch user, approvals, devices and pairing, permissions (read from the cloud). Remove user and role editing; that happens in erp-saas. |
| `Modules/Settings` | Keep: device, printers and zones, receipt layout, Hub connection, cloud connection. Remove email, document layouts, custom fields and numbering editors; these come from the cloud. |
| Desktop `Pages/*` | Keep `PosPage`/`PosWindow`/`PosView`, `KitchenWindow`/`KitchenPage`/`KitchenSubstitute`, `PosShift*`, the login, pairing and first-run screens, and a new **Device setup** page. Remove the other ~40 pages, the sidebar and the dashboard. |
| Hub background services | Keep `Backups`, `DiscoveryResponder`, `Printing`, `LiveUpdatesHub`. Remove `BillingScheduler`, `RecurringScheduler`, `StockCheckScheduler` and the email `OutboxSender`. Add `CloudSyncService` (§5). |
| Database | New clean baseline migration (`PosBaseline`) for the smaller schema, in a new database `erppos_pos`. No production data exists in the old full-ERP schema, so nothing needs migrating. |
| Tests | Keep the POS, restaurant, identity, pairing and printer tests. Drop accounting, payroll and HRM tests. Add sync and parity tests (§9). |

**App start flow:** Login → (first run only) **this PC is a: Server / Retail till / Restaurant till / Production screen** → it opens straight into that screen in full screen. A server PC can also run a till. No menu, no sidebar.

---

## 4. Feature checklist: parity with erp-saas

Every row below is in erp-saas today (taken from the controllers, routes and views named). ✅ = already in the .NET code (Phase 2 and 5). 🔁 = exists but must be checked or adjusted against erp-saas. 🆕 = to build.

### 4.1 Login and session
| Feature | erp-saas source | .NET |
|---|---|---|
| User login (email + password), works offline from cached hashes | auth, `api/login` | 🔁 add offline check |
| Waiter PIN screen (4–8 digits) on shared terminals | `pin-entry.blade.php`, `validateRestaurantPin` | ✅ |
| Switch user (PIN), logout PIN, audit log "switched from A to B" | `logoutRestaurantPin`, `PosActorService` | ✅ / 🔁 audit |
| Keep-alive and automatic lock after idle time | `pos-restaurant/keep-alive` | 🆕 idle lock |
| Branch lock per user (`pos_branch_id`), branch assignment warning | `indexRestaurant` | 🔁 |
| Permissions read from erp-saas roles (e.g. void directly, delete sent lines, show pay button, give POS credit, change shift, manage printers) | `canShowVoid`, `canVoidDirectly`, `canDeleteSent`, `canShowPayButton`, … | 🔁 map 1:1 |

### 4.2 POS Retail screen (`pos/retail`)
| Feature | .NET |
|---|---|
| Branch and warehouse selector; branch locked to the user's branch | ✅ |
| Category bar with subcategories (only `show_on_pos`), load more, product grid with images, stock badge (available / low / out) | 🔁 |
| Search by name, SKU and barcode; barcode scanner input | ✅ |
| Variant picker (`posOpenVariantPickerThen`) | 🔁 |
| Measurement modal for weight or length items (`posMeasureModal`) | 🆕 |
| Product options and modifiers modal with price add-ons | 🔁 |
| Cart: change qty, remove line, empty cart (with confirm), line discount and cart discount up to `pos_max_discount_percent` | 🔁 |
| Customer: walk-in or search; **Add new customer** modal (name, contact, email, tax no., address) | 🔁 add offline creation |
| Customer balance card; **Pay balance** modal (outstanding invoices, amount, method, bank account) | 🆕 (§4.6) |
| Negative stock: manager approval modal (`negative-stock-auth-modal`) | ✅ |
| **Payment modal** (`pos.show`): document type Cash sale / Credit sale (credit terms, needs `give_pos_credit`) / Internal consumption; methods cash, card, Visa, M-Pesa, cheque, bank transfer, credit, **mixed payment** (several rows); cash received and change; tip; transaction ID; notes; bank account | 🔁 check every field |
| Print receipt using the company's chosen template (compact1–3, standard invoice, 80 mm / A4, logo, QR, "document processed by computer") and automatic printing | 🔁 port the template settings |
| Open cash drawer | ✅ |
| **Pay receipts** search and reprint modal | 🆕 |
| Shift: **Open shift** modal (operational shift morning / afternoon / night, opening balance), shift is required before selling | ✅ |
| Cash drop, cash in, cash out (expense) during a shift | 🔁 |
| Close shift with cash count (`close_count`), expected vs counted, difference | ✅ |
| Shift report print (80 mm and A4) and day summary (kept: part of closing, not a report menu) | ✅ |
| EOD warning modal, **close all shifts and end of day**, day closed blocks selling, reopen day (permission) | 🆕 |
| Online / offline banner, "waiting to sync" badge, **Sync now** | 🆕 (now means Hub ↔ cloud) |
| Full-screen toggle | ✅ |
| Printer settings shortcut (permission `manage printers`) | 🔁 |

### 4.3 POS Restaurant screen (`pos-restaurant`)
| Feature | .NET |
|---|---|
| Floor plan per area (layout from erp-saas `layout` column), zoom, area selector; table grid view as an alternative | ✅ |
| Table status: available / occupied / reserved, colours, seats, guests, amount, waiter; **set available**; search tables | ✅ |
| Live table status on every till (SignalR, replaces the 60-second poll `posRestaurantStatusPollTick`) | ✅ |
| **Open table** modal: guests count, guest name, phone, email, waiter | 🔁 |
| Tables only for the waiter's assigned tables; "no tables assigned" message | 🔁 |
| Order types: dine-in, takeaway, delivery, kiosk; **New delivery** and **New takeaway** lists; customer details required for delivery | ✅ / 🔁 |
| Add items: categories, subcategories, search, options, warehouse prompt when stock is short (`posPromptWarehouseThenAdd`) | ✅ |
| Line note per item | 🔁 |
| Unsent items saved as **cart drafts** on the Hub (survive switch user, crash or restart). Matches erp-saas `pos_restaurant_cart_drafts`, added 2026-12-08 | 🆕 |
| **Prep-time modal** before Send to production (default `pos_default_prep_minutes`) | ✅ |
| **Send to production**: new lines only; kitchen and bar slips routed by product printer or zone; add-on slip for items added later (`kitchen_slip_addon`) | ✅ |
| Print kitchen slip again | 🔁 |
| Line states shown on the till: not sent / pending / in preparation / ready / served / cancelled | ✅ |
| **Void line** modal: reason required; manager password unless the user can void directly; void ticket to the kitchen | ✅ |
| Delete-select mode: delete unsent lines; deleting sent lines is admin-only | 🔁 |
| **Cancel order** | ✅ |
| **Join tables** | ✅ |
| **Move table** | ✅ |
| **Transfer items** between tables | ✅ |
| **Split bill**: by items, equally into N parts, guest checks (add guest check, guest label) | ✅ / 🔁 guest checks |
| **View bill** (pre-bill VAD print) | ✅ |
| Pay (same payment modal as retail); close table when paid (`closeTableIfPaid`) | ✅ |
| Discount, open drawer, empty cart | ✅ |
| **Table management** modal (manage tables) | 🔁 |
| **Reassign or transfer tables** between waiters' shifts (`transferTables`, `assignTable`) | 🔁 |
| Waiter / logged-in user shown, customer card and balance | 🔁 |
| Edit layout button | ❌ Stays in erp-saas (layout designer). The new layout flows down. |

### 4.4 Production screen (`pos-production`)
| Feature | .NET |
|---|---|
| Full-screen display, one window per zone (kitchen, bar, …) or all zones | ✅ |
| Receives lines from **all tills** on the LAN live; sound on new lines | ✅ |
| Cards per order: table, waiter, order type, time sent, prep minutes, timer, colour when late | ✅ |
| Line options, notes and ingredients (`production_options`, `production_ingredients`) | 🔁 |
| Status buttons: In preparation → Ready (the till sees it live) → served | ✅ |
| **Substitute ingredient** (`substituteLineIngredient`): missing ingredient back to stock, substitute taken, note for the waiter | ✅ |
| Voided and cancelled lines shown crossed out, with a void ticket | ✅ |
| Keeps working when the internet is down (LAN only) | ✅ |
| Production screen with no till on the same PC (a screen-only PC) | 🆕 device mode |

### 4.5 Printing
- Receipt, pre-bill, kitchen and bar tickets, void ticket, shift report: printed **from the Hub or the till over the LAN**, never through the cloud. The erp-saas printer agent (`api/printer-agent/*`) is **not used** for `lan` branches.
- Printer per product and per zone, default printer per branch, logo, and the "save image when offline" option come from erp-saas `pos_printers` and `pos_branch_print_configs`.

### 4.6 Online-preferred features
| Feature | Offline behaviour |
|---|---|
| Pay customer balance / outstanding invoices | Uses the outstanding-invoice list from the last sync. The payment is saved and queued. If the invoice was already paid in the cloud, erp-saas keeps the money as customer credit and marks the event for review. |
| New customer at the till | Created on the Hub with a temporary ID. On sync erp-saas gives it a real ID and the Hub swaps it everywhere. |
| Customer credit limit check | Uses the last synced balance plus unsynced local credit sales. |

### 4.7 Not in scope (on purpose)
Reports and the reports menu, barcode label printing, POS template designer, the layout designer, POS dashboard, hotel "charge to room", kitchen recipes, plans, buffets, daily specials and cost control (all erp-saas only). Daily specials still **show** on the POS on their date, because they are just products with a date.

---

## 5. LAN design (Hub ↔ tills ↔ production screens)

- **Discovery and pairing:** reuse `DiscoveryResponder` (UDP) and the pairing code with a pinned certificate. Each device gets a device ID and type (`retail`, `restaurant`, `production`, `server`).
- **Transport:** HTTPS REST for commands, SignalR for live events. SignalR groups: `branch:{id}`, `branch:{id}:tables`, `branch:{id}:zone:{zoneId}`.
- **Live events:** `TableChanged`, `OrderChanged`, `LinesSent`, `LineStatusChanged`, `LineVoided`, `ShiftChanged`, `DayClosed`, `MasterDataChanged`, `SyncStatusChanged`.
- **Write safety:** every till command carries an **idempotency key** (UUID made on the till). The Hub saves each key once, so a retry after a network blip never creates a second sale. The till only shows "Paid" and prints after the Hub confirms the save.
- **Concurrency:** each order row has a version number. Two waiters changing the same table get "table changed by X, reloaded" instead of overwriting each other. Joining or moving a table runs in one DB transaction with row locks.
- **Hub down (server PC off or crashed):**
  - Retail tills switch to **till offline mode**: local SQLite queue, the till's own document series, local receipt printing. When the Hub is back the queue uploads to it, with the same idempotency keys.
  - Restaurant tills show "Server unreachable". Paying already-open tables needs the Hub. A **quick sale** (takeaway) works like retail offline mode and prints kitchen tickets directly.
  - Phase 7 (optional): a standby Hub with MariaDB replication.
- **Backups:** automatic MariaDB dump every hour plus at day close, kept 30 days on the Server PC, copied to a second disk or USB if configured. We will also recommend a UPS for the Server PC.

---

## 5A. Pairing: Server PC, cashier PCs and production screens with erp-saas

Pairing happens in **two steps**. Cashier PCs never pair with erp-saas directly. They pair with the Server PC, and the Server PC is the only machine that talks to the cloud. A till therefore works with no internet from its first day, and erp-saas still sees every PC.

```
erp-saas  ◄── step 1: Server PC pairs once (cloud pairing code) ──  SERVER PC (Hub)
                                                                      ▲   ▲   ▲
                         step 2: each PC pairs with the Server PC     │   │   │
                         (LAN pairing code, works offline)            │   │   │
                                              Restaurant PCs ─────────┘   │   │
                                              Retail PCs ─────────────────┘   │
                                              Production screens ─────────────┘
```

### Step 1: Server PC ↔ erp-saas (once per shop)
1. In erp-saas: **POS → LAN servers → Add server**. Pick the company and the branch or branches this server will run. erp-saas shows a **pairing code** (8 characters, valid 15 minutes, single use) and a QR code.
2. Install ERPPOS on the shop's server PC and choose **This PC is the server**. Enter the erp-saas address and the pairing code.
3. The Hub calls `POST /api/pos-sync/v1/hubs/pair` and gets a **Hub token** (Sanctum, ability `pos-hub`, limited to those branches). The token is stored encrypted on the Server PC (Windows DPAPI).
4. The Hub downloads everything (`/bootstrap`): products, users, tables, printers and settings. Until this first download finishes, the tills show "Server is preparing data".
5. erp-saas shows the server as **Online**, with its version, last sync time and queue size. **Revoke** cuts it off at once; the shop keeps selling, but sync stops until the server is paired again.
6. **Replacing or moving the server PC:** in erp-saas choose **Replace server** to get a new code. The new Hub downloads master data, then asks the old Hub (or a backup file) for any unsynced events. erp-saas blocks pairing a second Hub for the same branch while the old one still has unsynced events, unless an admin forces it after a warning.

### Step 2: each cashier or production PC ↔ Server PC (over the LAN, no internet needed)
This uses the pairing that already exists in the code: `DeviceService.CreatePairingCode`, `/api/v1/devices/pair`, the pinned certificate (`ServerTrust`, `PinnedServer`), and the device key checked on every request by `DeviceGate`.
1. On the new PC, install ERPPOS and choose **Connect to a server**. The Server PC is found automatically on the LAN (`DiscoveryResponder`). The IP can also be typed in.
2. On the Server PC (or any already-paired PC, by an admin with the `manage devices` permission): **Devices → Add PC** shows a 6-digit code (5 minutes, single use) and the server's certificate fingerprint.
3. Enter the code on the new PC. The PC checks the certificate fingerprint, so a fake server on the network can't capture it. It gets its own **device ID and device key**.
4. During pairing the admin sets, for this PC:
   - **Device name**, for example "Bar till 2" or "Kitchen screen".
   - **App ID**, for example `T03`, given out by the Hub and never reused. It is the receipt number prefix (§6.4).
   - **Device type**: `restaurant` / `retail` / `production`. A Server PC can also be a till.
   - **Branch** (one Hub can serve several branches, D3) and the **default warehouse**.
   - For a till: **receipt printer**, **cash drawer**, optional customer display, and whether it may take payments.
   - For a production screen: **zones shown** (Kitchen, Bar, Pizza, or all), sound on or off, and the auto-bump time.
5. The PC then always opens straight into its screen in full screen. Changing its type or zones later needs an admin PIN.
6. **Any number** of PCs of each type can be added, for example 5 restaurant tills, 3 retail tills and 2 production screens on one server. Each production screen receives the lines of **every** till for its zones through the SignalR group `branch:{id}:zone:{zoneId}`.

### How erp-saas sees every PC
- The Hub sends its **device list** to the cloud as `device.paired`, `device.updated` and `device.revoked` events, plus a heartbeat for each device (online, app version, last sale time, offline queue size).
- New erp-saas page **POS → LAN servers → (server) → Devices**: every PC with its type, branch, status and last seen time. From there an admin can **rename** or **revoke** a PC; the revoke goes down to the Hub on the next pull, and that PC is logged out at once.
- Every synced sale, shift and audit row carries `hub_id` and `device_id`, so erp-saas reports and audits show **which PC** did what. New columns on `pos`, `pos_shifts`, `pos_payments` and `pos_audit_logs`: `hub_id` and `device_id`, both nullable for web sales.
- Optional setting **Require cloud approval for new PCs**: a newly paired PC can only sell after an admin approves it in erp-saas. When the shop is offline this is skipped and the PC is approved on the next sync, so the shop is never blocked.

### Licences per PC (if needed)
erp-saas already has a licences table (`2026_02_04_100000_phase5_licenses_shift_reports`). The number of tills and production screens allowed can come down with the Hub's master data. The Hub refuses to pair PCs beyond the limit and shows a clear message. When the shop is offline, the last known limit applies.

### Security of pairing
- Codes are single use, short-lived and rate-limited (5 wrong tries lock pairing for 10 minutes).
- The device key is stored hashed on the Hub (`SecretHasher`) and protected with DPAPI on the PC.
- A stolen or broken PC: revoke it in erp-saas or on the Hub, and its key stops working at once.
- Unpaired PCs cannot see user names, products or anything else (`DeviceGate`).

---

## 6. Cloud sync (Hub ↔ erp-saas)

### 6.1 Hub side: `CloudSyncService` (BackgroundService)
1. **Outbox:** each business change writes a row to `sync_outbox` **in the same DB transaction** as the change itself:
   - columns: `event_id` (UUID), `seq` (bigint, per Hub), `type`, `aggregate_id`, `payload` (JSON), `payload_hash`, `created_at`, `status` (pending / sent / acked / quarantined), `attempts`, `last_error`, `cloud_ref`.
   - A sale can never exist without its outbox row, and the other way round.
2. **Push:** batches of up to 200 events in `seq` order, through `POST /push`. Backoff on failure: 5 s → 10 s → … → 5 min. It starts at once when the internet comes back (connectivity probe every 15 s).
3. **Ack:** erp-saas returns a result **per event**: `applied` (with cloud IDs), `duplicate` (already applied: treated as success), or `rejected` (with a reason). Rejected events go to **quarantine** on both sides. They are never deleted, are shown on the Hub status page and in erp-saas, and can be fixed and retried.
4. **Order:** events for the same order are applied in order. One quarantined event blocks **only its own order**, not the whole queue.
5. **Pull:** `GET /changes?cursor=…` for each master-data entity. The cursor is a `(updated_at, id)` high-water mark with a 2-minute safety lag, plus tombstones for deletes. A full re-seed through `GET /bootstrap` runs on first install or on demand.
6. **Stock:** stock levels are pulled every 5 minutes when online. The local figure = cloud stock − unsynced local sales.
7. **ID mapping:** `cloud_id_map(entity, local_guid, cloud_id)`. Master data uses the cloud ID. Local records (sales, shifts, customers added at the till) use GUIDs and get their cloud ID from the ack.
8. **Retention:** acked outbox rows are kept 180 days and then archived to a file, never just dropped.
9. **Status:** the Hub shows last push and pull, the queue size, the oldest unsynced event and quarantine. Tills show "X waiting to sync" (replaces the erp-saas `pending_sync_label`).

### 6.2 erp-saas side: new API `routes/api.php` → `api/pos-sync/v1`
Auth: Sanctum token with ability `pos-hub`, issued by pairing a Hub (below). Each Hub has its own token and can access only its company and its own branches.

| Method | Endpoint | Purpose |
|---|---|---|
| POST | `/hubs/pair` | Exchange a one-time pairing code (made in erp-saas UI) for a Hub token; registers Hub ID, name, branches |
| POST | `/hubs/heartbeat` | Version, queue size, oldest pending event, last error, plus each device's status (shown in erp-saas) |
| POST | `/hubs/replace` | Hand over to a new Server PC (§5A) |
| GET | `/devices/revocations?cursor=` | PCs revoked or renamed in erp-saas, pulled by the Hub |
| GET | `/bootstrap?entity=&page=` | Full snapshot of one master-data entity |
| GET | `/changes?entity=&cursor=` | Changes since the cursor, plus tombstones |
| GET | `/stock?branch_id=` | Stock per product and warehouse |
| GET | `/customers/{id}/outstanding` | Outstanding invoices for Pay balance (when online) |
| POST | `/auth/verify` | Online password check, so first logins work before the cache is filled |
| POST | `/series/register` | Register the Hub or till document series (§6.4) |
| POST | `/push` | Batch of events; result per event |
| GET | `/events/{event_id}` | Status of one event (applied / duplicate / rejected) |
| GET | `/reconcile?branch_id=&date=` | Per-day counts and totals (sales, payments by method, voids, shifts), compared with the Hub |

**Master-data entities:** branches, warehouses, users (with `password` and `pos_pin` **hashes** only), roles and permissions, product categories, products and services (with `show_on_pos`, `pos_printer_id`, prices, taxes, units, variants, options, kit items, recipes and ingredients, identifiers), customers, taxes, payment methods, bank accounts, pos areas (with layout), pos tables, pos printers and zones, branch print configs, POS settings (`pos_max_discount_percent`, `pos_low_stock_threshold`, `pos_default_prep_minutes`, receipt template), credit terms, operational shifts, daily specials, day-closed dates.

**Event types (Hub → cloud):**
`customer.created`, `shift.opened`, `shift.cash_drop`, `shift.cash_in`, `shift.cash_out_expense`, `shift.closed`, `shift.tables_assigned`, `shift.tables_transferred`, `order.opened`, `order.lines_sent`, `order.line_voided`, `order.lines_deleted`, `order.line_status`, `order.line_substituted`, `order.moved`, `order.joined`, `order.items_transferred`, `order.split`, `order.cancelled`, `sale.completed` (retail or restaurant, with lines, payments, tip and document type), `sale.voided`, `customer.balance_paid`, `day.closed`, `day.reopened`, `negative_stock.authorized`, `audit.logged`, `user.switched`.

**Applying events in erp-saas:**
- New table `pos_sync_inbox` (`hub_id`, `event_id` UNIQUE, `seq`, `type`, `payload`, `status`, `error`, `applied_at`). An event is stored first, then applied in a DB transaction. A repeat `event_id` returns `duplicate`.
- `client_order_id` (already on `pos`, Phase 8 of erp-saas) carries the Hub's sale GUID, giving a second duplicate guard.
- **No duplicate logic:** move the body of `PosController::processOneSale`, `sendToProduction`, `voidRestaurantLine`, `joinRestaurantTables`, `moveRestaurantTable`, `transferRestaurantItems`, `splitRestaurantOrderByItems`, `cancelOrder`, the `PosShiftController` actions and `payCustomerBalance` into **service classes** (`app/Services/Pos/*`). Both the web controllers and the sync API call these services. This also removes today's trick in `PosController::sync()` of swapping the session and request.
- **The Hub's numbers win:** amounts, the document number and the date the customer was given are stored exactly as sent (the receipt is already printed). erp-saas recalculates and, if the two differ by more than 0.01, still saves the sale with a `sync_warning` for review. Stock and accounting entries are created by the same service as the web POS.
- **After sync, erp-saas looks exactly as if the sale had been made on the web POS today.** Applying a synced event runs the same code, so automatically:
  - **stock** goes down per warehouse (recipes and ingredients included), and ingredient substitutions and voids go back to stock;
  - **journal entries** post to the **chart of accounts** (sales, VAT, cost of goods, cash, bank, tips, discounts);
  - **cash and bank account** balances update (by payment method and the chosen bank account), along with shift cash drops, cash in and expenses;
  - **customer balances** update (credit sales, balance payments) and invoices are marked paid;
  - **every report** shows the LAN sales: POS daily and monthly, EOD, shift report, sales by category, product and waiter, cancellations, discounts, best selling, gross profit, cash discrepancies, VAT reports, dashboard, trial balance and P&L. Each LAN sale shows its app ID and PC name.
  - Sales keep their **real date and time**: a sale made offline on Monday and synced on Tuesday counts in **Monday's** reports and accounting.
- New table `pos_hubs` (ID, name, company, branches, token, version, last heartbeat, queue size, last error).
- New erp-saas screens: **POS LAN servers** (pair, status, revoke), **Sync issues** (quarantine list: view payload, fix, retry, mark resolved), branch setting **POS mode: Web / LAN**.

### 6.3 Conflicts
| Case | Rule |
|---|---|
| Product price changed in the cloud while the shop is offline | The sale keeps the price it was sold at. The new price applies after the next pull. |
| Product deleted in the cloud, then sold offline | The sale is applied; the product is soft-deleted, so the history stays complete. |
| Stock went negative because of offline sales | Allowed and flagged, the same as negative-stock authorisation today. |
| Customer edited in the cloud and created at the till | Different records. Merging duplicates is done by hand in erp-saas. |
| Web POS used for a `lan` branch | Blocked by the branch mode rule (§2). |

### 6.4 Document numbering offline (decided 2026-12-08, D1)
Receipts need a final number at once, even with no internet. **Each app or device gets its own prefix.**
- Each PC gets a short, unique **app ID** when it pairs (§5A), for example `T01`, `T02` or `K01`. The Hub hands these out and they never repeat, even after a PC is revoked.
- Number format: `{doc type} {app ID}/{year}/{sequence}`, for example `FR T03/2026/000123`. Each app ID has its own sequence per document type and year, with no gaps.
- The sequence counter is kept **on the Hub**, so a till never needs the cloud to number a sale. In till offline mode (Hub down) the till uses its own counter for the same app ID and catches the Hub up when it reconnects. Only one machine uses an app ID, so numbers can never clash.
- Every sale also stores the **user ID** (cashier or waiter), which is printed on the receipt. We prefix by app ID rather than by user, because several users share one till and per-user series would split one till's receipts across many short series.
- Each new app ID series is registered in erp-saas (`/series/register`). erp-saas stores the numbers exactly as sent and checks for gaps per series in the daily reconciliation.
- Still to check against the Mozambique invoice rules (sequential, no gaps per series) before Phase 4.

---

## 7. Zero data loss: the checklist
1. A sale is committed in MariaDB (InnoDB, `innodb_flush_log_at_trx_commit=1`, `sync_binlog=1`) **before** the till prints or shows success.
2. Each sale and its outbox row are saved in **one transaction**.
3. An idempotency key exists at each hop: till → Hub (command key), Hub → cloud (`event_id` and `client_order_id`). Retries are always safe.
4. The outbox row is marked done only after a **per-event ack** from erp-saas.
5. Rejected events are **quarantined, never dropped**, on both sides, with a screen to fix and retry.
6. A **daily reconciliation** (`/reconcile`) compares counts and totals per branch and day. Any difference re-sends the missing events and raises an alert in erp-saas.
7. A till's offline queue (SQLite, WAL mode, fsync) is kept until the Hub acks each sale.
8. Unsent restaurant items are saved as cart drafts on the Hub, so they survive switch user, logout, crash or reboot.
9. Hourly and end-of-day MariaDB backups, a backup before every update, and a tested restore drill.
10. The audit log is synced, so every void, delete, discount, drawer opening and user switch is in erp-saas.
11. The Hub uses its own clock for business time. Each device clock is also recorded, and a large difference raises a warning.

---

## 8. Security
- PINs are stored in **plain text** in erp-saas today (`users.pos_pin`, compared with `where('pos_pin', $pin)`). Before any sync, add `pos_pin_hash` (bcrypt), migrate the existing PINs, keep the per-company uniqueness check, and sync **hashes only** to the Hub. The Hub checks a PIN against the active users of the branch (small list).
- Hub tokens are scoped to one company and its branches, can be revoked in erp-saas, and are rate-limited.
- LAN: HTTPS with a pinned certificate (exists), device pairing (exists), PIN lockout after 5 failed tries.
- Every permission is checked **on the Hub**, not just hidden in the UI.

---

## 9. Phases

| Phase | Work | Exit test |
|---|---|---|
| **P0: Strip down** (1 wk) | `pos-only` branch; remove modules and pages (§3); new baseline schema; start flow with device-type choice; full-screen modes | The app builds with warnings as errors; login opens straight into Retail, Restaurant or Production; the remaining tests pass |
| **P1: erp-saas sync API, read side, and pairing** (2–3 wks) | `pos_hubs` and `pos_hub_devices` tables, **POS → LAN servers** pages (add or replace a server, devices list, revoke), Server PC pairing, device type, branch and zones set during LAN pairing, device heartbeat, Sanctum `pos-hub` token, `/bootstrap`, `/changes`, `/stock`, `/auth/verify`, PIN hashing; branch POS mode setting | A Server PC pairs with erp-saas; 2 restaurant PCs, 1 retail PC and 1 production screen pair with it with no internet and then appear in erp-saas → Devices; revoking one there logs it out. The Hub downloads a real company's full catalog, users, tables and settings; changing a price in erp-saas reaches the Hub in under 1 minute |
| **P2: Parity, Retail** (2 wks) | Every 🔁 and 🆕 row in §4.2, the receipt templates, pay receipts, EOD and day close, measurement modal, pay balance | A side-by-side script of 30 retail cases gives the same totals, tax and receipt as erp-saas |
| **P3: Parity, Restaurant and Production** (2–3 wks) | Every 🔁 and 🆕 row in §4.3 and §4.4, cart drafts, guest checks, table management, reassign tables, idle lock | 3 restaurant tills and 2 production screens: send, split, join, move, transfer, void, pay; screens update in under 1 s; nothing lost after pulling the network cable on a till mid-order |
| **P4: Sync, write side** (2–3 wks) | Outbox, `CloudSyncService`, `/push`, `pos_sync_inbox`, services extracted in erp-saas, quarantine screens, ID mapping, document series (after D1) | 500 mixed events applied; `/push` sent 3 times gives no duplicates; erp-saas sales, stock and accounting match the web POS for the same cases |
| **P5: Offline and failure drills** (1–2 wks) | Till offline mode (retail and restaurant quick sale), reconciliation, backups and restore, Hub status page | **72 hours with no internet**, 10 tills and 2,000 sales, then reconnect: every sale, payment, void and shift is in erp-saas, reconciliation is 100%, 0 lost and 0 duplicated. Hub power cut mid-sale: no half-saved sale |
| **P6: Release** (1 wk) | Installer (Server / Till / Production screen), auto-update from the Hub, PT/EN user guide, setup sheet | Clean install on minimum-spec PCs, a simulated busy day, an update rolled out from the Hub |
| P7: optional | Standby Hub with replication; layout editing from the desktop | — |

**Total:** about 11–14 weeks for one developer, P0–P6.

---

## 10. Decisions (all decided 2026-12-08)

| # | Question | Recommendation |
|---|---|---|
| D1 | Offline document numbering | ✅ **Decided:** prefix with the app/device ID, e.g. `FR T03/2026/000123`; user ID stored and printed on each receipt (§6.4) |
| D2 | Can a LAN branch still sell from the web POS? | ✅ **Decided:** no. `pos_mode = lan` makes the web POS read-only for that branch |
| D3 | One Hub for several branches (e.g. a food court)? | ✅ **Decided:** allowed. A Hub is paired to a list of branches |
| D4 | Keep shift report and day summary prints even though "no reports"? | ✅ **Decided:** keep the shift report (80 mm and A4) |
| D5 | Pay customer invoices offline? | ✅ **Decided:** allowed against the last synced list; erp-saas turns any overpayment into customer credit and flags it for review |
| D6 | What does a restaurant till do when the Server PC is down? | ✅ **Decided:** a "server down" banner, plus quick takeaway sales with direct kitchen printing; open tables wait for the server. Standby Hub in P7 |
| D7 | Layout designer on the desktop? | ✅ **Decided:** no for now; it stays in erp-saas |

---

## 11. Source references (erp-saas)
- Controllers: `app/Http/Controllers/PosController.php` (6,753 lines), `PosShiftController.php`, `PosTableController.php`, `PosProductionController.php`, `PosAreaController.php`, `PosRestaurantLayoutController.php`, `PosRestaurantSettingsController.php`, `PosPrinterController.php`, `PosPrinterAgentApiController.php`
- Views: `resources/views/pos/index.blade.php` (retail), `index-restaurant.blade.php`, `restaurant.blade.php` (table modals), `pin-entry.blade.php`, `show.blade.php` (payment), `receipts/*`, `templates/*`, `pos_production/index.blade.php`, `pos_shift/*`
- Routes: `routes/web.php` lines ~2512–2604 and ~3021–3043; `routes/api.php` (printer agent, Sanctum group)
- Models: `Pos`, `PosProduct`, `PosPayment`, `PosShift`, `PosTable`, `PosArea`, `PosTableAssignment`, `PosCashDrop`, `PosCashIn`, `PosDayClosed`, `PosAuditLog`, `PosLineIngredientSubstitution`, `PosPrinter`, `PosBranchPrintConfig`
- Existing offline sync to reuse ideas from: `PosController::sync()` / `syncStatus()` with `client_order_id`
