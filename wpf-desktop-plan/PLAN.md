# ERPPOS (.NET WPF) — Plan

A Windows desktop version of the `erp-saas` ERP. **One MariaDB database on a server PC** in the shop/office. All PCs work **live (real time)** against it over the **LAN**. **POS tills keep selling when the server is down**, using a small offline queue (architecture **option C**, decided).

> **Offline LAN app: no internet needed.** The server PC is inside the shop/office, so all PCs and all modules work in real time over the local network even with no internet. Only optional extras use the internet: email sending (queued), licence check (with an offline grace period) and later cloud sync (Phase 10). If the server PC itself is down, POS tills keep selling (§3.3) and the other screens wait for it.
>
> **New build, same features.** `erp-saas` is an old Laravel project with broken and messy parts. It is used **only as the feature reference**: *what* the system must do. The .NET app is designed fresh, with a **clean database schema, a clean solution/file structure and fixed workflows** (§2.2, §3.0). Where an erp-saas flow is broken or awkward, the .NET app improves it instead of copying it. Feature list = erp-saas; code, tables and flows = new.
>
> **Compact, responsive UI:** a modern, clean and compact UI that runs well on **tablets and small laptops** (from 1280×800 / 1366×768, touch or mouse) as well as large screens (§2.4).
>
> **Detailed specs** (erp-saas behaviour → problems → new design): [Products, stock, warehouses & branches](specs/PRODUCTS-INVENTORY.md) · [Accounting & business mapping](specs/ACCOUNTING.md) · [Login, switch user, approvals & POS permissions](specs/LOGIN-POS-SECURITY.md) · [Printable documents](PRINT-DOCUMENTS.md). **Work plan by phase and module:** [phases/](phases/README.md).
>
> Assumptions:
> - Database: **MariaDB** (MySQL-compatible, free), on one server PC. (Decision 1, decided.)
> - One company per installation. **Super Admin is ignored** (no plans, coupons, orders, referrals, SaaS payment gateways, landing page).
> - **Excluded modules:** CRM, Project, Support, Hotel Management, printer agent (ESC/POS), Documents & Import/Export. (**HRM, document printing and kitchen/bar tickets are included.**)
> - Everything else in `erp-saas` is included.

---

## 1. Source system (feature reference only)

The controller and service names below show **where each feature lives in erp-saas**, so nothing is missed. They are not a design to copy.

`erp-saas` is a Laravel app with about **349 models**, **476 migrations**, **~1,600 web routes**, about 120 service classes, plus the `HotelManagement` module (excluded) and a .NET 8 `printer-agent` (excluded). Data is multi-tenant through a `created_by` column (276 models), with auto-increment integer IDs.

### 1.1 Modules INCLUDED in the desktop app

| # | Module | Main source (controllers / services / models) |
|---|--------|-----------------------------------------------|
| 1 | **Company setup & settings** | `SystemController`, `BranchController`, `TaxController`, `CustomFieldController`, `DocumentLayoutController`, `LanguageController`, `EmailTemplateController`, `NotificationTemplatesController`, `IpRestrict`, `TotpService` |
| 2 | **Users, roles, permissions** (company level only) | `UserController`, `RoleController`, `PermissionController`, `RolePermissionUiCatalog`, `SidebarMenuPermissionCatalog`, `CompanyUserRoleService` |
| 3 | **Dashboard** | `DashboardController` |
| 4 | **Products & services** | `ProductServiceController`, categories, units, `ProductVariant`, `ProductKitItem`, `ProductRecipe(+Alternative)`, `ProductOptionItem`, `ProductIdentifier` (barcodes), `PriceLevel`, `ProductExpiryLot`, `ProductBatchMonitorController` |
| 5 | **Inventory / warehouses** | `WarehouseController`, `WarehouseTransferController`, `WarehouseLossController`, `ProductStockController`, `StockAudit`, `StockIntroduction`, `LowStockNotification*`, `ProductWarehouseStockAlert`, `NegativeStockAuthorizationService`, FEFO/batch services |
| 6 | **Sales** | `Customer*`, `QuotationController`, `ProformaController`, `ProposalController`, `InvoiceController`, `DeliveryNoteController`, `CreditNoteController` (+refunds), `CustomerCreditService`, `RevenueController`, `BranchSalesTargetController` |
| 7 | **Recurring billing** | `BillingContractController`, `Billing*Service` (occurrences, invoices, reminders, renewals, reports) |
| 8 | **Purchases** | `VenderController`, `PurchaseQuotationController`, `PurchaseProformaController`, `PurchaseController`, `PurchaseDeliveryNoteController`, `BillController`, `BillCreditNoteController`, `DebitNoteController`, `PurchaseCommitmentService` |
| 9 | **Expenses** | `ExpenseController`, `ExpenseCategoryController`, `ExpenseRecordController` |
| 10 | **Retail POS** | `PosController`, `PosShiftController`, cash in/drop, day close, `PosAuditLog*`, `PosEodReportService`, `PosShiftReportService`, `PosToInvoiceService`, stock deduction services |
| 11 | **Restaurant POS** | `PosAreaController`, `PosTableController`, `PosRestaurantLayoutController`, `PosRestaurantSettingsController`, `PosProductionController`, `PosRestaurantRoleService`, `RestaurantItemTransferService` |
| 12 | **Kitchen** | `Kitchen*Controller` (recipes, production plans/orders, requisitions, stock, losses, buffet, daily specials, cost control, reports) and the matching `Kitchen*Service` classes |
| 13 | **Accounting** | `ChartOfAccount*`, `JournalEntryController` (+import), `BankAccountController`, `BankTransferController`, `BankReconciliationController`, `BudgetController`, `FiscalYearClosingController`, `Services/Accounting`, `BalanceSheetReportService`, `TrialBalanceReportService`, `BusinessDayLockService`, `DocumentVoidService` |
| 14 | **Cost centres & dimensions** | `CostCentre*` controllers/services, `GlDimensionController`, `DimensionPostingService`, `DimensionReportService`, `AllocationEngine` |
| 15 | **Treasury** | All `Treasury*Controller` + `Treasury*Service` (accounts, receipts, payments, batches, petty cash, advances, cash sessions, recurring, forecasts, reconciliation, alerts, reports) |
| 16 | **Fixed assets** | All `FixedAsset*Controller` + services (acquisition, depreciation, transfer, maintenance, verification, disposal, reports) |
| 17 | **Management reporting** | `Management*Controller`, `ManagementDocument*`, `MonthlyManagementData`, `ManagementReportExport` |
| 18 | **Tax & statutory reports** | `MonthlyVatReportController`, `IrpcReportController`, `IrpcCalculationService`, `DreReportController`, `CreditDebitNoteReportsController`, `AnalyticalReportController`, `ReportController`, `ProductReportsController` |
| 19 | **Transport** | `RoadTransportRecordController`, `RoadManifestController` |
| 20 | **HRM & payroll** | **Core:** `EmployeeController` (+documents), `DepartmentController`, `DesignationController`, `DocumentController`, `EmployeeWeeklyShiftService`. **Time:** `AttendanceEmployeeController`, `BiometricAttendanceController`, `EmployeeAttendanceScheduleService`, `LeaveController`, `LeaveTypeController`, `HolidayController`, `OvertimeController`. **Payroll:** `SetSalaryController`, `AllowanceController`/`AllowanceOptionController`, `CommissionController`, `LoanController`/`LoanOptionController` (`EmployeeLoanScheduleService`), `SaturationDeductionController`/`DeductionOptionController`, `OtherPaymentController`, `BenefitPaymentController`, `PayslipTypeController`, `PaySlipController`, `PayrollAccountingService`, `PayrollTaxService`, `PayrollDimensionController`/`Service`, payslip cost-centre split. **Tax reports:** `HrmTaxReportController`, `MonthlyIrpsReportController`, `IrpsModel22ReportService` (IRPS brackets/withholding). **Performance:** `IndicatorController`, `AppraisalController`, `GoalTrackingController`, `GoalTypeController`, `CompetenciesController`, `PerformanceTypeController`. **Training:** `TrainingController`, `TrainerController`, `TrainingTypeController`. **Recruitment:** `JobController`, `JobCategoryController`, `JobStageController`, `JobApplicationController`, `InterviewScheduleController`, `CustomQuestionController`, offer/joining letters, experience certificate, NOC. **Employee lifecycle:** `AwardController`/`AwardTypeController`, `PromotionController`, `TransferController`, `TravelController`, `ComplaintController`, `WarningController`, `ResignationController`, `TerminationController`/`TerminationTypeController`. **Company:** `AnnouncementController`, `EventController`, `MeetingController`, `CompanyPolicyController` |
| 21 | **Document printing** | All ~92 printable documents and reports of the included modules: see **[PRINT-DOCUMENTS.md](PRINT-DOCUMENTS.md)**. erp-saas sources (`DocumentLayoutController`, templates 1–13, `UtharaPrintRenderer`, `MozambiqueStandardRenderer`, print settings) are replaced by **one designed template per document, fixed 80 mm / A4 / label format and one branding** from Settings. Printing goes through Windows printers. |

### 1.2 Modules EXCLUDED

| Excluded | What is left out |
|----------|------------------|
| **Super Admin** | `Plan*`, `Order`, `Coupon`, `Referral*`, all online payment gateways (Stripe, PayPal, Razorpay, …), `LandingPage` module, `DevToolController` |
| **CRM** | Leads, deals, pipelines, stages, sources, labels, clients, contracts, form builder |
| **Project** | Projects, tasks, stages, milestones, timesheets, time tracker, bugs, project expenses/reports |
| **Support** | Support tickets and replies |
| **Documents & import/export** | `ImportController`, general Excel imports/exports (`app/Imports`, `app/Exports`), `DucumentUploadController`. Module-specific imports and report exports stay in their modules (e.g. journal import, fixed-asset import). |
| **Printer agent** | `printer-agent`, raw ESC/POS printing, `PosPrinterAgent*` pairing/heartbeat/agent queue (`PosPrinterAgentService::enqueueProductionJobs`). **Document printing and kitchen/bar ticket routing are included**, through Windows printers (module 21, §3.2a). |
| **Hotel Management** | `Modules/HotelManagement` (rooms, bookings, calendar, add-ons, folios, hotel accounting settings), `NightAuditOrchestratorService`, `KitchenOccupancyService`, `HotelPermissionCatalog` |
| **Other online-only** | Chatify messenger, Zoom, Google Calendar, broadcasting |
| **Links into excluded modules** | POS **"charge to room"** / hotel folio (`HotelPosChargeService`, `hotel_folio_id`); kitchen production plan **hotel occupancy** (`KitchenOccupancyService`, replaced by a manual expected-guests field); expense `project_id` / `task_id` (AUDIT D6, D24) |

**Dependency note:** fixed-asset assignments/transfers, treasury advances/payments and payroll commissions point at HRM `Employee`. HRM is included, so they keep pointing at `Employee` as in erp-saas. The **employee core** (employee, department, designation, branch link, bank details) is built in **Phase 0**, because those modules come before the full HRM phase. Payroll journal postings are kept (`PayrollAccountingService`). Zoom meetings stay excluded; HRM meetings are kept without Zoom.

---

## 2. Target architecture (option C)

```
          ┌──────────────────────────── LAN ────────────────────────────┐
          │                                                             │
  ┌───────┴────────┐   ┌──────────────────┐   ┌──────────────────┐      │
  │ Back-office PC │   │ POS till 1       │   │ POS till 2       │      │
  │ WPF (online)   │   │ WPF              │   │ WPF              │      │
  │                │   │ + POS cache &    │   │ + POS cache &    │      │
  │                │   │   offline queue  │   │   offline queue  │      │
  └───────┬────────┘   └────────┬─────────┘   └────────┬─────────┘      │
          │     HTTPS/JSON API + live updates (SignalR) │               │
          └──────────────┬──────┴───────────────────────┘               │
                 ┌───────┴───────────────────┐                          │
                 │ SERVER PC (also a till)   │                          │
                 │ ERP Hub (Windows service, │                          │
                 │ ASP.NET Core, Kestrel)    │                          │
                 │ ── all business logic     │                          │
                 │ MariaDB ── the ONE        │                          │
                 │ database                  │                          │
                 │ discovery, jobs, backups  │                          │
                 └───────────────────────────┘                          │
          └─────────────────────────────────────────────────────────────┘
```

- **One database:** MariaDB on the server PC holds all company data. There is no database on the other PCs, except the small POS cache described below.
- **Real time while the server is reachable:** every save goes straight into the one database, so all PCs see the same stock, prices, invoices and balances immediately. Open screens refresh themselves through **SignalR** (table status, new orders, stock alerts, price changes).
- **The PCs are clients of the Hub API.** The WPF app calls the **ERP Hub** (ASP.NET Core, Windows service) for everything. The Hub runs the business logic (`ErpPos.Application`), checks permissions, and is the only thing that talks to the database. No database password is ever stored on a PC.
- **Server down:**
  - Back-office screens show "Server not reachable, retrying…" and wait.
  - **POS tills keep selling** from their local cache and queue the sales (§3.3).
- **Any PC can be the server:** on first run the user picks "Make this PC the server", "Connect to a server on the network" or "Standalone" (§2.3). The server PC shows its **IP address, port and pairing code**.
- **Auto discovery:** the Hub answers a UDP broadcast (port 47800), so clients find it with no typed IP. Manual IP is the fallback.
- **Standalone:** a single PC runs the database + Hub on itself and is its own server. Other PCs can join later with no data move.

### 2.1 Technology

| Concern | Choice |
|---------|--------|
| Runtime | **.NET 10 (LTS)**, x64 |
| UI | **WPF**, MVVM with `CommunityToolkit.Mvvm`, own design system on top of **WPF-UI** or **MaterialDesignInXaml** (decision 2); compact / comfortable / touch density; responsive layouts (§2.4) |
| DI / hosting | `Microsoft.Extensions.Hosting` in both WPF and Hub |
| Database | **MariaDB** only (server PC). Money and quantities use real `DECIMAL` columns. (Decided over SQL Server Express; see Decision 1.) |
| ORM | **EF Core**, only in the Hub. For MariaDB: **Pomelo** (MIT), with EF pinned to the newest version Pomelo supports. Avoid Oracle's official MySQL EF provider (GPL). One migrations set. |
| Hub | ASP.NET Core (controllers/minimal API + **SignalR**) on Kestrel, installed as a **Windows Service** (`UseWindowsService`) |
| Client ↔ Hub | Typed HTTP client from shared `ErpPos.Contracts` DTOs; JSON; API versioned (`/api/v1`) |
| POS offline cache | One small **local file per till** (`Microsoft.Data.Sqlite`, no EF): cached products/prices/cashiers + queued sales. It is only a cache and queue, never the company database. |
| Documents / printing | **One quality template per document type, fixed format: 80 mm for POS receipt / kitchen ticket / till slips, A4 for everything else including quotations and all reports.** One company branding (document logo, footer, company block, accent colour) from Settings; no user template or size switching ([PRINT-DOCUMENTS.md](PRINT-DOCUMENTS.md)). **QuestPDF** vector PDFs, rendered in the Hub. POS receipts are also rendered **on the till** so they print offline. WPF preview window: **Print / Save PDF / Email**. Printing is ordinary **Windows printing** (PDF → page images → WPF print), with a printer + paper + copies setting per document type per PC, and silent printing for POS receipts. The cash drawer opens through the receipt printer driver. |
| Excel | **ClosedXML** (module-specific imports such as journal import, statutory exports) |
| Barcodes / QR | ZXing.Net |
| Charts (dashboard) | LiveCharts2 |
| Logging | Serilog (rolling files), on clients and Hub |
| Passwords / 2FA | BCrypt, TOTP (Otp.NET) |
| Installer | **Inno Setup** (Inno Setup 6 is already on the dev PC): **one** `ERPPOS-Setup.exe` with the app, Hub and the database server. The role (server / client / standalone) is chosen in the first-run wizard (§2.3). |
| Tests | xUnit service tests (scenarios from the Laravel feature tests), Hub API integration tests against a throw-away database |

### 2.2 Solution layout: a modular monolith

Each business module is **self-contained**: its own domain, use cases, API, database mapping, documents and UI. Modules talk to each other only through small public contracts (interfaces/events), never through each other's tables. Compare erp-saas: 300+ flat controllers, a 149-function `Utility` god class, and logic spread across controllers and views.

```
ErpPos.sln
├─ src/
│  ├─ Platform/                         shared, module-independent
│  │  ├─ ErpPos.SharedKernel               base entity, Money, Quantity, Result, domain events, clock, IDs (UUIDv7)
│  │  ├─ ErpPos.Platform.Hub               host: Kestrel, auth, SignalR hub, discovery, pairing, jobs, backups, licence, updates
│  │  ├─ ErpPos.Platform.Data              DbContext base, conventions, migrations runner, audit + outbox interceptors
│  │  ├─ ErpPos.Platform.Numbering         Document Series (locked, gap-free) — §3.4
│  │  ├─ ErpPos.Platform.Posting           posting engine (rules → journal), used by every module
│  │  ├─ ErpPos.Platform.Documents         QuestPDF engine, layout designer model, print/preview/email
│  │  ├─ ErpPos.Platform.Client            typed API client, retry, offline detection, server discovery
│  │  └─ ErpPos.Platform.Desktop           WPF shell, design system (§2.4), navigation, dialogs, controls
│  │
│  ├─ Modules/                          one folder per business module (same shape everywhere)
│  │  ├─ Settings/ Identity/ Products/ Inventory/ Sales/ Purchases/ Expenses/
│  │  ├─ Pos/ Restaurant/ Kitchen/ Accounting/ CostCentres/ Treasury/
│  │  ├─ FixedAssets/ Billing/ Management/ Tax/ Transport/ Hrm/ Payroll/
│  │  │
│  │  └─ <Module>/                      e.g. Modules/Sales/
│  │     ├─ ErpPos.Sales.Domain            entities, value objects, rules (no EF, no UI)
│  │     ├─ ErpPos.Sales.Application       use cases (commands/queries), validation, permissions
│  │     ├─ ErpPos.Sales.Infrastructure    EF mapping, queries, posting rules, document layouts
│  │     ├─ ErpPos.Sales.Contracts         DTOs + public interfaces/events other modules may use
│  │     ├─ ErpPos.Sales.Api               Hub endpoints + SignalR messages for this module
│  │     └─ ErpPos.Sales.Desktop           WPF views + viewmodels for this module
│  │
│  └─ PointOfSale.Offline/                      till cache + sale queue + uploader (local file)
├─ tests/   (per module: Domain, Application, Api; plus end-to-end two-PC tests)
├─ docs/    (feature specs per module, schema diagrams, decisions log)
└─ installer/  (erppos-setup.iss — one installer, §2.3)
```

Rules:
- **Dependency direction:** Desktop → Contracts → (over HTTP) Api → Application → Domain. Infrastructure plugs in from outside. Domain depends on nothing.
- **Same folder shape in every module:** a developer who knows `Sales` can find everything in `Treasury`.
- **One database, separate schemas per module** (MariaDB databases or table prefixes: `sales_*`, `inv_*`, `acc_*`…). Cross-module links are by ID through contracts, so a module can be tested alone.
- The **menu** is built from what each module registers (menu items + permission keys). There is no central hard-coded sidebar like `SidebarMenuPermissionCatalog`.

### 2.4 UI design: compact and responsive

The app must work well on **small laptops (1366×768), tablets (1280×800, touch) and 10–11" Windows tablets**, as well as full-HD and larger screens.

| Topic | Design |
|-------|--------|
| **Density modes** | **Compact** (default for back office: 28–32 px rows, small padding), **Comfortable**, and **Touch** (POS, production screen: 44–48 px targets). Per user / per PC setting. |
| **Responsive breakpoints** | **< 1100 px:** navigation collapses to an icon rail or hamburger; master–detail becomes one pane with back navigation; forms use one column. **1100–1600 px:** two-pane layouts, two-column forms. **> 1600 px:** three panes / side panels. Built with adaptive layouts (visual states on window width), not fixed sizes. |
| **Lists** | Virtualized data grids with column chooser, compact rows, frozen first column, horizontal scroll inside the grid only. On narrow widths they switch to card rows with the key fields. |
| **Forms** | Grouped sections that wrap; important fields first; long forms in tabs or steps. No form wider than the screen; no page-level horizontal scroll. |
| **POS screen** | Two layouts: **landscape** (cart left, product grid right) and **narrow/portrait** (cart as a bottom sheet). Big touch keys, on-screen numpad, works with only a barcode scanner and touch. |
| **Production screen** | Full-screen, large cards, readable from a distance; auto-fits 1280×800 to 4K. |
| **Scaling** | Per-monitor DPI aware (100–200%), vector icons, no bitmaps for UI, minimum text 12 px (compact) / 14 px (touch). |
| **Keyboard** | Full keyboard use in back office: shortcuts for new/save/search, Enter to move between fields, F-keys on POS. |
| **Theme** | One design system in `ErpPos.Platform.Desktop`: colours, typography, spacing tokens, light/dark, so every module looks the same. |
| **Testing** | Every screen is checked at 1280×800, 1366×768 and 1920×1080, at 100% and 150% scaling, before it is called done. |

The UI toolkit choice (decision 2) must support compact density: **WPF-UI (Fluent, MIT)** or **MaterialDesignInXaml with dense styles**, themed through our own design tokens either way.

### 2.3 First-run setup: choose this PC's role

There is **one installer** (`ERPPOS-Setup.exe`) with the WPF app, the Hub service and the database server. Service and firewall steps need administrator rights. They run elevated through the installer, or behind one UAC prompt, never by running the whole app as admin. On first launch, a setup wizard asks:

```
┌──────────────────────────────────────────────────────────┐
│  How will this PC be used?                               │
│                                                          │
│  (•) Make this PC the SERVER                             │
│      Other PCs on the network connect to this one.       │
│                                                          │
│  ( ) Connect to a SERVER on the network                  │
│      Servers found:  ▸ SHOP-MAIN  192.168.100.20:5080    │
│                      [Search again]  [Enter IP manually] │
│                                                          │
│  ( ) Use on this PC only (standalone)                    │
│                                                          │
│                                   [Back]  [Next]         │
└──────────────────────────────────────────────────────────┘
```

**A. "Make this PC the server"**
1. The app starts the bundled database as the Windows service `ErpPosDb` and creates the database. It makes a random DB password, which never leaves this PC.
2. It installs and starts the **ERP Hub** Windows service (`ErpPosHub`). It runs at boot, even with no user logged in.
3. It adds Windows Firewall rules for the Hub port (default **5080**, changeable) and UDP discovery (**47800**), for Private networks only.
4. It creates the company, the **first admin user (name + PIN + recovery key, shown once and printed on the setup sheet)** and the settings, through the setup wizard. This is the only place an account is created without an admin.
5. This PC is **also a normal client and POS till** (decided). It talks to its own Hub over `localhost` and has the same POS offline queue, so it keeps selling even while the Hub service restarts.
6. It shows the **Server connection card**, which other PCs use to connect:

```
┌──────────────── Server connection details ────────────────┐
│  Server name :  SHOP-MAIN                                 │
│  Address     :  192.168.100.20 : 5080      [Copy]         │
│  Pairing code:  482 913   (valid 10 min)  [New code]      │
│  [QR code]  ← scan / photo for setup on other PCs         │
│                                                           │
│  Connected PCs: POS-1 (online) · POS-2 (offline, 3 sales  │
│                 waiting)                                  │
│  [Save setup sheet (PDF)]                                 │
└───────────────────────────────────────────────────────────┘
```

   - The card is always available later under **Settings → Server → Connection details**, and from the tray icon.
   - It lists **all of this PC's LAN IPs** (Wi-Fi and Ethernet). It warns when the IP comes from DHCP and suggests a **fixed IP / router DHCP reservation**, and recommends **wired Ethernet** for the server PC. Discovery still finds the server if the IP changes.
   - The Hub also **announces itself** on the LAN (UDP broadcast replies + mDNS `_erphub._tcp`), so most PCs never need to type the IP.

**B. "Connect to a server on the network"**
1. The app searches the LAN by UDP broadcast and lists the servers it finds (name + IP). If none appear, the user types the IP:port from the server's connection card.
2. The user enters the **pairing code**. The Hub registers this PC (device name, ID) and returns a device token. The app checks and pins the Hub's certificate fingerprint (see §4).
3. The user logs in. Nothing else is downloaded, because data lives on the server. If the PC is marked as a **POS till**, it fills its POS cache (§3.3).
4. The server address is saved. If the server moves to a new IP, the client finds it again by discovery, matching the server's unique ID, not its IP.

**C. "Standalone"**
- Same as A, but with no other PCs expected and no firewall rules. Later: **Settings → Server → "Allow other PCs to connect"** turns it into a normal server (opens the firewall, shows the connection card).

**Changing role later** (Settings → Server, admin only):
- **Move server to another PC:** backup on old → restore on new (wizard guided). Clients follow the server ID through discovery.
- Unpair / revoke a PC from the server's "Connected PCs" list.

---

## 3. Data design

### 3.0 New schema, not the erp-saas schema

The .NET database is **designed fresh**. erp-saas tables are read only to learn which **data and features** exist. Problems found in erp-saas that the new design must **not** repeat:

| erp-saas problem (seen in the code) | New design |
|-------------------------------------|------------|
| Multi-tenancy by `created_by` = owner user ID in 276 tables; global defaults stored under `created_by = 1` | One company per install (`CompanyId` kept for cloud), **typed settings tables** per module |
| Integer auto-increment IDs, `default(0)` instead of NULL for "no link" (e.g. `employee_id default 0`), few foreign keys | UUIDv7 keys, **real foreign keys**, NULL for "none", unique and check constraints |
| Numbers by `max + 1` → duplicates under load | Locked Document Series (§3.4) |
| Stock as quantity columns changed in many places (`warehouse_products.quantity`, decrements in 6+ files) | **Stock ledger** (movements are the truth) + a maintained balance table, updated in one service only |
| Each document type has its own copied tables and code (invoice, proforma, quotation, proposal, bill, purchase, vendor quote, purchase proforma, credit/debit notes…) | **One document model** per side: shared header/line/tax/payment structure with a `DocumentType`, plus type-specific extension tables where really needed. Conversions (quotation → proforma → invoice) are links, not copies. |
| Business logic inside huge controllers (`PosController` 6,552 lines) and Blade views | Use cases in `Application`, rules in `Domain`, thin API endpoints |
| Settings as key/value strings, read everywhere (`Utility::settings()`) | Typed settings records per module, validated, cached in the Hub |
| Typos and duplicates (`Vender`, `DucumentUpload`, `warehouse` model, `DashboardController_bkp`, `index.blade copy 2.php`) | Consistent English naming, one implementation per feature |
| Hard links to excluded modules (hotel folio in POS, project on expenses, hotel occupancy in kitchen) | Modules only depend on included modules' public contracts |
| Page reloads for live data (production screen reloads every 60 s) | SignalR push |
| Statuses as free strings in many places | Enums / lookup tables with allowed transitions (state machines) per document |

**Schema conventions:**
- `snake_case` table and column names, singular entity classes, plural tables.
- One prefix per module (`inv_`, `sal_`, `pur_`, `pos_`, `acc_`, `trs_`, `fa_`, `hrm_`, `pay_`…).
- Every table has the columns in §3.1. Money `DECIMAL(19,4)`, quantity `DECIMAL(19,6)`, rates `DECIMAL(9,6)`. Dates are UTC `DATETIME(6)`, with a business date column where the business day matters.
- Indexes for every FK and every list filter. Large tables (stock moves, journal lines, POS lines) are designed for millions of rows (covering indexes, archive by fiscal year).
- An **ERD per module** lives in `docs/`, and is reviewed before the module is built.

**Flows:** each module starts with a short **feature spec**: what erp-saas does, what is broken or awkward there, and the improved flow. It is agreed before coding. Examples to improve are listed per phase in [phases/](phases/README.md).

### 3.1 Schema rules

| Column | Purpose |
|--------|---------|
| `Id` **GUID (UUIDv7)** | Lets tills create sales offline with no ID clashes, and keeps future cloud sync simple. Replaces auto-increment IDs. |
| `CompanyId` | Kept for cloud multi-company later; one value per install (replaces `created_by`) |
| `BranchId` | Where relevant |
| `CreatedAt / UpdatedAt` (UTC) | |
| `CreatedBy / UpdatedBy` (UserId) | Audit |
| `DeviceId` | Which PC made the change |
| `Version` (concurrency token) | **Optimistic locking:** if two users edit the same record, the second save gets "this record was changed by X, reload?" instead of silently overwriting |
| `IsDeleted` | Soft delete for master data still referenced by documents |

Money and quantities are `DECIMAL(19,4)` / `DECIMAL(19,6)` columns. Every write runs in **one database transaction** in the Hub, including the document, stock movements and journal entries.

### 3.2 How clients work with the Hub (real time)

- **Every screen reads and writes through the API.** Lists use server paging, search and filters. Nothing is copied to the PC.
- **Real time:** a save is visible to every other PC as soon as it commits. Screens that must stay current (POS stock, restaurant tables, kitchen orders, dashboard, approvals) get a SignalR message and refresh within about a second, without the user pressing refresh.
- **Validation and permissions run in the Hub,** so a modified client can't bypass them. The WPF app also checks them, but only to hide buttons.
- **Stock and credit rules are always checked live** against the one database: negative stock, FEFO lots and credit limits. The only exception is offline POS sales (§3.3).
- **Shared live state** (restaurant tables, open orders): editing an open order takes a short lock ("Table 5 is open on POS-2"). Every other screen sees the change immediately.
- **Connection loss:** the client retries with backoff. Back-office screens show a banner and disable Save until the server is back. Unsaved form data stays on screen.

### 3.2a Restaurant: send to production + Production screen (port of erp-saas)

erp-saas flow (`PosController::sendToProduction`, `PosProductionController`, `pos_production/index`, `PosProduct`):

1. **Waiter sends the order to production** (`pos/send-to-production`). Only **new, unsent lines** are sent; lines already sent are not changed.
   - Before sending, it checks prepared kitchen batches (`KitchenPosSaleService::checkShortages`). If a dish has no prepared batch, the whole send is refused with the dish named.
   - Each line gets: status `pending`, `sent_at`, **prep time** (product `preparation_time`, else setting `pos_default_prep_minutes` = 15, or an order-level override from the prep-time modal), **print zone** (`kitchen` / `bar` / `both`, from `PosPrintRoutingService::resolvePrintZoneForProduct`), and target printer.
   - **Kitchen/bar tickets** are printed for the new lines, per zone.
2. **Production screen** (`pos-production`, permission `manage pos production` or POS manager):
   - Filters: branch (restaurant branches the user may access), **zone** (kitchen / bar; users with the Bar role see bar only, others kitchen), warehouse.
   - Shows lines of **open shifts** that are not cancelled, with status pending / in preparation / ready, oldest first.
   - Columns: table no., waiter, product, SKU, qty, notes, price, sent time, prep time, **overtime timer**, status.
   - Buttons per line: **In preparation**, **Ready** (`pos-production/line/{line}`). The ready time is recorded.
   - **Ingredient substitute:** when a recipe ingredient is out of stock in the line's warehouse and alternatives exist, the cook picks a substitute (`pos-production/line/{line}/substitute`, `PosLineIngredientSubstitution`), which changes the stock deduction.
   - Status legend (sent / in preparation / done); prep timers refresh every 15 s.
3. **Waiter side:** the restaurant POS shows each line's production status (ready → **served**; cancelled).

**In the .NET app:**
- Same features, redesigned in the `Restaurant` module (production use cases + a clean line state machine: pending → in preparation → ready → served / cancelled).
- **Live through SignalR** instead of erp-saas's 60-second page reload. A new order appears on the production screen at once (with an optional sound). "Ready" appears on the waiter's POS at once.
- The Production screen is a **full-screen WPF view** (touch-friendly, big buttons), usable on a kitchen PC or a wall screen, with its own login or role.
- **Kitchen/bar tickets:** printed on "Send to production" to the **Windows printer set per zone per branch** (kitchen printer, bar printer, `both` → both). This replaces `pos_printer_id` / the printer agent. A ticket layout is in PRINT-DOCUMENTS.md (#93).
- Needs the Hub online (shared live state). An **offline restaurant till** can still print the kitchen ticket locally and queue the order (§3.3, rule 6), but the Production screen only gets it when the server is back.

### 3.3 POS offline queue (the only offline part)

```
 Online:   till ── sale ──► Hub (posts sale + stock + journal in one transaction)
 Offline:  till ── sale ──► local queue ──(server back)──► Hub uploads in order
```

**Local file on each till** (`%ProgramData%\ErpPos\pos-cache.db`):

| Data | Purpose |
|------|---------|
| Product cache | Products, barcodes, prices/price levels, taxes, units, kits, options, stock-on-hand snapshot. Refreshed when the till opens, every few minutes while online, and right away through SignalR "price changed" messages. |
| Cashier cache | Cashier logins with BCrypt hashes / PINs and POS permissions, so cashiers can log in offline |
| Settings cache | Company/branch details, receipt layout, numbering series for this till |
| **Sale queue** | Each finished sale (lines, payments, cashier, shift, time, receipt number) as one record, status `waiting → uploaded` |

**Rules:**
1. **A sale always finishes.** If the Hub doesn't answer within about 3 seconds, the till saves the sale to the queue and completes it. A status pill shows "Offline: 4 sales waiting".
2. **Receipt numbers offline** come from the till's own series (e.g. `POS2-000123`). The Hub reserves a series per till, so they never clash (§3.4).
3. **Upload:** a background uploader sends queued sales in order when the Hub is back. Each sale has its GUID, so the Hub **ignores duplicates** if an upload is retried (idempotent). The Hub then posts each sale exactly as an online sale: stock movements, journals, shift totals.
4. **Stock problems after upload:** if offline sales took stock below zero or used up a batch lot, the sale is still accepted (the goods are gone). The Hub adds it to an **"Offline sales review"** list for a manager: negative stock, price changed since cache, cashier deactivated.
5. **What is blocked offline:** customer credit/on-account sales above the cached limit, returns of sales the till hasn't seen, day close and shift reports (the shift can be *closed* offline, but the Z-report is made after upload), and restaurant tables shared with other tills.
6. **Restaurant tills:** offline they work as "quick sale" only (no shared table orders), because table orders are shared live state.
7. A till that has been offline a long time (setting, e.g. 24 h) warns the cashier. After a longer limit (e.g. 72 h) it stops selling until it reaches the server, because cached prices are too old.

### 3.4 Document types, prefixes and numbering

**Every document type has its own prefix and its own number series**, as in erp-saas. The format is `prefix + 5-digit number` (`User::*NumberFormat`, `sprintf('%05d')`), and the next number is `max + 1` within that type (`PosController::invoicePosNumber`). Prefixes are set in **Settings → Company** (`settings/company`).

**POS payment modal** (`pos/show.blade.php`, used by both retail and restaurant POS `index-restaurant`):

| Field | Values in erp-saas | Rules |
|-------|--------------------|-------|
| **Document type** | `cash_sale` (Cash Sale), `credit_sale` (Credit Sale), `internal_consumption` (Internal Consumption); `Pos::DOCUMENT_TYPE_*`, `normalizeDocumentType()` | Each type has **its own series and prefix** (`assignPosSerialForDocumentType`). Changing the type before paying re-numbers the order in the new series. |
| **Payment method** | cash, card, credit, **mixed** (several payment rows), visa, M-Pesa, bank transfer, cheque, internal | Plus **tip**, **cash received / change**, and **credit terms** (when the user may give credit, `canGivePosCredit`) |
| Rules linking them | `applyDocumentTypePricing()` + `PosController` | **Internal consumption:** priced at **cost** (not sale price), payment method forced to `internal`, no tip, no money received, excluded from sales/invoices (`InvoiceCreationService`, `PosToInvoiceService`, shift report). **Credit sale:** payment forced to `credit` (customer + credit terms, customer credit ledger). **Cash sale:** credit/internal not allowed. |

**POS document prefixes (defaults):**

| Document | Setting key | Default prefix | Example |
|----------|-------------|----------------|---------|
| Cash sale | `pos_prefix` | `#PDV` | `#PDV00008` |
| Credit sale | `pos_credit_prefix` | `#CRD` | `#CRD00003` |
| Internal consumption | `pos_internal_prefix` | `#INT` | `#INT00012` |
| Restaurant pre-payment bill (Extrato de Conta) | `pos_bill_prefix` | `VAD` | `VAD00008` (same digits as the order) |

**Back-office document prefixes** (each its own series): `invoice_prefix`, `proforma_prefix`, `quotation_prefix`, `proposal_prefix`, `credit_note_prefix` (`#NC`), `debit_note_prefix` (`#ND`), `bill_prefix`, `purchase_prefix`, `purchase_proforma_prefix`, `vendor_quote_prefix`, `expense_prefix`, `journal_prefix`, and master-data codes `customer_prefix`, `vender_prefix`, `employee_prefix`.

**In the .NET app:**
- One **Document Series** table: document type, prefix, next number, padding (5), optional branch and **till**, active fiscal year. It is edited in Settings → Company → Numbering, with the same defaults as above.
- **Back-office documents** are numbered **by the Hub** inside the posting transaction: gap-free, in order, no offline issue.
- **POS documents** keep **one series per document type**. Because tills can sell offline (§3.3), each till also needs its **own range** inside each POS type, so the series key is *document type + till*. For example, `#PDV` on till 2 becomes `#PDV2-00008` (or `#PDV00008` per till, if the AT allows identical numbers on different tills). The Hub keeps the register and the last number of every series.
- Changing the document type in the payment modal re-numbers into that type's series (as erp-saas does). Offline, it takes the next number from this till's range for that type.
- The VAD bill number keeps "same digits as the order" behaviour.
- *Still to check: Mozambique AT rules on series per terminal, series per year, and certification (AUDIT B5). The exact till-series format depends on that answer.*

### 3.5 Accounting integrity

- Journal postings (`Services/Accounting`, `DimensionPostingService`) run **in the Hub, in the same transaction** as the document.
- **Posting engine + default chart of accounts are built in Phase 2**, so the first live shop has correct books from day one (AUDIT G2).
- Fiscal year closing, period locks (`BusinessDayLockService`), depreciation runs and allocation runs run in the Hub on the one database.
- Offline POS sales post with their **real sale date**. If that date falls in a closed period, the sale goes to the review list instead of posting.

### 3.6 Files

Logos, transport photos, fixed-asset documents, bank statement imports and management document imports are stored **on the server** (`%ProgramData%\ErpPosHub\files`) and served through the API. The only file on a till is the receipt logo in the POS cache.

### 3.7 Scheduled jobs and email

- The Kernel jobs run **only in the Hub**: stock alerts, billing invoice generation, billing reminders, treasury recurring, treasury forecast and prune jobs, plus customer-credit expiry. Each job has a "last run" record, and a missed day catches up when the Hub starts.
- **Email** is sent only by the Hub from an outbox table (SMTP from company settings), with retry. When there's no internet, messages wait.

### 3.8 Cloud sync (decided: yes, Phase 10)

The LAN Hub syncs **upwards** to a **Cloud Hub**: the same `ErpPos.Hub` code on a hosted server, multi-company.

```
PCs ⇄ LAN Hub (shop A) ⇄┐
                         ├⇄ Cloud Hub (all companies)
PCs ⇄ LAN Hub (shop B) ⇄┘          ⇅
                         Remote PCs / laptops (over internet)
```

- Only **Hub ↔ Cloud** needs real two-way sync. Tills and back-office PCs are not involved.
- Each shop keeps working when the internet is down. The cloud catches up later.
- **It enables:** multi-site companies (shared products, prices, customers, consolidated accounting), owners viewing reports from home, remote laptops and off-site backup.
- **Design needed then:** a change log in the LAN Hub (outbox), an ordered cursor with a safe high-water mark, and conflict rules for master data edited at two sites. Posted documents and stock movements are append-only, so they don't conflict.
- **Built in from Phase 0 so this stays cheap:** GUID keys, `CompanyId` on every row, append-only posted documents and stock ledger, and a versioned API.
- **Not the Laravel erp-saas database.** The desktop schema is new; a one-way bridge to erp-saas could be added later if needed.

---

## 4. Security & licensing

- **Login** ([specs/LOGIN-POS-SECURITY.md](specs/LOGIN-POS-SECURITY.md)):
  - The login screen shows **all active users of the terminal's branch as tiles**. The user taps their name and enters their **PIN**.
  - **No sign-up.** The first admin is created in the first-run wizard (name, PIN, **recovery key**). All other users are created by an admin.
  - PINs are hashed, with lockout after wrong attempts and idle auto-lock.
  - "Switch user" works without losing open orders or carts.
  - **Admin forgot PIN:** another admin resets it, or the recovery key is used, or a Windows admin runs "Reset admin" on the server PC.
  - POS tills also accept login offline from the cached user list.
- **Manager approval and POS permissions** (void sent items, delete sent items, cancel order, discounts, negative stock…): a configurable permission matrix per role, plus one approval dialog where the manager picks their name and enters their PIN. The approver is recorded (LOGIN-POS-SECURITY §3.4–3.5).
- Role and permission checks are ported from Laravel's permission names, so the default roles (and their permission sets) match erp-saas. They are **enforced in the Hub**; the client only uses them to show and hide UI.
- **Device pairing:** a one-time code (like `PosPrinterAgentPairing`) with rate limiting and expiry. Each PC gets a device token, stored with Windows DPAPI. Revoking a device blocks it immediately.
- **MariaDB listens on 127.0.0.1 only.** There is no firewall rule for port 3306; only the Hub on the same PC talks to it (AUDIT D26).
- **HTTPS on the LAN:** the Hub creates a **self-signed certificate** at setup. Its fingerprint is shown on the connection card and **pinned** by each client at pairing.
- **Local files are not encrypted** (decided). The POS cache sits in `%ProgramData%\ErpPos`, with folder permissions limited to the app's users and Administrators. It holds no database passwords, and cashier passwords are BCrypt hashes.
- **Version check:** the Hub tells clients the required app version. An older client gets "Update needed" and can download the update **from the Hub** (no internet needed). The API accepts the current and previous version during an update window.
- **Licence:** held by the Hub, checked at startup and daily, with an offline grace period. The licence issuer (Super Admin is excluded) is still open; see AUDIT G13.
- **Backups:** the Hub runs a nightly database dump (database + files) with rotation, plus a "Back up now" button and **restore** in Settings → Server. An optional second copy goes to a USB/network folder.

---

## 5. Starting data (new installs only)

**Decided:** this app is for **new installs only**. There is no migration from erp-saas databases. New companies start with:
- The setup wizard: company details, fiscal year, currency, taxes, first branch and warehouse, admin user.
- **Default chart of accounts** and document layouts, from the erp-saas seeders (a one-time copy into seed data).
- **Global defaults** that erp-saas keeps under Super Admin (`created_by = 1` settings) are moved into company settings or built-in defaults (AUDIT B7).
- Opening data is **entered on screen**: products, customers, vendors, opening stock (stock introduction) and opening balances (opening journal). General Excel import is excluded (the Documents & Import/Export module is out of scope).

---

## 6. Delivery phases

The source is large (~1,600 routes; ~108k lines in controllers), so this is a **multi-month port**. Each phase ends with something usable.

| Phase | Scope (detail: [phases/](phases/README.md)) | Result |
|-------|-------|--------|
| **0. Foundation** | Solution, Domain base classes, database + EF, Hub service + API + SignalR, typed client, **first-run role wizard (server / connect / standalone), server connection card (IP, port, pairing code, QR), firewall rules**, discovery, pairing + certificate pinning, version check, **user-tile + PIN login, approvals, permission catalogue**, **document engine + branding (80 mm / A4)**, UI design system, notification centre, audit log, login/roles/permissions, employee core (employee, department, designation), settings (incl. moved Super Admin defaults), branches, taxes, WPF shell + menu, Portuguese/English resources, Serilog, backup/restore, single installer v0 | PC 1 chooses "server" and shows its IP; PC 2 finds it, pairs, logs in and sees PC 1's changes in real time |
| **1. Products & inventory** | Products, categories, units, variants, kits, barcodes, price levels, warehouses, stock ledger, transfers, losses, stock audit, batches/expiry/FEFO, low-stock alerts | Stock is managed from any PC |
| **2. Retail POS** | POS screen (touch + barcode), shifts, cash in/drop, day close, returns, POS audit log, EOD/shift reports, POS → invoice, **POS offline cache + sale queue + uploader + offline sales review**, **customers (basic + credit), invoice from POS, chart of accounts + posting engine + Account Mapping, VAT Modelo A** | **First shop can go live** (correct stock and books) |
| **3. Sales & purchases** | Customers, vendors, quotations, proformas, proposals, invoices, delivery notes, credit/debit notes, payments, bills, purchase orders/deliveries, expenses, customer credit, sales targets; document layouts + PDF; email outbox | Full trading cycle |
| **4. Accounting** | Chart of accounts screens, journals + Excel import, bank accounts, bank transfers, reconciliation, budgets, trial balance, P&L, balance sheet, fiscal year closing, period locks | Books are complete |
| **5. Restaurant & kitchen** | Areas, tables, floor layout, live table orders (SignalR), **send to production + Production screen (kitchen / bar zones, live) + kitchen/bar tickets per zone printer**, restaurant roles, item transfer; kitchen recipes, production plans/orders, requisitions, kitchen stock, losses, buffet, daily specials, cost control, kitchen reports | Restaurant live |
| **6. Finance extensions** | Cost centres + dimensions + allocations, treasury (all sub-modules), fixed assets (all sub-modules), recurring billing contracts | |
| **7. HRM & payroll** | Employee files + documents, weekly shifts, attendance (+ biometric device import), leave, holidays, overtime; set salary, allowances, commissions, loans, deductions, other/benefit payments, payslip types, **payroll run + payslips (PDF) + payroll journal posting + cost-centre split**, IRPS withholding, HRM tax report, monthly IRPS / Model 22; performance (indicators, appraisals, goals, competencies), training, recruitment, employee lifecycle (awards, promotions, transfers, travel, complaints, warnings, resignations, terminations), announcements, events, meetings, company policy | Payroll runs and posts to the books |
| **8. Reports & statutory** | VAT monthly, IRPC, DRE, analytical, management reports, product reports, credit/debit note reports, statutory exports, transport records/manifests, dashboard widgets | |
| **9. Hardening** | Auto-update from Hub, performance tests (100k+ products, 1M+ sales lines, 10 tills), long-offline till tests, installer polish | Ready for general release |
| **10. Cloud sync** | Cloud Hub + LAN Hub ↔ cloud sync (§3.8) | Multi-site companies, remote access, off-site backup |

**Order rationale:** POS and stock come first because they give the fastest real use. The posting engine comes with POS so the books are right from the first sale. Accounting screens, restaurant and finance follow.

### 6.1 How each module is built (repeatable recipe)

1. **Feature inventory:** go through the erp-saas screens, routes, controllers and services of the module. List every feature, field, rule and print. Nothing is lost.
2. **Feature spec:** write the module's spec in `docs/`. It covers the features (same as erp-saas), the **broken or awkward flows found and how they are improved**, the state machines of its documents, and its permissions.
3. **Schema design:** a new ERD following §3.0, reviewed before coding.
4. **Domain + use cases** in the module's `Domain` / `Application`, with tests written from the spec (not copied Laravel tests).
5. **API + SignalR messages** in the module's `Api`, permissions enforced in the Hub.
6. **WPF screens** following the design system and responsive rules (§2.4), plus **every print of the module** (PRINT-DOCUMENTS.md).
7. **Acceptance:** compare with erp-saas feature by feature (parity checklist in MODULES.md); test at 1280×800 / 1366×768 / 1920×1080; two-PC test (PC 2 sees PC 1's save in real time, concurrency message, server stops mid-save → clean retry).

---

## 7. Risks & open questions

| Risk / question | Note |
|-----------------|------|
| **Size of the rebuild** | ~120 services plus ~108k lines of controller logic to *understand* (not copy). The risk is missing a feature hidden in a big controller or view. Mitigation: feature inventory + parity checklist per module (§6.1). |
| **Redesign scope creep** | "Improve the flow" can grow without limit. Each improvement is written in the module spec and agreed before coding; anything bigger than the module's budget goes to a later version. |
| **Fiscal rules (Mozambique)** | Invoice series per till, certified software requirements, and SAF-T export. Confirm before Phase 2. |
| **Server PC is a single point** | When it's down, back-office screens wait. Tills keep selling (§3.3). Mitigation: wired Ethernet, UPS, nightly backups plus a second copy, guided "move server" restore. |
| **Network quality** | Every back-office click is a network call. Fine on a wired LAN; slow or patchy Wi-Fi will feel sluggish. Keep screens' calls small (paging) and test on Wi-Fi. |
| **Cloud sync** | Decided: yes, in Phase 10 (§3.8). Real two-way sync is needed there (Hub ↔ cloud only). |
| **Super Admin later** | Licences/plans can come back as a cloud licence server without changing the desktop design. |
| **Payroll is legally sensitive** | IRPS brackets, social security (INSS) and payslip rules change yearly. Keep brackets as data (`IrpsBracket`), not code, and test payroll against real payslips from erp-saas before Phase 7 goes live. |
| **Biometric devices** | `BiometricAttendanceController` imports from devices. Find out which device models/protocols customers use before Phase 7. |
| **Hotel later** | Can be added back as a module later; nothing in the design blocks it. |

---

## 8. Decisions

1. ~~Database on the server PC: MariaDB or SQL Server Express?~~ **Decided: MariaDB.** No size limit, no RAM/CPU caps, light silent install, same SQL as erp-saas. EF Core through Pomelo, with EF pinned to the version Pomelo supports.
2. ~~UI stack?~~ **Decided: .NET 10 LTS + WPF + WPF-UI (Fluent, MIT) + CommunityToolkit.Mvvm**, themed through our own design tokens (§2.4). WPF-UI was chosen over MaterialDesign for its compact density and modern Windows 11 look.
3. ~~POS numbering format?~~ **Decided (confirm with the AT, D1):** one series per **document type + till + fiscal year**. Format `prefix + till code + "-" + 5 digits`, e.g. `#PDV2-00008`, restarting each fiscal year. The prefixes keep the erp-saas defaults (#PDV, #CRD, #INT, VAD). If the AT requires something else, only the series settings change.
4. ~~Is SQLite encryption on terminals required?~~ **Decided: No.** It now applies to the POS cache file only.
5. ~~Do existing `erp-saas` customers need migration?~~ **Decided: new installs only.** No data import from erp-saas.
6. ~~Should the Hub sync to the cloud server later?~~ **Decided: Yes**, as Phase 10 (§3.8).
7. ~~Default Hub port and server PC as POS terminal?~~ **Decided: port 5080** (changeable in the wizard), discovery on UDP 47800. **The server PC also works as a normal POS till.**
8. ~~Architecture?~~ **Decided: option C.** One database on the server, all PCs online in real time through the Hub API, POS tills with an offline cache + sale queue. No full offline sync.
9. ~~Receipts / printing?~~ **Decided: every printable document in erp-saas is needed** ([PRINT-DOCUMENTS.md](PRINT-DOCUMENTS.md)), printed through Windows printers, receipts included (silent print to the 80 mm printer, offline too). The printer agent and ESC/POS are not used.
10. ~~Kitchen orders for restaurants?~~ **Decided: both, as in erp-saas.** Port the **Production screen** (`pos-production`, §3.2a) **and** print kitchen/bar tickets on "Send to production" through Windows printers per zone.
11. ~~Stock costing / COGS?~~ **Decided: perpetual inventory at moving weighted-average cost per warehouse.**
    - Every receipt recalculates the average; every issue posts COGS at the current average.
    - Lots still control *which* units leave (FEFO/FIFO/LIFO), but not the cost.
    - Internal consumption, losses and kitchen production use the same average.
12. ~~Payments vs treasury?~~ **Decided: one money path.**
    - Every bank/cash movement is a **Treasury transaction** on a bank/cash account.
    - Invoice/bill payments, POS payments, expenses and payroll payments all create one.
    - A small core (bank & cash accounts, receipts, payments, transfers) is built in **Phase 2**. Approvals, batches, petty cash, forecasts and the rest stay in Phase 6.
    - A **POS shift = a treasury cash session** for that till's cash drawer: opening float, sales, cash in/drop, counted close, over/short.
13. ~~Branches at other sites?~~ **Decided:** until Phase 10, **one installation per site**. A site-to-site VPN is supported as an advanced setup (the server is reachable as if on the LAN). Multi-site companies are only sold after Phase 10.
14. ~~Account mapping defaults?~~ **Decided (confirm with the accountant before Phase 2 go-live):**
    - Seed the **Mozambique PGC-NIRF** chart and the default mapping in ACCOUNTING §3.4.
    - VAT due on invoice (accrual).
    - Branch is a dimension of one company ledger.
    - Base currency MZN; foreign currency allowed on sales, purchase and treasury documents, with exchange differences posted to mapped gain/loss accounts.
15. **Smaller choices (decided):**
    - PIN: **4–6 digits**, PIN-only login for everyone; optional TOTP for admins.
    - **One shift per till**; other cashiers join it, and each sale records its user.
    - **Price lists per branch:** yes, an optional override of the product price.
    - **Weighed items:** yes, scale barcodes (EAN-13 prefix 2x with weight or price).
    - **Central warehouses** (no branch): allowed, with permission.
    - The **"AI description" button is dropped** (needs internet).
    - Document life cycle: draft → issued → partly paid → paid → void/credited, with paid amount and status calculated.
16. **Project name: "ERPPOS"** (working name, for now). The display name, product name and installer name come from one setting (`Directory.Build.props` → `Product`), so a later rename doesn't touch code. Root code namespace: `ErpPos`. The point-of-sale module is called `PointOfSale`. Solution folder: `C:aragonwwwerppos`.
17. **Languages: English and Portuguese** (for now).
    - Every screen, message and document is translatable from day one: `.resx` per language and `{loc:Loc Key}` in XAML. No hard-coded text.
    - The **UI language is per user / PC**, switchable live.
    - **Documents print in the company document language**, Portuguese by default.
    - Adding a language later = one more resource file.
