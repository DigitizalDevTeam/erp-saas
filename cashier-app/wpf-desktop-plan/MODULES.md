# ERP Desktop (.NET WPF) — Module List

Companion to [PLAN.md](PLAN.md). The **Phase** column refers to the delivery phases in PLAN.md §6.
Tick the boxes as screens are finished.

---

## Included modules (21)

### 1. Company Setup & Settings — Phase 0
- [ ] First-run wizard (server / connect / standalone)
- [ ] Server connection card (IP, port, pairing code, QR, connected PCs)
- [ ] Company profile (name, logo, tax number, address, currency, fiscal year)
- [ ] Branches
- [ ] Document numbering: prefix + series per document type (invoice, proforma, quotation, proposal, credit/debit note, bill, purchase, purchase proforma, vendor quote, expense, journal, POS types, customer/vendor/employee codes)
- [ ] Taxes (rates, groups)
- [ ] Custom fields
- [ ] Document layouts for PDF (invoice, quotation… A4 / A5)
- [ ] Email settings (SMTP) & email templates
- [ ] Notification templates
- [ ] Languages / translations
- [ ] Two-factor login (TOTP)
- [ ] Backup & restore

### 2. Users, Roles & Permissions — Phase 0
- [ ] Users (system logins)
- [ ] Users can be linked to an employee (HRM)
- [ ] Roles
- [ ] Permission matrix (ported permission names)
- [ ] Menu visibility by permission
- [ ] Login history

### 3. Dashboard — Phase 0 (basic), Phase 8 (full widgets)
- [ ] Sales, purchases, cash, stock-alert widgets
- [ ] Charts (sales trend, top products, income vs expense)
- [ ] Server & till status panel (online, sales waiting to upload)

### 4. Products & Services — Phase 1
- [ ] Products & services list / form
- [ ] Categories
- [ ] Units & unit conversions
- [ ] Variants
- [ ] Kits / bundles
- [ ] Product options / modifiers
- [ ] Recipes (+ alternative ingredients)
- [ ] Barcodes / identifiers
- [ ] Price levels
- [ ] Batches & expiry lots, batch monitor

### 5. Inventory & Warehouses — Phase 1
- [ ] Warehouses
- [ ] Stock on hand (per warehouse / branch)
- [ ] Stock movements ledger
- [ ] Stock introduction (opening / receiving)
- [ ] Warehouse transfers
- [ ] Warehouse losses / write-offs
- [ ] Stock audit (count & adjust)
- [ ] Low-stock alerts & notifications
- [ ] Negative-stock authorization
- [ ] FEFO / batch deduction rules

### 6. Sales — Phase 3
- [ ] Customers (billing / shipping addresses)
- [ ] Quotations
- [ ] Proformas
- [ ] Proposals
- [ ] Invoices (+ payments, bank transfer receipts)
- [ ] Delivery notes
- [ ] Credit notes & refunds
- [ ] Customer credit ledger
- [ ] Revenue (other income)
- [ ] Branch sales targets

### 7. Recurring Billing — Phase 6
- [ ] Billing contracts (lines, revisions)
- [ ] Occurrences / auto-invoicing
- [ ] Reminders
- [ ] Renewals
- [ ] Billing reports & exports

### 8. Purchases — Phase 3
- [ ] Vendors
- [ ] Purchase quotations
- [ ] Purchase proformas
- [ ] Purchase orders
- [ ] Purchase delivery notes (goods received)
- [ ] Bills (+ payments)
- [ ] Bill credit notes
- [ ] Debit notes
- [ ] Purchase commitments

### 9. Expenses — Phase 3
- [ ] Expense categories
- [ ] Expenses
- [ ] Expense records

### 10. Retail POS — Phase 2
- [ ] POS sale screen (touch + barcode scanner)
- [ ] Payment modal: document type (cash sale / credit sale / internal consumption) + payment method (cash, card, credit, mixed, visa, M-Pesa, bank transfer, cheque, internal), tip, cash received / change, credit terms
- [ ] Document-type rules: internal consumption at cost price + no payment; credit sale forces credit + customer; re-number when type changes
- [ ] Own prefix + series per POS document type (#PDV, #CRD, #INT, VAD bill), per till for offline
- [ ] Shifts (open / close)
- [ ] Cash in / cash drop
- [ ] Day close
- [ ] Returns / voids
- [ ] POS → invoice conversion
- [ ] Offline mode: product / price / cashier cache, local sale queue, own receipt series per till
- [ ] Auto-upload of queued sales when the server is back
- [ ] Offline sales review (negative stock, changed prices, closed periods)
- [ ] POS audit log
- [ ] Shift report, end-of-day report, shift-end low-stock report

### 11. Restaurant POS — Phase 5
- [ ] Areas
- [ ] Tables
- [ ] Floor layout designer
- [ ] Table orders (open / transfer / merge / split), live on all tills
- [ ] Restaurant payment modal = same document type + payment method + series rules as retail POS; pre-payment bill (VAD)
- [ ] Table assignment to waiters
- [ ] Restaurant settings
- [ ] Restaurant roles (waiter, cashier, kitchen…)
- [ ] Item transfer between tables
- [ ] Send to production (new lines only, batch shortage check, prep time + override, print zone kitchen / bar / both)
- [ ] **Production screen**: branch / zone / warehouse filter, lines of open shifts, table + waiter, prep time + overtime timer, In preparation / Ready buttons, live via SignalR (+ sound)
- [ ] Ingredient substitute on the production screen (out-of-stock recipe ingredient → alternative)
- [ ] Line status on waiter POS: pending → in preparation → ready → served / cancelled
- [ ] Kitchen / bar tickets to the Windows printer per zone per branch

### 12. Kitchen — Phase 5
- [ ] Kitchen recipes (+ costing, approval)
- [ ] Production plans
- [ ] Production orders (+ lot usage)
- [ ] Requisitions
- [ ] Kitchen stock
- [ ] Kitchen losses
- [ ] Buffet events
- [ ] Daily specials
- [ ] Cost control & alerts
- [ ] Kitchen reports

### 13. Accounting — Phase 4
- [ ] Chart of accounts (types, sub-types, parents)
- [ ] Auto-posting from all documents
- [ ] Journal entries
- [ ] Journal import from Excel (with duplicate report)
- [ ] Bank accounts
- [ ] Bank transfers
- [ ] Bank reconciliation (statement import, matching)
- [ ] Budgets
- [ ] Trial balance, profit & loss, balance sheet, ledger
- [ ] Fiscal year closing
- [ ] Business-day / period locks
- [ ] Document void log

### 14. Cost Centres & Dimensions — Phase 6
- [ ] Cost centres
- [ ] Cost-centre budgets (+ approvals, delegations)
- [ ] Allocations (templates, runs)
- [ ] GL dimensions
- [ ] Cost-centre dashboard
- [ ] Cost-centre reports, audit trail

### 15. Treasury — Phase 6
- [ ] Treasury dashboard
- [ ] Financial accounts & opening balances
- [ ] Receipts
- [ ] Payment requests (+ approval steps)
- [ ] Payment batches
- [ ] Transfers
- [ ] Petty cash funds
- [ ] Advances (+ expense lines)
- [ ] Cash sessions & cash counts
- [ ] Recurring rules & occurrences
- [ ] Cash flow & forecasts, alerts
- [ ] Reconciliation
- [ ] Treasury dimensions
- [ ] Settings, audit trail, reports & exports

### 16. Fixed Assets — Phase 6
- [ ] Asset categories & locations
- [ ] Fixed assets register (+ documents, status history)
- [ ] Acquisitions (+ costs, capitalization)
- [ ] Assignments
- [ ] Transfers
- [ ] Depreciation (schedules, runs, entries)
- [ ] Maintenance requests & costs
- [ ] Physical verification
- [ ] Disposals
- [ ] Import from Excel
- [ ] Settings, audit trail, reports & exports

### 17. Management Reporting — Phase 8
- [ ] Management cost centres
- [ ] Management documents (+ import, validation)
- [ ] Management rules & account mappings
- [ ] Supplier categories
- [ ] Monthly management report (+ history, export)

### 18. Tax & Statutory Reports — Phase 8
- [ ] Monthly VAT report
- [ ] IRPC report
- [ ] DRE (income statement)
- [ ] Credit / debit note reports
- [ ] Analytical report
- [ ] General reports
- [ ] Product reports

### 19. Transport — Phase 8
- [ ] Road transport records (+ photos)
- [ ] Road manifests

### 20. HRM & Payroll — Phase 0 (employee core), Phase 7 (rest)
**Core (Phase 0)**
- [ ] Employees (personal, bank details, branch, department, designation, user link)
- [ ] Departments
- [ ] Designations
- [ ] Employee documents & document types

**Time & attendance**
- [ ] Weekly shifts / schedules
- [ ] Attendance (manual + bulk)
- [ ] Biometric device import
- [ ] Leave types & leave requests (approval)
- [ ] Holidays
- [ ] Overtime

**Payroll**
- [ ] Set salary (basic salary, payslip type)
- [ ] Allowances & allowance options
- [ ] Commissions
- [ ] Loans & loan options (repayment schedule)
- [ ] Deductions (saturation deductions, deduction options)
- [ ] Other payments, benefit payments
- [ ] Payroll run → payslips (PDF, email)
- [ ] Payroll journal posting + cost-centre split + payroll dimensions
- [ ] IRPS brackets & withholding
- [ ] HRM tax report, monthly IRPS, Model 22

**Performance & training**
- [ ] Indicators, appraisals, competencies, performance types
- [ ] Goal types & goal tracking
- [ ] Trainings, trainers, training types

**Recruitment**
- [ ] Jobs, job categories, job stages
- [ ] Job applications (+ notes), custom questions
- [ ] Interview schedules
- [ ] Job onboarding, offer letter, joining letter, experience certificate, NOC

**Employee lifecycle**
- [ ] Awards & award types
- [ ] Promotions
- [ ] Transfers
- [ ] Travel
- [ ] Complaints
- [ ] Warnings
- [ ] Resignations
- [ ] Terminations & termination types

**Company**
- [ ] Announcements
- [ ] Events
- [ ] Meetings (no Zoom)
- [ ] Company policy

### 21. Document Printing — built with each module (see PRINT-DOCUMENTS.md)
- [ ] Document engine (QuestPDF) + layout designer (templates 1–13, UTHARA, Mozambique standard)
- [ ] Preview window: print, save PDF, email
- [ ] Printer / paper / copies per document type per PC; silent POS receipt printing
- [ ] Offline receipt rendering on the till
- [ ] Re-print with "Copy / 2ª via" mark
- [ ] All ~92 documents & reports in [PRINT-DOCUMENTS.md](PRINT-DOCUMENTS.md)

### Platform (not a menu module) — Phase 0 / 9 / 10
- [ ] Hub API + SignalR live updates, typed client, connection/retry handling
- [ ] Hub service (Windows service, discovery, pairing + certificate pinning, scheduled jobs, email outbox, backups & restore, version check)
- [ ] Licence check
- [ ] Auto-update
- [ ] Cloud sync (Phase 10)

---

## Excluded modules

| Module | Main parts left out |
|--------|---------------------|
| **Super Admin** | Plans, plan requests, orders, coupons, referral program, online payment gateways, landing page, dev tool |
| **CRM** | Leads, deals, pipelines, stages, sources, labels, clients, contracts, form builder |
| **Project** | Projects, tasks, stages, milestones, timesheets, time tracker, bugs, project expenses & reports |
| **Support** | Support tickets & replies |
| **Hotel Management** | Rooms, bookings, calendar, add-ons, folios, hotel accounting, night audit |
| **Printer agent** | `printer-agent`, raw ESC/POS. (Document printing and kitchen/bar ticket routing are included, through Windows printers.) |
| **Documents & Import / Export** | Document uploads / attachments, general Excel imports (products, customers, vendors, opening stock, opening balances), general Excel/PDF export of lists. *Kept:* journal import (Accounting), fixed-asset import (Fixed Assets) and report exports that are part of their own module. |
| **Online-only extras** | Chat (Chatify), Zoom meetings, Google Calendar |
