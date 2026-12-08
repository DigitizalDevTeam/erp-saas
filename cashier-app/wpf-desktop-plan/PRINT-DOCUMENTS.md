# Printable Documents — erp-saas → .NET

Every view in `erp-saas` that prints or produces a PDF, for the **included** modules. The .NET app must offer each one: **Preview → Print / Save PDF / Email**.

Source check (2026-11-25):
- print/PDF routes in `routes/web.php`
- views with `window.print()` / print buttons in `resources/views`
- `Pdf::loadView` calls in controllers
- `DocumentLayoutCatalog` templates

Prints from excluded modules are listed at the end and are **not** built.

**Phase** = PLAN.md §6 phase in which the document is built (with its module).

---

## How printing works in the .NET app

**Don't copy erp-saas printing.** erp-saas lets users pick, for every document type, one of 13 templates, a colour, a separate logo and a paper size (`invoice_template`, `invoice_color`, `invoice_logo`, `template_sizes` A4/A5/80/58, `pos_template`…). The result is inconsistent and low quality. The .NET app has **one professionally designed template per document type, a fixed paper format, and one company branding**.

### Fixed formats (users can't change them)

| Format | Documents |
|--------|-----------|
| **80 mm roll** | POS receipt (cash / credit / internal consumption), restaurant bill (VAD), **kitchen / bar ticket**, void ticket, POS shift X/Z slip and end-of-day slip at the till, cash in / drop slip |
| **A4** | **Everything else**: quotation, proforma, proposal, invoice, delivery note, credit/debit notes, refund slip, purchase documents, vouchers, statements, letters and certificates, payslips, and **all reports** |
| **Label** | Product / barcode labels and asset tags: one fixed label size per label type, chosen once in Settings to match the label stock |

No A5, no 58 mm, no per-user template switching. Mozambique-specific layouts (Factura, Talão) are not separate choices. They are **the** invoice and receipt designs, with the fiscal fields the AT requires (AUDIT D1).

### Branding (Settings → Company → Documents), used by every document
- **Document logo** (one upload; a monochrome version is made automatically for 80 mm thermal printing)
- **Company block:** name, NUIT / tax number, address, phone, email, website, bank accounts to show
- **Document footer** text (e.g. legal text, thank-you note) + optional per-document-type footer note
- **Accent colour** (one, for A4 headings and lines)
- Signature / stamp image (optional, for letters and certificates)

### Quality rules
- Designed once by a designer as a **document design system**: grid, typography scale, spacing, table style, totals block, tax breakdown, QR code area, page header/footer.
- Clean A4 layout: header with logo and company block; document title, number and dates; customer/supplier block; line table with repeating header on each page; totals and tax summary; notes; footer with page "x of y", legal text and software certification text if required.
- **Vector PDF** (QuestPDF), embedded fonts with full Portuguese characters, crisp at any zoom. Amounts right-aligned with consistent number and date formats from company settings.
- **80 mm:** a layout made for 72 mm printable width, large total, no wasted paper. Logo dithered for thermal printers. A text-mode fallback for printers that print images slowly (AUDIT D22).
- **Golden-file tests:** each document is rendered with sample data and compared against an approved PDF, so a code change can't silently break a layout.

| Part | Design |
|------|--------|
| Document engine | **QuestPDF**, one template class per document type in the module that owns it, using shared components from `ErpPos.Platform.Documents` (header, party block, line table, totals, footer). Rendered in the **Hub**; POS 80 mm documents also on the till (offline). |
| Designer / settings | **No free-form layout designer** (erp-saas `DocumentLayoutController` / templates 1–13 are dropped). Settings edit **branding only**, plus per-document options such as "show bank accounts" and "show product codes". |
| Preview window | WPF viewer: zoom, page through, **Print**, **Save PDF**, **Email** (Hub email outbox) |
| Printing | Normal **Windows printing** (any installed printer, incl. 80 mm receipt printers through their Windows driver). The PDF is rendered to page images and printed with the WPF print system. |
| Printer per document type | Setting **per PC**: e.g. "POS receipt → EPSON TM-T20 (80 mm), silent", "Invoice → HP LaserJet (A4), show dialog". Copies and auto-print-after-save per type. |
| Cash drawer | Opened by the receipt printer's Windows driver ("open drawer on print" setting). No ESC/POS code. |
| Offline POS | Receipt layouts are cached on the till and rendered **locally** when the server is down, so receipts still print offline |
| Re-print | Every document can be re-printed from its detail screen. Re-prints are marked "2ª via / Copy" where fiscal rules require it (check AUDIT B5) |
| Kitchen / bar tickets | Printed on "Send to production" to the Windows printer set **per zone (kitchen / bar) per branch** (PLAN §3.2a) |
| Still excluded | `printer-agent`, ESC/POS raw printing (replaced by Windows printing) |

---

## 1. Sales — Phase 3

| # | Document | erp-saas source | Format (fixed) |
|---|----------|-----------------|-------|
| 1 | **Invoice** | `invoice/pdf/{id}`, `invoices/preview/{template}/{color}`, `invoice/templates/*`, `invoice/script` | A4 |
| 2 | Invoice shipping label / address print | `invoice/{id}/shipping/print` | A4 |
| 3 | **Quotation** | `quotation/pdf/{id}`, `quotation/preview/...`, `printview/quotation`, `quotation/templates/*` | A4 |
| 4 | **Proposal** | `proposal/pdf/{id}`, `proposal/preview/...`, `proposal/templates/*` | A4 |
| 5 | **Proforma** | no own print route found; uses the invoice layout in .NET | A4 |
| 6 | **Delivery note** | `delivery-note/{id}/print`, `delivery_note/print` | A4 |
| 7 | **Credit note** | `creditNote/view` (print) | A4 |
| 8 | **Credit note refund slip** | `credit-note/refund/{refund}/slip` (`CreditNoteController` PDF) | A4 (back office). A refund at the POS prints the 80 mm POS receipt (#21). |
| 9 | Estimation (templates) | `estimations/templates/*` (legacy; confirm still used) | A4 |
| 10 | Customer statement | `report/statement_report` | A4 |
| 11 | Customer POS receipt (re-print from customer) | `customer/pos-receipt/{id}` | 80 mm |

## 2. Purchases — Phase 3

| # | Document | erp-saas source | Format (fixed) |
|---|----------|-----------------|-------|
| 12 | **Purchase order** | `purchase/pdf/{id}`, `purchase/preview/...`, `purchase/templates/*`, `purchase/script` | A4 |
| 13 | **Bill** | `bill/pdf/{id}`, `bill/preview/...`, `bill/templates/*` | A4 |
| 14 | Bill shipping print | `bill/{id}/shipping/print` | A4 |
| 15 | **Purchase quotation** (vendor quote) | `vendor_quote/templates/*`, `vendor_quote/script` | A4 |
| 16 | **Purchase proforma** | `purchase_proforma/script` (print) | A4 |
| 17 | Purchase delivery note (goods received) | `purchase-delivery-notes/{id}` (detail; add print in .NET) | A4 |
| 18 | **Debit note** | `debitNote/debit_view` (print) | A4 |
| 19 | **Bill credit note** | `billCreditNote/view` (print) | A4 |

## 3. Expenses — Phase 3

| # | Document | erp-saas source | Format (fixed) |
|---|----------|-----------------|-------|
| 20 | Expense voucher | `expense/pdf/{id}` | A4 |

## 4. Retail & Restaurant POS — Phase 2 (retail), Phase 5 (restaurant)

| # | Document | erp-saas source | Format (fixed) |
|---|----------|-----------------|-------|
| 21 | **POS receipt** per document type: **cash sale (#PDV), credit sale (#CRD), internal consumption (#INT)** (title, number and price basis follow the type) | `pos/templates/template1…11`, `pos/preview/{template}/{color}`, `pos/pdf/{id}` | **80 mm** |
| 22 | ~~POS receipt: compact 1–3~~ | `pos/receipts/compact1…3` (+ `_prepare`, `_print_footer`) | **80 mm** (merged into #21: one receipt design) |
| 23 | POS print view / re-print | `print/pos`, `printview/pos`, `pos/receipt`, `pos/print`, `pos/search-pay-receipts` | 80 mm |
| 24 | **Restaurant bill (Extrato de Conta, VAD prefix)**, pre-bill for the table | `printview/pos/bill`, `pos/restaurant/print-receipt` | 80 mm |
| 25 | **Shift report** (X / Z) | `pos_shift/report_print_a4`, `report_print_80`, `report/pos_shift_print_*` | **80 mm** slip at the till. The same report opened from Reports is **A4** (#53). |
| 26 | **End-of-day report** | `report/pos_eod_print_a4`, `pos_eod_print_80`, `report/pos-eod/download` | **80 mm** slip at the till. The same report opened from Reports is **A4** (#53). |
| 27 | POS balances / cash summary | `pos/balances` (print) | **80 mm** slip at the till. The same report opened from Reports is **A4** (#53). |
| 93 | **Kitchen / bar ticket** (KOT) per zone: table, waiter, order no., new lines, qty, notes, options, prep time | `sendToProduction` → browser `print_jobs` + agent queue | 80 mm |
| 28 | Product barcode labels for POS | `barcode/pos`, `barcode/settings` | Label (fixed size per label type, set once in Settings) |

## 5. Mozambique fiscal layouts (used by sales + POS) — Phase 2 / 3

| # | Document | erp-saas source | Format (fixed) |
|---|----------|-----------------|-------|
| 29 | **Factura**: its fiscal content (AT fields, QR, series, NUIT) is built into the **one invoice design** (#1) | `print/uthara/factura`, catalog `factura_a4`, `factura_a5` | A4 |
| 30 | **Talão**: its fiscal content is built into the **one POS receipt design** (#21) | `print/uthara/talao_80mm`, catalog `talao_80mm` | 80 mm |
| 31 | **Mozambique standard** layout: used as the reference for the invoice design (#1), not a separate choice | `print/mozambique/standard`, templates 11–13 | A4 |
| 32 | **Mapa de inventário** (inventory map) | `print/uthara/mapa_inventario`, catalog `mapa_inventario` | A4 |

## 6. Products & Inventory — Phase 1

| # | Document | erp-saas source | Format (fixed) |
|---|----------|-----------------|-------|
| 33 | Product labels / barcodes | `labels`, `productservice/index` (print) | Label (fixed size per label type, set once in Settings) |
| 34 | Stock list print | `productstock/print`, `productstock/print_stock` | A4 |
| 35 | Stock introduction (receiving) print | `productstock/{id}/print`, `productstock/print_introduction` | A4 |
| 36 | **Warehouse transfer** document | `warehouse-transfer/{id}/print` | A4 |
| 37 | **Warehouse loss** document (+ bulk print) | `warehouse-loss/{id}/print`, `warehouse-loss/print-bulk` | A4 |
| 38 | Product document reports (per bill / invoice / POS / purchase / transfer) | `reports/product/document_*` | A4 |
| 39 | Stock reports: warehouse stock, total stock value, stock movement, transactions, high rotation, last supplies, out of stock, minimum stock alert, near expiry, expired, location check | `reports/product/*`, `layouts/product_report_print` | A4 |
| 40 | Store check (count sheet + result + history) | `reports/product/store_check*` | A4 |

## 7. Accounting reports — Phase 4

| # | Document | erp-saas source | Format (fixed) |
|---|----------|-----------------|-------|
| 41 | **Journal entry** voucher | `journalEntry/view` (print) | A4 |
| 42 | **Trial balance** | `report/trial_balance`, `reports/monthly/trial_balance(_pdf)` | A4 |
| 43 | **Profit & loss** (normal, summary, horizontal) | `report/profit_loss`, `profit_loss_summary`, `profit_loss_horizontal` | A4 |
| 44 | **Balance sheet** (normal, horizontal) | `report/balance_sheet`, `balance_sheet_horizontal` | A4 |
| 45 | Ledger summary | `report/ledger_summary` | A4 |
| 46 | Receivables / payables | `report/receivable_report`, `payable_report` | A4 |
| 47 | Income summary, expense summary, income vs expense | `report/income_summary`, `expense_summary`, `income_vs_expense_summary` | A4 |
| 48 | Cash flow (monthly, quarterly) | `report/monthly_cashflow`, `quarterly_cashflow` | A4 |
| 49 | Tax summary | `report/tax_summary` | A4 |
| 50 | Transactions list | `transaction/index` (print) | A4 |

## 8. Sales / purchase / POS reports — Phase 8

| # | Document | erp-saas source | Format (fixed) |
|---|----------|-----------------|-------|
| 51 | Sales report, invoice report | `report/sales_report`, `invoice_report` | A4 |
| 52 | Bill report | `report/bill_report` | A4 |
| 53 | Daily / monthly POS | `report/daily_pos`, `monthly_pos` | A4 |
| 54 | Daily / monthly purchase | `report/daily_purchase`, `monthly_purchase` | A4 |
| 55 | POS vs purchase | `report/pos_vs_purchase` | A4 |
| 56 | Warehouse report | `report/warehouse` | A4 |
| 57 | Credit note / debit note reports | `reports/credit_note_report`, `debit_note_report` | A4 |

## 9. Tax & statutory (Mozambique) — Phase 8

| # | Document | erp-saas source | Format (fixed) |
|---|----------|-----------------|-------|
| 58 | **VAT — Modelo A** | `reports/monthly/vat_modelo_a` | A4 |
| 59 | **IRPS — Modelo 19** | `reports/monthly/irps_modelo_19(_pdf)` | A4 |
| 60 | **IRPS — Modelo 22** | `reports/monthly/irps_modelo_22(_pdf)`, `IrpsModel22ReportService` | A4 |
| 61 | **IRPC payment guide** | `reports/annual/irpc_payment_guide(_pdf)` | A4 |
| 62 | DRE (income statement) | `DreReportController` | A4 |

## 10. Treasury — Phase 6

| # | Document | erp-saas source | Format (fixed) |
|---|----------|-----------------|-------|
| 63 | **Treasury receipt** | `treasury-receipts/{receipt}/pdf` (`TreasuryReceiptController`) | A4 |
| 64 | Treasury reports (exported PDF/Excel) | `treasury-reports/exports/{export}/download` (`TreasuryReportController`) | A4 |
| 65 | Payment request / payment batch / petty cash / advance vouchers | no print in erp-saas; recommended in .NET (signature lines) | A4 |

## 11. Fixed Assets — Phase 6

| # | Document | erp-saas source | Format (fixed) |
|---|----------|-----------------|-------|
| 66 | **Asset label** (tag with code/QR) | `fixed-assets/{asset}/label` | Label (fixed size) |
| 67 | Depreciation preview / schedule | `fixed-asset-depreciation/preview` | A4 |
| 68 | Fixed asset reports | `fixed-asset-reports/exports/{export}/download` (`FixedAssetReportController`) | A4 |

## 12. Recurring billing — Phase 6

| # | Document | erp-saas source | Format (fixed) |
|---|----------|-----------------|-------|
| 69 | Billing contract preview | `billing-contracts/preview` | A4 |
| 70 | Billing reports | `billing-reports/exports/{export}/download` (`BillingReportController`) | A4 |

## 13. Kitchen — Phase 5

| # | Document | erp-saas source | Format (fixed) |
|---|----------|-----------------|-------|
| 71 | Kitchen reports (PDF) | `kitchen-reports/{report}` → `kitchen.reports.pdf` (`KitchenReportController`) | A4 |
| 72 | Production order / requisition sheet | no print in erp-saas; recommended for the kitchen floor | A4 |

## 14. Management reporting — Phase 8

| # | Document | erp-saas source | Format (fixed) |
|---|----------|-----------------|-------|
| 73 | Monthly management report | `MonthlyReportController` (PDF), `ManagementReportExport` | A4 |

## 15. Transport — Phase 8

| # | Document | erp-saas source | Format (fixed) |
|---|----------|-----------------|-------|
| 74 | **Road manifest** | `road-manifest/{id}/print` | A4 |

## 16. HRM & Payroll — Phase 7

| # | Document | erp-saas source | Format (fixed) |
|---|----------|-----------------|-------|
| 75 | **Payslip** (single, per month) | `payslip/pdf/{id}/{m}`, `payslip/payslipPdf/{id}/{month}`, `payslip/pdf`, `payslipPdf` | A4 |
| 76 | Payslips bulk print / export | `export/payslip`, `payslip/bulkpayment/{date}` | A4 |
| 77 | Payslip email | `payslip/send/{id}/{m}` | (email PDF) |
| 78 | Payroll report | `report/payroll` | A4 |
| 79 | HRM tax report | `report/hrm_tax` | A4 |
| 80 | Monthly attendance report | `report/monthlyAttendance` | A4 |
| 81 | Leave report | `report/leave` | A4 |
| 82 | Employee profile | `employee/pdf/{id}` | A4 |
| 83 | **Experience certificate** | `employee/exppdf/{id}`, `employee/template/*` | A4 |
| 84 | **NOC** | `employee/nocpdf/{id}`, `employee/template/*` | A4 |
| 85 | **Joining letter** | `job-onboard/pdf/{id}`, `employee/template/*` | A4 |
| 86 | **Offer letter** | `jobApplication/template/*` | A4 |
| 87 | Job application print | `jobApplication/template/*` | A4 |

## 17. Settings & branding — Phase 0

| # | Feature | erp-saas source (replaced) |
|---|---------|-----------------|
| 88 | **Document branding**: one document logo, company block, document footer, accent colour, signature/stamp; live preview on a sample invoice, receipt and report | replaces `DocumentLayoutController`, `DocumentLayoutCatalog`, templates 1–13, `document-layouts/preview` |
| 89 | Per-document options (show bank accounts, product codes, notes; footer note per document type) | replaces `print-setting`, `settings/print`, per-type `*_template`, `*_color`, `*_logo` |
| 90 | POS receipt options (show logo, show tax breakdown, footer message) | replaces `pos-print-setting`, `pos_template` |
| 91 | Payslip uses the same document logo | replaces `payslip/logo` |
| 92 | Printer per document type per PC (+ test print), kitchen/bar printer per zone per branch | replaces `pos-printer`, `pos/restaurant/print-config`, `test-print` |

---

## Not built (excluded modules)

| Print | Excluded module |
|-------|-----------------|
| Contract PDF (`contract/pdf/{id}`) | CRM |
| Lead / deal labels and reports (`leads/{id}/labels`, `deals/{id}/labels`, `report/lead`, `report/deal`) | CRM |
| Project report (`project_report/show`) | Project |
| Hotel reports (`HotelReportController`) | Hotel |
| Printer agent templates (`pos/agent-template-preview`, `pos/restaurant/agent-printers`) | Printing agent (replaced by Windows printing) |
| Backup download (`backup/download`) | not a document (backup is in Settings → Server) |

---

## Totals

| Group | Documents |
|-------|-----------|
| Business documents (invoices, receipts, notes, vouchers, letters, labels) | ~45 |
| Reports | ~40 |
| Settings / designer | 5 |
| **Total to build** | **~93** |
