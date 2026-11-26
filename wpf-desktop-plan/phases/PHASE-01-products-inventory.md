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
- [ ] Part 2 — stock ledger + balances (StockService), moving average cost, lots/serials, receipts, adjustments
- [ ] Part 3 — transfers (in transit), stock counts
- [ ] Part 4 — variants, options, kits, recipes, ConsumptionResolver, availability API
- [ ] Part 5 — remaining screens and prints (labels, stock lists, transfer notes, count sheets)

## Module 4 — Products
- [ ] Product kinds: stock item, service, ingredient, kit, composite dish
- [ ] Product form (compact, tabbed, responsive): general, sales & tax (**tax group**), purchase, **units + conversions**, stock (track, negative, lot/serial, FEFO/FIFO/LIFO, expiry alert, warranty), barcodes (several), restaurant (zone, prep time), accounting accounts, dimensions
- [ ] Categories (tree, POS visibility, production zone, default tax and accounts); no accounting types mixed in
- [ ] **Variants with any attributes**, generated combinations
- [ ] **Options (modifier groups)** with required / min / max
- [ ] Kits
- [ ] **Recipes** (one model shared with Kitchen): versions, approval, yield, loss %, alternatives
- [ ] Price levels / discounts
- [ ] Label printing (fixed label size)

## Module 5 — Inventory, warehouses & access
- [ ] Warehouses per branch (kind: store / kitchen / bar / central / transit), bins
- [ ] User ↔ warehouse access with defaults (`iam_user_warehouse`); zone source warehouses per branch
- [ ] **Stock ledger + balances** (`StockService`, the only writer); movement types enum
- [ ] **ConsumptionResolver** (options, kit, recipe, variant, substitutions), used later by POS, invoices and kitchen
- [ ] Lots and serials (allocation, reversal returns the same lots and serials)
- [ ] Stock receipt / opening stock (with lots and serials)
- [ ] **Transfers:** draft → sent (in transit) → received, with variants, lots, serials and differences
- [ ] Adjustments / losses / write-offs (reason, issuer, authorized by, witness)
- [ ] Stock count: snapshot → count by bin → review → post
- [ ] Stock rules (min / max / reorder, decimal) and alerts by event
- [ ] Nightly consistency check (ledger = balances)
- [ ] Availability API (for the POS warehouse picker, PRODUCTS-INVENTORY §3.7)

## Improvements over erp-saas
One source of truth instead of 3 drifting quantities; no silent clamp to 0; transfers with in-transit and lots; multiple taxes and barcodes; any variant attributes; decimal thresholds; one recipe model.

## Prints
\#28/#33 labels, #32 mapa de inventário, #34–40 stock list, receipt, transfer (dispatch + receipt), loss, count sheets, stock reports.

## Exit test
Create one product of each kind with variants, options, a kit and a recipe. Receive stock with lots into two warehouses in two branches. Transfer with in-transit. Count with differences. The ledger and balances match. A user of branch A can't see branch B's warehouses.
