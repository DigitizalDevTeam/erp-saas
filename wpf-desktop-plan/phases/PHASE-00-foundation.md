# Phase 0 — Foundation

**Goal:** an installable app where one PC becomes the server, other PCs find it and pair, users log in with tiles + PIN, screens update live, and documents print with company branding. Every later module plugs into this.

**Size:** XL · 12–16 person-weeks. **Start with a 2-week spike** (Hub + MariaDB + shell + one screen end-to-end + numbering lock + thermal printer test) to confirm the estimates.

## Progress (code in `C:\laragon\www\erppos`)

**Done (2026-11-25) — built, run and tested end to end:**
- [x] Solution as a modular monolith: Platform (SharedKernel, Contracts, Data, Migrations, Hub, Client); modules Settings and Identity (Domain / Contracts / Application / Infrastructure / Api); WPF app; central package versions; analyzers with warnings as errors
- [x] Hub: API v1, health, server info, **UDP LAN discovery**, SignalR hub, JWT session tokens, everything requires login unless explicitly anonymous
- [x] MariaDB/MySQL via EF Core 9 + Pomelo; snake_case tables with module prefixes (`set_`, `iam_`); UUIDv7 keys; audit columns and optimistic version through one interceptor; soft delete; migrations applied on Hub start
- [x] First-run wizard: server / connect (network search + manual IP) / standalone
- [x] Server setup: company, first branch, **first admin (name + PIN)**, allowed only once and only from the server PC; **recovery key** shown once and stored hashed
- [x] **Login: user tiles + PIN pad** (touch and keyboard), PIN rules (4–6 digits, no trivial PINs), salted PIN hashes, **lockout** (5 wrong → 1 / 5 / 15 min), switch user
- [x] **English + Portuguese**, live switch, no hard-coded UI text; design tokens; WPF-UI Fluent look; accessibility names
- [x] Tests: 21 passing (money/quantity/IDs, PIN policy, lockout, hashing, recovery key)

**Done (2026-11-25, continued) — each step built, tested, run in the app and committed on `main`:**
- [x] **Device pairing** (`7927f2b`): one-time 6-digit codes (10 min, single use, brute-force block), server PC pairs itself, device keys hashed on the server and DPAPI-encrypted on the PC, every API call needs a paired device, revoke
- [x] **App shell** (`8f6115d`): side menu from registered entries (role-filtered), top bar (server status, user, switch user), compact menu below 1100 px, idle auto-lock (15 min), Settings → Server & PCs (connection card + paired PCs + revoke), dates/numbers in the UI language
- [x] **Users** (`b10962c`): users page (create, role, branches, language, active, show on login, temporary PIN, unlock), last-admin protection, forced PIN change after a temporary PIN, admin "Forgot PIN?" with recovery key (new key issued), role names translated, crash-safe error logging; 34 tests

- [x] **Permissions & approval** (`cf01738`): permission catalogue with None / With approval / Direct per role, server-side checks, Roles & permissions screen, manager approval dialog (approver + PIN + reason recorded, single use, 5 min)
- [x] **Language switch** (`39c146b`): small PT/EN button in the title bar on every screen; data-bound texts switch live
- [x] **Settings** (`8ff99e8`): company & document branding (logo, colour, footer), branches, tax codes, document numbering (25 types, per year and per POS till, locked numbers); 50 tests
- [x] **Document engine** (`26c9b3d`): branded A4 + 80 mm documents (QuestPDF, embedded font), Hub renders PDF + 300 dpi pages, preview / print / save PDF on the PCs, sample documents in Settings; 55 tests
- [x] **Server printers shared on the LAN**: Settings → Printers lists the printers installed on the server PC; the admin names them and switches "Shared" on, with a test A4 / 80 mm page. Every PC's Print offers "This PC" or the shared server printers (plus copies); the PC sends the rendered pages and the Hub prints them itself (no dialogs, one job at a time; no Windows printer sharing needed). Printers that ask for a file or fax number on the server (Print to PDF, XPS, Fax) are hidden. 63 tests
- [x] **Printer per document group per PC**: Settings → Printers → "Printers for this PC" has 12 groups: A4 default, sales, purchases, inventory, accounting, HR, reports, 80 mm default, POS receipt, restaurant bill, kitchen/bar ticket, till slips. For each: a printer on this PC or a shared server printer, copies, print without preview, and print after saving. Groups on "same as default" use the A4 / 80 mm default; the defaults on "ask each time" open the preview. Settings are stored on the server per PC. One `DocumentPrinter` service for every module: `PrintAsync(document, slot, title)` and `AutoPrintAsync`. If a print without preview fails, the preview opens and shows the error. 76 tests
- [x] **Audit log** (AUDIT E3): one table for every module (`sys_audit`). The save interceptor writes every create / change / delete with old and new values in the same transaction, so new modules are audited without code. Secrets and noisy fields are left out with `[NotAudited]`. Explicit events cover logins, wrong PINs, lockouts, PIN reset / change, role & branch assignment, role permissions, refused approvals and recovery-key use. The "Audit log" page (permission `audit.view`, managers by default) has date / module / text filters, paging and the old → new values of the selected line.
- [x] **Notification centre** (AUDIT E4): notifications per user (`sys_notification`), addressed to users or to everyone with a permission. Pushed live over SignalR: the PC joins its user's group after login, and a reconnect refetches. A bell with an unread badge in the top bar; the panel marks one or all read, and clicking opens the related page. Current senders: user locked → user managers; new PC paired → PC managers; admin PIN reset with the recovery key → all admins. 84 tests
- [x] **Employee core** (module 20, new `hrm_` tables): employees with number from the "employee" series (or typed), personal data, NUIT (9 digits) / INSS / BI, dependants, branch, department, job title (must belong to the department), hire and leave date (a past leave date ends employment), optional app-user link (one employee per user), attendance-device ID, bank details with NIB / IBAN; departments, job titles, document types (optionally required). Employee documents: PDF / PNG / JPEG up to 5 MB, recognised by content, stored on the server, open on any PC; missing required documents are flagged. Permissions `hrm.employees.view` / `.manage` (managers) and `hrm.setup.manage`. `IEmployeeDirectory` for fixed assets, treasury and POS. Employees page: list + form, documents tab, setup tabs. 95 tests
- [x] **Backup & restore** (AUDIT D18): one .zip per backup holds the SQL dump (mariadb-dump, or mysqldump in development), the server files, and a manifest (version, schema, kind).
  - **When:** daily at a set time (catching up after a missed day; admins are notified if one fails), before every database update (the update is refused if that backup fails), before every restore, and on demand.
  - **Retention:** automatic backups beyond "keep N" are pruned; manual ones are kept.
  - **Restore:** server PC only, needs the admin PIN. It takes a safety backup first, enters maintenance mode (503), replaces the database and files, migrates, and refreshes defaults and device keys. If anything fails it puts the safety backup back by itself. A backup from a newer version is refused.
  - Copies can be downloaded (USB stick) and uploaded. Backups page: status, schedule, list, inline restore confirmation. The backup settings live in a file outside the database.
- [x] **English is the default app language** (new PCs, new users, the first admin). The EN / PT button also saves the logged-in user's language, so it survives the next login. Printed documents keep the company document language. Dev logins in `DEV-LOGINS.md`.
- [x] **HTTPS + certificate pinning**:
  - **Server certificate:** the Hub serves HTTPS only. On first start it makes its own certificate (ECDSA P-256, 20 years, kept in the data folder).
  - **Pinning:** each PC pins the certificate's public-key fingerprint when it pairs and refuses any other server, on every request and on the live (SignalR) connection.
  - **Pairing:** the PC never sends the pairing code. It sends an HMAC of the fingerprint it saw, keyed with the code, so a server in the middle (different certificate) can't pass. The 6-digit code could be brute-forced from a captured proof within its 10 minutes, so the final check is human: the server card and the pairing screen both show a short **security code** to compare.
  - **Upgrade:** PCs paired before HTTPS move to `https://` and pin the certificate of the first server that accepts their device key.
  - 100 tests.
- [x] **Installer** (`installer\build.ps1` → `ERPPOS-Setup-<version>.msi`, WiX 5 as a local dotnet tool):
  - **One MSI for every PC:** app + server + setup helper, self-contained (no .NET needed), plus MariaDB 11.4.14 LTS (pinned, SHA-256 checked). Start menu and desktop shortcut; major upgrades replace older versions.
  - **Server set-up happens in the app**, not in the MSI: "Make this PC the server" (or standalone) runs `setup\ErpPos.ServerSetup.exe install-server` with one administrator prompt. It:
    - creates MariaDB on 127.0.0.1:3307 (own port, utf8mb4) with a random root password and an `erppos` user;
    - writes `%ProgramData%\ErpPos\hub\hub.json` (SYSTEM + Administrators only);
    - registers the services `ErpPosMariaDB` and `ErpPosHub` (delayed start, restart on failure);
    - adds firewall rules for TCP 5080 and UDP 47800 (private and domain networks only);
    - waits until the server answers. Every step can run again safely.
  - **Updates** stop the services, replace the files and start them again.
  - **Uninstall** removes the services and firewall rules; the data and backups in ProgramData stay.
  - The MSI passes ICE validation.
  - **Still to do:** a test install on a clean PC or VM (not done on the development PC, to keep its services and firewall unchanged).
- [ ] **Code signing**: `build.ps1` signs every program and the MSI when `ERPPOS_SIGN_PFX` / `ERPPOS_SIGN_PASSWORD` are set (signtool from the Windows SDK, SHA-256 with a timestamp). Needs a code-signing certificate.

**Next:** test install on a clean PC, code-signing certificate, then Phase 1.

## Modules & features

### Platform
- [ ] Solution as a **modular monolith** (PLAN §2.2): SharedKernel, Platform.Hub / Data / Numbering / Documents / Client / Desktop, module template
- [ ] MariaDB + EF Core (Pomelo), migrations runner with **automatic backup before migrating** (D18), MariaDB on 127.0.0.1 only
- [ ] Hub Windows service: API v1, SignalR, auth tokens, discovery (UDP 47800 + mDNS), pairing + certificate pinning, version check, scheduled-job runner, email outbox, backups & restore
- [ ] Typed client: retry, offline detection, server discovery; refetch live screens after a reconnect (D25)
- [ ] **Document Series** service: locked, gap-free numbers, one series per document type (+ till), prefixes from settings (PLAN §3.4, D8)
- [ ] Audit log (`iam_audit`) and **notification centre** (E3, E4)
- [ ] Heavy work as background jobs with progress (D17)

### Installer & first run (PLAN §2.3)
- [ ] One signed `ERPPOS-Setup.exe` (code signing, D21) with app + Hub + MariaDB
- [ ] Wizard: **Make this PC the server / Connect to a server / Standalone**; firewall rules; services
- [ ] Server connection card (all LAN IPs, port 5080, pairing code, QR, connected PCs, setup sheet PDF)
- [ ] Company setup + **first admin (name, PIN, recovery key)**

### Module 1 — Company setup & settings (base)
- [ ] Company profile, fiscal year, currency, number and date formats (**Super Admin defaults moved here**, D3)
- [ ] Branches (time zone, retail / restaurant flags) (E5)
- [ ] Taxes / tax codes / tax groups (base)
- [ ] Document numbering settings (prefixes per document type)
- [ ] **Document branding:** document logo, company block, footer, accent colour, signature (PRINT-DOCUMENTS #88–92)
- [ ] Custom fields (one reusable dynamic-field control, D30)
- [ ] Languages: PT / EN resources (D19); document language (E6)
- [ ] Email (SMTP) settings

### Module 2 — Users, roles & permissions ([specs/LOGIN-POS-SECURITY.md](../specs/LOGIN-POS-SECURITY.md))
- [ ] **Login screen with user tiles + PIN**, search, lockout, idle auto-lock, switch user
- [ ] No sign-up; admin creates users; temporary PIN / must change
- [ ] Forgot admin PIN: other admin, recovery key, "Reset admin" tool on the server PC
- [ ] Roles + permission catalogue (modules register their permissions, E7); default roles Admin, Manager, Cashier, Waiter, Kitchen, Bar
- [ ] **Approval dialog** (approver picks name + PIN), approval records
- [ ] User ↔ branch access (D15); terminals (`iam_terminal`)
- [ ] Optional TOTP for admins

### Module 21 — Document engine
- [ ] QuestPDF engine + shared components (header, party block, line table, totals, tax summary, footer)
- [ ] **Fixed formats:** 80 mm, A4, label; branding applied to all; golden-file test setup
- [ ] Preview window (zoom, print, save PDF, email); printer per document type per PC; silent print; test print
- [ ] Thermal printer spike: 2–3 models, image vs text mode, cash drawer (D22)

### Module 20 — Employee core
- [x] Employees (name, code, branch, department, designation, bank details, user link), departments, designations, document types and documents

### UI design system ([PLAN §2.4](../PLAN.md))
- [ ] Toolkit chosen (decision 2); tokens (colour, type, spacing), light/dark
- [ ] Density modes (compact / comfortable / touch); responsive breakpoints; virtualized grid with column chooser and card mode; form layout; dialogs; keyboard shortcuts
- [ ] App shell: collapsible navigation built from module registrations, top bar (branch, user, switch user, notifications, server status)

## Improvements over erp-saas
Hashed PINs and tile login instead of email + plain-text PINs; no hard-coded roles; locked numbering instead of `max + 1`; typed settings instead of `created_by = 1` key/values; one branding instead of per-document templates, colours and logos; one audit log.

## Exit test
PC 1 installs → "server" → shows IP and pairing code. PC 2 installs → finds it → pairs → user tiles → PIN login. An admin edits a branch on PC 1 and PC 2 sees it **live**. A sample A4 document and an 80 mm slip print with the logo and footer. The UI passes checks at 1280×800 and 1366×768. Backup + restore works.
