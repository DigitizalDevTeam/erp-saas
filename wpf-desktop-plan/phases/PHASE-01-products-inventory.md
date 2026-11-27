# Phase 1 — Products & Inventory

**Goal:** products of every kind, and stock across **several warehouses and branches**, managed from any PC with a correct stock ledger.
**Spec:** [specs/PRODUCTS-INVENTORY.md](../specs/PRODUCTS-INVENTORY.md). **Size:** L · 8–12 person-weeks.
**Before starting:** costing method (decision 11), per-branch prices?, weighed items?, central warehouses?

## Progress (code in `C:\laragon\www\erppos`)

Decisions for the open questions:
- costing is a moving weighted average per warehouse;
- central warehouses (no branch) are allowed;
- price lists, weighed (scale) barcodes and the AI description button are left out for now.

- [x] **Part 1 — master data:**
  - **Inventory module** (`inv_` tables).
  - **Units and conversions:** global or per product. Default units are un / kg / g / L / ml / cx, with kg→g and L→ml.
  - **Categories:** a tree with path, POS visibility, production zone and default tax; a category can't be inside itself.
  - **Warehouses:** per branch or central. Each branch gets one store warehouse automatically, plus a system in-transit warehouse.
  - **Bins.**
  - **User ↔ warehouse access** (`inv_user_warehouse`): no rows means no access; admins see all; one default per branch.
  - **Products:** the 5 kinds, where kits, dishes and services never keep their own stock.
    - Code from the "product" series.
    - Several taxes and several barcodes (box = 12) per product.
    - Sale and purchase units must have a conversion.
    - Lot or serial tracking; serials need a whole unit.
    - POS colour, restaurant zone and preparation time.
  - Barcode scan lookup.
  - **Screens:** Products (list + tabbed form) and Inventory setup (categories, units, conversions, warehouses, access).
  - 110 tests.
- [x] **Part 2 — stock ledger:**
  - **One writer:** `StockService` is the only code that changes stock. Each change is an append-only movement (18 fixed movement types), and the balance (per warehouse / product / variant / lot), the moving-average cost per warehouse, the lots and the serials are updated in the same transaction.
  - **Never clamped:** short stock is refused with "only X left in Y" unless the product, the warehouse or a manager approval allows negative stock; lots and serials never go negative.
  - **Lots:** taken FEFO / FIFO / LIFO and split across lots.
  - **Serials:** one per unit, and they can only leave the warehouse they are in.
  - **Voids:** a void posts reversals of the exact original movements (same lots, serials and cost), and is refused when the stock has already been used.
  - **Receipts** (opening / receipt) and **adjustments** (loss / write-off / correction ± / internal use) are numbered (ENT…, AJ…) and posted in one transaction that retries on a clash. Units are converted, so a box is entered as 24 units.
  - **Adjustments and voids are sensitive:** a cashier needs a manager PIN (new `RequireAction` filter with the `X-Approval-Id` header).
  - **Access:** everything is limited to the caller's warehouses.
  - **Nightly consistency check:** ledger vs balances; admins are notified on a mismatch.
  - **Stock screen:** on hand with value and next expiry, the selected product's ledger with a running balance, receipts, adjustments and voids.
  - The app now formats dates and numbers as en-GB / pt-PT.
  - 123 tests.
- [x] **Part 3 — transfers and counts:**
  - **Transfers** (TR…): draft → sent (out of the source into the system in-transit warehouse) → received (into the destination).
    - Lots, serials and cost travel with the goods.
    - "Receive with differences": what doesn't arrive (quantity or listed serials) is a transit loss, and the received quantity is kept per line.
    - Same-site one-step transfer; cancelling a sent transfer returns the goods.
    - Sending needs "transfer" on the source and receiving needs "receive" on the destination.
    - Receivers at the destination get a notification.
  - **Counts** (CNT…):
    - Starting a count snapshots the system quantities per product (per lot for lot-tracked), for the whole warehouse or a category tree; one open count per warehouse.
    - Counted quantities can be entered over several sessions; uncounted lines change nothing.
    - Posting writes count-difference movements and needs the adjust permission (a manager PIN for cashiers).
    - Serial items that differ must be adjusted with their serials first.
  - Reversals undo newest-first. Stock reads include unsaved balances, so a multi-step post stays in one transaction.
  - Stock screen: Transfers and Counts tabs.
  - 132 tests. Checked live on MySQL: ledger = balances.
- [x] **Part 4 — variants, options, kits, recipes, ConsumptionResolver, availability API:**
  - **Variants:** attributes (e.g. Size, Colour) generate every combination, up to 200. Each variant has its own code and an optional price and cost. Removed combinations are switched off, not deleted. Stock is kept per variant; receipts, adjustments, transfers and counts need the variant (a picker appears on the line).
  - **Options:** groups with required / min / max. Each choice takes its own product from stock and can add an extra price.
  - **Kits:** selling the kit takes the components, not the kit itself.
  - **Recipes:** draft → approved, with yield, loss % and alternative ingredients. Changing an approved recipe starts a new version; approving retires the old one.
  - **ConsumptionResolver** (`POST /inventory/resolve`), in this order: options, then kit, then recipe, then the item itself. Nested parts are allowed; a product that contains itself is refused (max depth 8).
  - **Availability** (`POST /inventory/availability`): sellable quantity per warehouse the user may sell from, and the ingredient that runs out first.
  - Product form: Variants / Options / Kit / Recipe tabs, shown for the kinds that use them. Stock on hand shows the variant.
  - Number fields no longer show the clear and spin buttons, which hid the value. Lists no longer show rows twice when two loads overlap.
  - 142 tests. Checked live on MySQL: a burger menu takes 0.315 kg of beef for two menus (150 g + 5 % loss each), and a shirt receipt without a variant is refused.
- [x] **Part 5 — prints:**
  - Rendered on the Hub with the shared layouts, in the company document language; the PC previews and prints them on the printer set for the slot.
  - **Stock list** (as filtered on screen, per warehouse with totals), **receipt / adjustment** documents, **transfer note** (sent, received, difference) and **count sheet** (blind sheet to count with, and the result with differences). All have signature boxes.
  - **Product labels** 50 × 30 mm with a Code 128 barcode (the product's barcode, else its code), one set per variant. New "Product labels" printer slot; the printer test prints a sample label. At most 500 labels per run.
  - A document outside the user's warehouses is "not found". Opening, cancelling or posting a transfer or count by id now checks the user's warehouses too (before, any id could be opened).
  - 148 tests. All prints checked as images from the live Hub.

## Module 4 — Products
- [x] **Part 6 — stock rules, alerts, zone sources, menu:**
  - **Stock rules:** min / max / reorder quantity (decimals) per product, for one warehouse or all and one variant or all. A warehouse rule beats an all-warehouses rule, then a variant rule beats a product rule. Edited on the product's Stock tab.
  - **Low-stock alert by event:** the stock writer records the quantity before the first change in a request; after the request the committed quantity is compared, so only a real crossing below the minimum notifies (store keepers of that warehouse plus inventory managers and admins). A refused or rolled-back posting raises nothing.
  - **Low stock** tab on the Stock page: products below the minimum, suggested quantity = reorder quantity, else up to max.
  - **Zone sources:** per branch, the kitchen and bar source warehouses (Inventory setup → Kitchen & bar). The availability API, given a branch, returns warehouses in POS order: zone source, user default, the rest.
  - **Sidebar** in erp-saas order with group labels (HRM, User management, Products & stock, Settings; others appear when built).
  - Transfer / count routes by id check the user's warehouses. The Counts tab picks a warehouse by default.
  - 154 tests. Checked live: a loss taking Coca-Cola from 62 to 59 under a minimum of 60 notified the admin.
- [ ] Part 7 — accounting accounts and dimensions on products and categories (with the Accounting module); price levels (open question: per-branch prices or discount levels)
- [x] Product kinds: stock item, service, ingredient, kit, composite dish
- [x] Product form (compact, tabbed, responsive): general, sales & tax (**tax group**), purchase, **units + conversions**, stock (track, negative, lot/serial, FEFO/FIFO/LIFO, expiry alert, warranty), barcodes (several), restaurant (zone, prep time), accounting accounts, dimensions — accounting accounts and dimensions move to Part 7
- [x] Categories (tree, POS visibility, production zone, default tax and accounts); no accounting types mixed in
- [x] **Variants with any attributes**, generated combinations
- [x] **Options (modifier groups)** with required / min / max
- [x] Kits
- [x] **Recipes** (one model shared with Kitchen): versions, approval, yield, loss %, alternatives
- [ ] Price levels / discounts
- [x] Label printing (fixed label size)

## Module 5 — Inventory, warehouses & access
- [x] Warehouses per branch (kind: store / kitchen / bar / central / transit), bins
- [x] User ↔ warehouse access with defaults (`iam_user_warehouse`); zone source warehouses per branch
- [x] **Stock ledger + balances** (`StockService`, the only writer); movement types enum
- [x] **ConsumptionResolver** (options, kit, recipe, variant, substitutions), used later by POS, invoices and kitchen
- [x] Lots and serials (allocation, reversal returns the same lots and serials)
- [x] Stock receipt / opening stock (with lots and serials)
- [x] **Transfers:** draft → sent (in transit) → received, with variants, lots, serials and differences
- [x] Adjustments / losses / write-offs (reason, issuer, authorized by, witness)
- [x] Stock count: snapshot → count by bin → review → post
- [x] Stock rules (min / max / reorder, decimal) and alerts by event
- [x] Nightly consistency check (ledger = balances)
- [x] Availability API (for the POS warehouse picker, PRODUCTS-INVENTORY §3.7)

## Improvements over erp-saas
One source of truth instead of 3 drifting quantities; no silent clamp to 0; transfers with in-transit and lots; multiple taxes and barcodes; any variant attributes; decimal thresholds; one recipe model.

## Prints
\#28/#33 labels, #32 mapa de inventário, #34–40 stock list, receipt, transfer (dispatch + receipt), loss, count sheets, stock reports.

## Exit test
Create one product of each kind with variants, options, a kit and a recipe. Receive stock with lots into two warehouses in two branches. Transfer with in-transit. Count with differences. The ledger and balances match. A user of branch A can't see branch B's warehouses.
**Result 2026-11-27: passed (9/9)** with `tools/exit-tests/phase1.mjs` against the live Hub on MySQL: branches Maputo Centro and Beira; yogurt lots received in both; transfer TR (5 units, lot IOG-A1) left Maputo, stayed in transit, arrived in Beira; count in Beira found 1 missing and posted; the stock check (`GET /inventory/stock-check`) found no differences; Joao, limited to the Maputo store, sees no Beira stock and gets "not found" for a Beira receipt print.
