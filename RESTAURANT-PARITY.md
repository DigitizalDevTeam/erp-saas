# Restaurant POS: parity with erp-saas

Every control on the erp-saas Restaurant POS (`resources/views/pos/index-restaurant.blade.php`,
`restaurant.blade.php`, `partials/restaurant-cart-row.blade.php`, `show.blade.php`, `pin-entry.blade.php`)
compared with the .NET screen (`RestaurantView.xaml`, `RestaurantPage.cs`, `RestaurantOrderTools.cs`,
`PosShift.cs`, `PosWindow.xaml`). This is the P3 work list in POS-LAN-PHASES.md.

Legend: ✅ present · 🟡 partial · ❌ missing · ➖ deliberately not in the cashier app (reason given)

## 1. Top bar

| erp-saas control | .NET | Notes / work |
|---|---|---|
| Open shift (branch, operational shift, opening balance) | ✅ | PosShift OpenShift |
| End shift + closing balance | ✅ | StartCloseShift / ConfirmCloseShift |
| Add closing balance (cash count) | ✅ | in close-shift panel |
| Fullscreen toggle | 🟡 | window opens maximized; **add F11 / button for true fullscreen** |
| Printer settings | 🟡 | lives in Settings → Kitchen printers; **add top-bar shortcut** |
| Link to POS Restaurant / POS Retail | ✅ | mode switch in PosWindow |
| Dashboard link | ✅ | Back office button |
| Switch user (PIN) | ❌ | **add Switch user button: PIN pad, keeps the shift and open tables** |
| Clock, user name | ✅ | |
| Install app (PWA) | ➖ | native app |

## 2. Reports & more dropdown

| erp-saas item | .NET | Notes / work |
|---|---|---|
| Shift report | ✅ | ShowShift / PrintShift (kept, decision) |
| Day Summary | ✅ | ShowDay / PrintDay |
| Day closed / EOD report (+ close all shifts & EOD) | 🟡 | CloseDay exists; **add the "close all open shifts then EOD" step and the day-closed warning** |
| POS Shifts | ✅ | menu page |
| Pay receipts (search by POS no., customer, amount, then pay/reprint) | 🟡 | retail has Recall/Reprint; **add Pay receipts dialog to the restaurant** |
| POS summary, balances, daily/monthly, by branch, vs purchase, sales by category, minimum stock | ➖ | reports are in ERP SaaS (user: "no report") |
| Product barcode, barcode setting, print setting | ➖ | back office in ERP SaaS |

## 3. Order header (restaurant panel)

| erp-saas control | .NET | Notes / work |
|---|---|---|
| Branch select | ➖ | the till is bound to one branch at pairing |
| Warehouse select | 🟡 | till warehouse fixed; **per-product warehouse picker (warehouses-for-product) in restaurant** (retail has it) |
| Order type dropdown: Dine in / Delivery / Takeaway | 🟡 | New takeaway exists; **add Delivery as its own type and the dropdown** |
| Reset | ✅ | Empty / back to floor |
| Open table (panel) | ✅ | floor tap |
| Select table button | ✅ | |
| Check selector (guest checks) | ✅ | SwitchCheck |
| Close table (manager / emergency) | ❌ | **add, with manager approval** |
| Guest name / email / phone (delivery, takeaway) | 🟡 | name + phone; **add email** |
| Manage tables | ❌ | **add: search, status (available/occupied/reserved), set available, seats** |
| Reassign tables between waiter shifts (from shift → to shift, tick tables) | ❌ | **add inside Manage tables** |

## 4. Customer card

| erp-saas control | .NET | Notes / work |
|---|---|---|
| Customer select | 🟡 | only in the pay panel; **add to the order header** |
| Edit / Change customer | ❌ | **add** |
| Add new customer (name, contact, email, tax no., address) | ❌ | retail has it; **add to restaurant (offline: queued, P4)** |
| Customer balance shown | ❌ | **add (online-preferred, cached)** |
| Pay balance (amount, method, account, open invoices) | ❌ | **add (online-preferred)** |

## 5. Floor plan

| erp-saas control | .NET | Notes / work |
|---|---|---|
| Area select | ✅ | |
| Layout view with table status colours | ✅ | UseLayout |
| Zoom − / + / Fit | ❌ | **add** |
| New delivery/takeaway button | 🟡 | takeaway only; **add delivery** |
| Open delivery/takeaway orders list | ✅ | "Others" list |
| Open table modal: waiter, guests, customer name | ✅ | |

## 6. Order actions

| erp-saas control | .NET | Notes / work |
|---|---|---|
| Send to production | ✅ | |
| Pay | ✅ | |
| Open drawer | ✅ | |
| Join table | ✅ | |
| Move table | ✅ | |
| Transfer items (tick items, select all, target table) | 🟡 | done through split-to-target; **add the dedicated dialog with select-all** |
| Split bill: equal parts | ✅ | |
| Split bill: by items with guest-check label | 🟡 | **add the guest label field** |
| Empty cart (unsent lines) | ✅ | |
| Delete selected (multi-select, confirm, cancel) | ❌ | **add select mode for unsent lines** |
| View bill / print bill | ✅ | |
| Print kitchen slip | ✅ | |
| Preparation time (minutes, product defaults) | ✅ | |
| Status legend (sent / preparing / done) | ✅ | |

## 7. Cart line

| erp-saas control | .NET | Notes / work |
|---|---|---|
| − / qty / + | ✅ | |
| Note per line | ✅ | |
| Delete (unsent) with confirm | ✅ | |
| Void (sent) with reason + password / manager approval | ✅ | approval prompt |
| Status dot, "manager approved" mark | 🟡 | **show the approved mark** |
| Variant picker, options, kits | ✅ | |

## 8. Totals

| erp-saas control | .NET | Notes / work |
|---|---|---|
| Sub total, total | ✅ | |
| Discount: Fixed / Percentage dropdown | 🟡 | percentage only; **add Fixed** |

## 9. Product area

| erp-saas control | .NET | Notes / work |
|---|---|---|
| Search product | ✅ | |
| Category bar with prev/next | ✅ | |
| Subcategory bar | ❌ | **add** |
| Barcode scan | 🟡 | retail scans; **add to restaurant** |

## 10. Payment dialog

| erp-saas control | .NET | Notes / work |
|---|---|---|
| Method: cash, card, credit, mixed, visa, M-Pesa, bank transfer, cheque, internal | ✅ | from the method list; mixed = several payments |
| Document type: cash sale / credit sale / internal consumption | ✅ | |
| Amount, change | ✅ | |
| Transaction ID | ✅ | Reference |
| Credit terms (list or days) | ❌ | **add for credit sales** |
| Tip | ✅ | |
| Notes | ❌ | **add** |
| Issue invoice | ✅ | |
| Hotel room / folio charge | ➖ | hotel module is cloud-only (online-preferred later) |

## 11. Offline / status

| erp-saas control | .NET | Notes / work |
|---|---|---|
| Offline banner, pending-sync badge, status badge | ❌ | **add (P4/P5): Hub online/offline, cloud sync pending count** |
| Offline pay confirm | ❌ | P5 till queue |

## Work list (P3)

1. Switch user (PIN) in the POS window.
2. Order type dropdown with Delivery; guest email; new delivery button on the floor.
3. Close table (manager approval).
4. Manage tables + reassign tables between waiter shifts.
5. Customer in the order header: select, change, add new, balance, pay balance.
6. Floor zoom − / + / Fit.
7. Transfer items dialog (select all); split-by-items guest label.
8. Delete-selected mode for unsent lines.
9. Fixed / percentage discount.
10. Subcategory bar; barcode scan in the restaurant.
11. Payment: credit terms, notes.
12. Pay receipts dialog; close all shifts + EOD; day-closed warning.
13. Per-product warehouse picker in the restaurant.
14. Manager-approved mark on lines; fullscreen (F11); printer settings shortcut.
15. Offline / sync status badges (with P4/P5).
