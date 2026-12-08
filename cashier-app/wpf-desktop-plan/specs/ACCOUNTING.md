# Spec — Chart of Accounts, Business Mapping & Posting

Feature reference: `erp-saas` (checked 2026-11-25). **Same features, new design.** This spec covers module 13 (Accounting), the posting engine used by every module, and the account mapping used by Sales, Purchases, POS, Inventory, Treasury, Fixed Assets and Payroll.

---

## 1. How it works in erp-saas today

### 1.1 Chart of accounts
- **`chart_of_accounts`:**
  - code, type, sub_type, parent, `parent_account_id`, enabled, description
  - **names and descriptions in separate columns per language** (`name`, `name_fr`, `name_zh`, `name_es`, `name_pt_br`…)
  - types, sub-types and parents are separate tables, also with per-language columns
- Imported from CSV (`ChartOfAccountCsvImportService`, `SyncChartOfAccountsFromCsv`): Mozambique-style numeric codes (classes 1–8, e.g. 41 customers, 42 suppliers, 61–88 results).
- **Bank accounts** (`bank_accounts`): holder, bank, number, linked `chart_account_id`, `opening_balance` (a balance column that postings change).

### 1.2 Two ledgers at once
| Ledger | Used by | Shape |
|--------|---------|-------|
| **`transaction_lines`** (old) | Invoices, bills, POS, expenses, revenues, payments, POS shift cash in/out, journal entries (copied) | One row = one side: `account_id`, `reference` (free text: `'Invoice'`, `'Bill Account'`, `'POS Cash In'`, `'Expense Payment'`…), `reference_id`, `reference_sub_id`, date, debit, credit. **No journal header.** |
| **`journal_entries` + `journal_items`** (new) | Manual journals, journal import, treasury, fixed assets, payroll, kitchen loss, warehouse loss, VAT settlement, fiscal year closing, opening balances | Header (date, reference, description, journal no., source, status, accounting period) + lines (account, debit, credit) |

Reports must merge both (`LedgerAccountBalanceService`, 630 lines, including `forceBalanceWithinTolerance`).

### 1.3 How accounts are chosen ("business mapping" today)
Accounts are picked in **many different ways**:

| Posting | Account source |
|---------|----------------|
| Invoice line (income) | product `sale_chartaccount_id` |
| Bill line (expense) | product `expense_chartaccount_id`, or bill account line `chart_account_id` |
| **Receivable / payable** | **hard-coded code lookup** `ChartAccountResolver::resolveByCodeOrPrefix('411'→'41')` and `('421'→'42')`, posted as the **difference** needed to balance (`DocumentLedgerService::balanceDocumentLines`) |
| Opening balance equity | hard-coded `'59'` → `'51'` |
| Payments / revenues / POS cash | the bank account's `chart_account_id` |
| POS shift cash in/out | bank/source/target `chart_account_id`, expense category account |
| Payroll | employee `salary_chart_account_id`; per allowance / commission / loan / overtime / other payment / deduction row `chart_account_id`; settings `payroll_salaries_payable_account`, `payroll_irps_liability_account`, `payroll_inss_employee_liability_account`; `payroll_integration_mode` (`hrm_only` / integrated) |
| Treasury, fixed assets | category/account fields on each document, journal entries |
| Product categories | category `chart_account` field (category types include income/expense/asset/liability/equity) |

**Management "mapping"** (`ManagementRule`, `ManagementAccountMapping`):
- management categories (code, name, **group, subgroup**, sort)
- each chart account is mapped to a group/subgroup, plus supplier defaults and management cost centres
- this feeds the monthly management report

The **DRE** maps accounts by **code and name** (`DreDemonstracaoResultadosService`).

### 1.4 What posts what (summary)
| Business flow | erp-saas posting |
|---------------|------------------|
| Sales invoice | Cr income per product line; Dr receivable **as the plug**. *No separate VAT account posting was found in the invoice/bill flow*: VAT reports are computed from documents (`VatModeloAReportService`). |
| POS sale | POS → invoice (`PosToInvoiceService`), posted like an invoice; internal consumption excluded |
| Customer payment | Dr bank chart account / Cr receivable |
| Supplier bill | Dr expense per product/account line; Cr payable **as the plug** |
| Supplier payment | Dr payable / Cr bank |
| Expenses, revenues | Lines per category account and bank |
| Stock | **No inventory / cost-of-goods postings on sales or purchases.** Warehouse loss and kitchen loss post journals at cost. Warehouse transfers post nothing. |
| Payroll | **Posted at payment** (not when the payroll is run): Dr salary/allowance expenses, Cr IRPS / INSS / loans / deductions, Cr/Dr salaries payable, bank. Differences are **plugged** to keep it balanced. |
| Treasury, fixed assets, VAT settlement, closing | Journal entries |

---

## 2. Problems found (fix, don't copy)

| # | Problem | Evidence |
|---|---------|----------|
| A1 | **Two ledgers**; reports merge them and sometimes force balance | `transaction_lines` + `journal_items`, `forceBalanceWithinTolerance` |
| A2 | `transaction_lines` has no journal header; a document's lines are found by free-text `reference` strings | `Utility::addTransactionLines` |
| A3 | Receivable/payable **plugged with the difference**, so errors hide inside AR/AP instead of being rejected | `DocumentLedgerService::balanceDocumentLines` ("historically posted only one side") |
| A4 | **Hard-coded account codes** (`411`, `421`, `59`, `51`) found by prefix | `ChartAccountResolver` |
| A5 | Account choice spread over products, categories, bank accounts, employees, payroll rows and settings, with **no single mapping screen** and no check that it's complete | §1.3 |
| A6 | **VAT not posted to VAT accounts** in the invoice/bill flow; VAT reports come from documents, so books and VAT return can disagree | invoice/bill posting, `VatModeloAReportService` |
| A7 | **No perpetual inventory or cost of goods sold**: stock value isn't in the books, and gross margin isn't in the P&L | no COGS postings |
| A8 | Payroll expense recognized **only at payment**; plug lines; comment "this app decreases bank on debit" (inverted bank sign) | `PayrollAccountingService` |
| A9 | Bank balance stored as an editable column changed by postings | `bank_accounts.opening_balance`, repair commands |
| A10 | Repair commands for imbalances | `FixJournalRoundingImbalances`, `RepairBankAccountOpeningBalances`, `JournalRoundingRepairService` |
| A11 | Per-language name **columns** (adding a language = schema change) | `name_fr`, `name_pt_br`… |
| A12 | Category types mix product categories and account types | `ProductServiceCategory::$catTypes` |
| A13 | Statements (DRE, management) map accounts by **name text** | DRE service |

---

## 3. New design

### 3.1 Principles
1. **One ledger.** Every financial effect is a balanced journal (header + lines). The total is checked when posting, and it's rejected if it doesn't balance. No plugs.
2. **Posting engine + business mapping.** Modules never pick accounts. They raise a **business event** with amounts and context. The engine turns it into journal lines using the **account mapping**.
3. **No hard-coded codes.** Every account comes from mapping data, seeded with Mozambique PGC defaults and editable.
4. **Balances are calculated** from the ledger. Bank, customer and supplier balances are never edited directly.
5. **Same transaction:** the document, its stock movements and its journal are saved together. Voids post a **reversal journal** linked to the original.

### 3.2 Schema (prefix `acc_`)
```
acc_account             id, code UNIQUE, parent_id, level, class (asset|liability|equity|income|expense),
                        normal_balance (debit|credit), is_postable (leaf only), allow_manual,
                        is_reconcilable, is_control (AR/AP/inventory: only via sub-ledger),
                        required_dimensions (branch|cost_centre|...), currency NULL, active
acc_account_translation account_id, language, name, description        -- any number of languages
acc_fiscal_year         id, name, start_date, end_date, status (open|closing|closed)
acc_period              id, fiscal_year_id, month, start, end, status (open|soft_locked|closed)
acc_journal_type        id, code (SAL, PUR, POS, BNK, CSH, PAY, INV, FA, TRS, GEN, OPN, CLS), name, series_id
acc_journal             id, journal_type_id, number (Document Series), date, period_id, branch_id,
                        description, source_module, source_type, source_id, status (draft|posted|reversed),
                        reversal_of_id NULL, posted_by, posted_at
acc_journal_line        id, journal_id, line_no, account_id, debit, credit, currency, fx_rate, amount_fx,
                        branch_id, cost_centre_id NULL, party_type (customer|vendor|employee) NULL, party_id NULL,
                        tax_code_id NULL, tax_base NULL, product_id NULL, description,
                        dim1..dim4 (or acc_line_dimension table)
                        CHECK (debit >= 0 AND credit >= 0 AND (debit = 0 OR credit = 0))
acc_tax_code            id, code, name, rate, kind (output|input|withholding), sales_account_id, purchase_account_id,
                        report_box (VAT Modelo A box), active
acc_tax_group           id, name  + acc_tax_group_item (tax_group_id, tax_code_id, sequence, compound)
acc_bank_account        id, name, bank, number, iban/nib, currency, account_id (ledger), branch_id NULL, kind (bank|cash|mobile_money|card_clearing)
acc_payment_method      id, code (cash, card, visa, mpesa, bank_transfer, cheque, credit, internal…),
                        kind, clearing_account via mapping, requires_reference, active
acc_report_layout       id, code (balance_sheet, pnl, dre, management_monthly), name
acc_report_line         id, layout_id, parent_id, code, name, sign, sort, formula NULL
acc_report_mapping      layout_id, report_line_id, account_id OR account_code_range   -- replaces name matching
```

### 3.3 Business mapping (the "Account Mapping" screen)
A **mapping key** = business event role, e.g. `sales.receivable`, `sales.revenue`, `sales.vat_output`, `pos.cash_drawer`, `inventory.asset`, `inventory.cogs`, `payroll.salary_expense`, `payroll.irps_payable`.

```
acc_mapping_key         code, module, name, description, required (bool), allowed_classes
acc_mapping             id, key_code, scope_type (company|branch|category|product|customer_group|
                        vendor_group|bank_account|payment_method|tax_code|warehouse|employee|
                        payroll_component|asset_category|expense_category|treasury_category),
                        scope_id NULL, account_id, valid_from NULL
```

**Resolution order** (most specific wins): product → category → warehouse/branch → company default. For example, revenue for a drinks product uses the "Drinks" category mapping, else the company `sales.revenue`.

**Screen:**
- Keys are grouped by module (Sales, Purchases, POS, Inventory, Banking, Treasury, Fixed assets, Payroll, Tax, Closing).
- Each row shows the default account plus overrides, in a compact grid with search.
- A **"Mapping check"** shows missing required keys. A module can't post (and its go-live check fails) until its required keys are mapped.
- **Seeded** with a Mozambique PGC-NIRF default chart and default mappings. The admin can change any of it.
- Management groups (§1.3) become **report layouts** (`acc_report_layout` "management_monthly"), mapped by account, not by name.

### 3.4 Posting rules per module (default design, to be confirmed by the accountant)

| Business event | Debit | Credit |
|----------------|-------|--------|
| **Sales invoice** issued | `sales.receivable` (customer) | `sales.revenue` (per line, by product/category), `sales.vat_output` (per tax code) |
| + cost of goods sold (perpetual, D7) | `inventory.cogs` | `inventory.asset` (at movement cost) |
| **POS cash sale** | payment method account (`pos.cash_drawer` per branch/till, `pos.card_clearing`, `pos.mpesa`…) | revenue, VAT output; `pos.tips_payable` for tips |
| **POS credit sale** | `sales.receivable` | revenue, VAT |
| **POS internal consumption** | `inventory.internal_consumption_expense` (by branch/cost centre) | `inventory.asset` (at cost) |
| Credit note / POS return | revenue, VAT output | receivable / cash |
| Customer receipt | bank/cash account | `sales.receivable` |
| **Goods received** (purchase delivery) | `inventory.asset` | `purchases.grni` (goods received, not invoiced) |
| **Supplier bill** | `purchases.grni` (stock lines) or expense (service lines), `purchases.vat_input` | `purchases.payable` (vendor) |
| Supplier payment | `purchases.payable` | bank/cash |
| Expense (direct) | expense category account, VAT input | bank/cash or payable |
| Stock loss / write-off | `inventory.loss_expense` | `inventory.asset` |
| Stock count difference | `inventory.asset` / `inventory.count_variance` | the other side |
| **Stock transfer** same branch | *(no journal: stock value moves between warehouses inside the same account)* | |
| Stock transfer between branches | `inventory.asset` (dest. branch) via `inventory.in_transit` | `inventory.asset` (source branch) |
| Kitchen production | `inventory.asset` (prepared product) | `inventory.asset` (ingredients) / `kitchen.production_variance` |
| Bank transfer / cash drop / cash in | destination account | source account |
| POS shift over/short | `pos.cash_difference` | cash drawer (or reverse) |
| **Payroll run (accrual)** | `payroll.salary_expense`, allowances, overtime, commissions, `payroll.employer_inss_expense` | `payroll.salaries_payable`, `payroll.irps_payable`, `payroll.inss_payable` (employee + employer), `payroll.loan_receivable`, other deductions |
| Payroll payment | `payroll.salaries_payable` | bank/cash |
| Payment of IRPS/INSS to the state | `payroll.irps_payable` / `inss_payable` | bank |
| Fixed asset acquisition / depreciation / disposal | asset / `fa.depreciation_expense` / … | payable / `fa.accumulated_depreciation` / … |
| Treasury receipts, payments, advances, petty cash | per treasury category mapping | per treasury category mapping |
| VAT settlement | VAT output | VAT input, VAT payable/receivable |
| Year-end closing | income accounts | expense accounts, `closing.retained_earnings` |

Each row is one **posting rule** in code, reading mapping keys only. All dimensions (branch, cost centre) are filled from the source document, so branch P&L and cost-centre reports work from Phase 2 (AUDIT D9).

### 3.5 Improvements in the flows
- **Payroll** posts an **accrual journal when the payroll run is approved**, then a payment journal (fixes A8).
- **VAT** is posted to tax-code accounts on every document, so the **VAT Modelo A report reads the ledger tax lines** and reconciles with the books (fixes A6).
- **Customer / supplier / employee sub-ledgers** come from `party_type/party_id` on journal lines. Control accounts can only be posted through documents.
- **Bank balance** = sum of ledger lines. Bank reconciliation matches statement lines to journal lines.
- **Period control:** posting into a closed period is refused. A soft lock allows only users with permission. The business-day lock carries over.
- **Opening balances:** one opening journal per fiscal year (`OPN`), entered on screen.
- **Journal numbering** per journal type through Document Series.
- **Account names in any language** through the translation table.

### 3.6 Reports (from the one ledger)
Trial balance, general ledger, P&L (normal / summary / horizontal), balance sheet (normal / horizontal), DRE, cash flow, income/expense summaries, receivables/payables ageing, customer/vendor statements, tax summary, VAT Modelo A, management monthly report. Each is a **report layout** with mapped lines, filterable by branch, cost centre and period (PRINT-DOCUMENTS #41–62, #73).

---

## 4. Open questions for the accountant
1. **Perpetual inventory with COGS** (recommended) or periodic (stock value only at count)? Ties in with costing, AUDIT D7.
2. Confirm the default Mozambique PGC-NIRF chart and the **default mapping** for each key in §3.4.
3. VAT: tax codes and Modelo A boxes; is VAT due on invoice or on payment?
4. Payroll: employer INSS rate and accounts; when is IRPS/INSS paid?
5. Branch accounting: one company ledger with **branch as a dimension** (recommended), or separate books per branch?
6. Multi-currency: which documents can be in foreign currency, and how are exchange differences posted?
