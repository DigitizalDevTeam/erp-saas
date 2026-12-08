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
| Switch user (PIN) | ✅ | POS window top bar; open tables stay on the Hub |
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
| Order type: Dine in / Delivery / Takeaway (+ Kiosk) | ✅ | buttons on the order header and floor |
| Reset | ✅ | Empty / back to floor |
| Open table (panel) | ✅ | floor tap |
| Select table button | ✅ | |
| Check selector (guest checks) | ✅ | SwitchCheck |
| Close table (manager / emergency) | ✅ | frees a table with nothing left to pay; refuses otherwise (as erp-saas) |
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
| New delivery/takeaway button | ✅ | Takeaway, Delivery, Kiosk |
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

1. ~~Switch user (PIN) in the POS window.~~ ✅
2. Guest email (order types already present).
3. ~~Close table.~~ ✅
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

## 12. Permissions (erp-saas roles → Hub permissions)

erp-saas has the roles Cashier (`pos restaurant full`), Waiter (`pos restaurant waiter`), Manager
(`pos restaurant manager`), Bar/Kitchen (`manage pos production`), plus `manage pos` and `give pos credit`.
The Hub has the same roles with a level per action: **Yes**, **Ask** (a manager approves on the spot,
like the erp-saas manager password / PIN) or **No**. The Hub checks every action; the screen also greys
out buttons the user can't use.

| Action | erp-saas rule | Hub permission | Manager | Cashier | Waiter | Status |
|---|---|---|---|---|---|---|
| Open the restaurant POS, send orders | any POS role | `pos.sell` | Yes | Yes | Yes | ✅ |
| Join / move table, transfer items, split | any POS role | `pos.table.transfer` | Yes | Yes | Yes | ✅ |
| Pay / issue invoice / bill payment | Cashier, Manager, `manage pos` (waiter has no Pay button) | `pos.pay` | Yes | Yes | No | ✅ new |
| Credit (on account) sale | `give pos credit` or `manage pos` | `pos.payment.credit` | Yes | Ask | No | ✅ new |
| Credit over the limit / overdue | — | `pos.credit.over_limit` | Ask | No | No | ✅ |
| Void a sent line | Manager directly; others with manager password / PIN | `pos.line.void` | Yes | Ask | Ask | ✅ |
| Delete sent lines | `manage pos` / company admin only | `pos.line.delete_sent` | Ask | No | No | ✅ |
| Remove unsent lines | any POS role | `pos.line.remove_unsent` | Yes | Yes | Yes | ✅ |
| Cancel the whole order | manager | `pos.order.cancel` | Yes | Ask | Ask | ✅ |
| Work on another waiter's table | waiter sees only assigned tables | `pos.table.others` | Yes | Yes | Ask | ✅ |
| Close table (emergency) | Cashier, Manager, `manage pos` | `pos.table.close` | Yes | Yes | No | ✅ |
| Reassign tables between waiter shifts | not waiter | `pos.table.reassign` | Yes | Yes | No | ✅ permission; dialog = item 4 |
| Change / close shift | Cashier, Manager, `manage pos` | `pos.shift.close` | Yes | Yes | No | ✅ |
| Day close / EOD | Manager | `pos.day.close` | Yes | No | No | ✅ |
| Discount over limit, price override | — | `pos.discount.over_limit`, `pos.price.override` | Yes | Ask | Ask | ✅ |
| Open drawer | — | `pos.drawer.open` | Yes | Ask | No | ✅ |
| Production screen | Bar / Kitchen | `production.screen` | Yes | No | No | ✅ |

When P1 syncs users and roles from erp-saas, a user's erp-saas permissions map onto these Hub roles
(full → Cashier, waiter → Waiter, manager → Manager, manage pos → Manager + delete sent lines,
give pos credit → `pos.payment.credit` = Yes).
