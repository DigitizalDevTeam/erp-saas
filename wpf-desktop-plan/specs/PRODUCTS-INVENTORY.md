# Spec — Products, Stock, Warehouses & Branches

Feature reference: `erp-saas` (checked 2026-11-25). **Same features, new design.** This spec covers modules 4 (Products), 5 (Inventory) and the branch/warehouse part of module 1. Phases 0–1, with deduction rules used in Phases 2, 3 and 5.

---

## 1. How it works in erp-saas today

### 1.1 Product form (`productservice/create.blade.php`, `ProductService` model)

| Section | Fields in erp-saas |
|---------|--------------------|
| **Type** | `product`, `service`, `kit`, `ingredient` (radio) |
| Basic | name, SKU (auto-generate option), description (with an "AI generate" button), category, unit, image (`pro_image`) |
| Prices | sale price, purchase price, **price includes VAT?** (`sale_price_type` inclusive/exclusive), tax (`tax_id`, one), discount type (`price_level_id` → `PriceLevel` name/type/value) |
| Accounts | income account (`sale_chartaccount_id`), expense account (`expense_chartaccount_id`) |
| Stock | affects stock (`affect_stock`), allow negative stock, low / max stock alert (`low_stock_threshold`, `max_stock_threshold`, **integers**), shelf no., row no. |
| Batch / lot | enable batch tracking, consumption method (**FEFO** default / FIFO / LIFO), expiry alert (days before) |
| Serial | track serial / MAC (`identifier_tracking`), type: `serial`, `mac`, `both`; warranty (days) |
| Variants | "This product has variants": two free columns (labels e.g. Size / Color), each variant row has size, color, SKU, sale price, purchase price |
| Options | "This product has options": option rows = **another product** (`option_product_id`), group (e.g. Doneness, Ice), required/optional, quantity, unit |
| Kit | kit components: component product + qty per kit |
| Recipe (BOM) | `product-recipes` partial: ingredient product, quantity, unit, loss %, alternatives; versions linked to kitchen recipes (`kitchen_recipe_id`, `version`) |
| POS / restaurant | show on POS, print destination (kitchen / bar / both / default by zone), POS printer, preparation time (min) |
| Size of one unit | length, width, height (cm), area m², volume m³, volumetric divisor, volumetric weight (used by transport) |

Related masters:
- **categories** (`ProductServiceCategory`): name, **type** (`product & service`, `income`, `expense`, `asset`, `liability`, `equity`), parent, print zone, show on POS
- **units** (`ProductServiceUnit`): name, dimension mode, length unit, volumetric divisor
- **unit conversions** (`KitchenUnitConversion`: from, to, factor, optional product; chained bag → kg → g)
- **price levels**
- **per-warehouse alert overrides** (`ProductWarehouseStockAlert`)

### 1.2 Product kinds and how stock moves for each

| Kind | Behaviour in erp-saas |
|------|----------------------|
| **Product** | Stock item; quantity per warehouse (and per variant) |
| **Service** | No stock |
| **Ingredient** | Stock item used in recipes; not sold directly; can be substituted by alternatives at cooking time |
| **Kit** | Selling it deducts the **components** (`PosKitDeductionService`), not the kit |
| **Composite dish** (product with `affect_stock = false` + recipe) | Only the **recipe ingredients** are deducted (`PosRecipeDeductionService`) |
| **Prepared product** (has an approved kitchen recipe + production batches) | Selling it consumes **prepared batches FEFO**; raw ingredients are not deducted again (`KitchenPosSaleService`) |
| **Product with options** | Parent price + Σ option price × qty. **Stock moves on the selected option products only** (and their recipes), not on the parent (`ProductOptionService`, 1,033 lines) |
| **Product with variants** | Stock per variant row in `warehouse_products.product_variant_id`; a variant can have its own recipe |
| **Batch-tracked** | Lots (`ProductExpiryLot`: batch no., mfg/expiry date, qty in/remaining, source purchase) consumed FEFO/FIFO/LIFO (`BatchLotDeductionService`) |
| **Serial / MAC tracked** | One row per unit (`ProductIdentifier`: value, status, warehouse, purchase, POS sale, customer, sold at, warranty end). Assigned at payment / invoice |

### 1.3 Stock storage and movements

Stock is stored in **three places**:
1. `product_services.quantity`: company total (`Utility::total_quantity`, only for type `product`)
2. `warehouse_products.quantity`: per warehouse + variant, plus row/shelf (`Utility::warehouse_quantity`)
3. `product_expiry_lots.quantity_remaining`: per lot

The history is `stock_reports`: product, quantity, `type` string, `type_id`, description, warehouse loss ID. It has **no warehouse, no variant, no lot and no cost.**

| Stock in | Stock out |
|----------|-----------|
| Stock introduction (opening / receiving, with lot data) | POS sale (retail: at payment) |
| Purchase **delivery note** (`PurchaseDeliveryService`, the only stock-in for delivery-driven purchases/bills) | Restaurant line: **at "send to production"** (`PosLineStockDeductionService`, `stock_deducted_at`) |
| Legacy purchase/bill (stock at create) | Sales invoice (`InvoiceSaleDeductionService`, warehouse on invoice) |
| Manual add | Warehouse loss / write-off (unit cost, reason, issuer, authorized by, witness, delivery note) |
| Transfer in | Transfer out |
| POS void / line removal (`PosLineStockRestoreService`) | Kitchen production (ingredients), kitchen loss, internal consumption |
| Invoice / bill void (`StockRestoreService`) | Stock audit difference |

The **deduction ladder** for one sale line: options → parent BOM → kit → variant recipe → FEFO lots → recipe/simple product. It is repeated in POS store, send-to-production, the invoice service and the two restore services.

**Negative stock:**
- A product can allow negative stock.
- Otherwise a manager can authorize one sale line (`NegativeStockAuthorizationService`: manager on the terminal, or manager password/PIN; recorded on the line).
- Lot- and serial-tracked items can never go negative.

**Stock audit (count):** warehouse, period, lines with system qty, physical qty, difference, row/shelf. **Stock alerts:** low/max per product or per warehouse, daily job + check after each change.

### 1.4 Branches and warehouses

- **Branch:** name, address, **timezone**, active, **POS type** (`retail` / `restaurant`), **default warehouse**.
- **Warehouse:** name, **branch** (nullable = shared), address, city, zip; documents (`WarehouseDocument`).
- **User access:**
  - a single `pos_branch_id` plus a `branches` pivot
  - users with `manage pos` see all branches **when they have no pivot rows**
  - restaurant mode only lists restaurant branches (`filterBranchIdsForPosAccess`, `canAccessBranchForPos`)
- **POS:** the sale's warehouse comes from the request, else the branch default warehouse, else the first warehouse. Restaurant lines carry their own `warehouse_id`.
- **Transfers:** one row per product (`from_warehouse`, `to_warehouse`, product, qty, date, `transfer_batch_id`), applied immediately.
- **User ↔ warehouse:** users have **assigned warehouses** (`User::warehouses()` pivot, `assignedWarehouseIds`) and a **default warehouse** (`users.warehouse_id`, `defaultWarehouseId`). If there are no pivot rows, the default is the only one. Company users see all. On a shared restaurant terminal the acting user is the **PIN-logged waiter** (`PosActorService::restaurantActor`).

### 1.5 Restaurant POS: warehouse picker when stock is missing

Files: `pos/index-restaurant.blade.php` (`posPromptWarehouseThenAdd`), `pos/partials/warehouse-picker-modal`, `PosController::restaurantWarehousesForProduct`, `PosWarehouseAvailabilityService::maxSellableQty`.

1. When the waiter taps a product (with chosen variant and options), the POS calls `pos/restaurant/warehouses-for-product` with branch, product, variant, selected options, **quantity 1** and the current warehouse.
2. The server lists the warehouses **of that branch** that the acting user may use (`limitWarehousesToPosActor`). For each, `maxSellableQty` works out how many can be sold, from the product/variant stock, the selected options that affect stock, and the **recipe ingredients** (the lowest ingredient limits the dish). Each warehouse is marked `sufficient` (≥ 1) or not.
3. **Recommended warehouse:** the user's **default** warehouse if it has enough, else the **current** one if it has enough, else the **first with enough** (alphabetical).
4. The **modal** lists the warehouses as radio buttons. Those without stock are disabled ("— Out of stock"), and the recommended one is pre-selected. Hints: "Choose a warehouse with enough stock" / "No allocated warehouse has enough stock for this item" / "No warehouse is allocated for this user".
5. If **no** warehouse has enough, a **Manager authorization** button opens the negative-stock authorization. After approval, all warehouses can be picked.
6. **Confirm:** the picked warehouse becomes the restaurant's **selected warehouse** (dropdown changed) and the line is added with that warehouse (`warehouseOverride`).

---

## 2. Problems found in erp-saas (fix, don't copy)

| # | Problem | Evidence |
|---|---------|----------|
| P1 | Stock kept in **3 places** that drift apart | Repair commands exist: `CleanupOrphanWarehouseStock`, `BackfillTransferStockReports` |
| P2 | Movement history has **no warehouse, variant, lot or cost**; `type` is free text (`'pos'`, `'quantity sold in pos'`, `'manually'`, `' '`…); returns are stored as negative quantities | `stock_reports`, `Utility::addProductStock` |
| P3 | When negative stock isn't allowed, the quantity is **silently clamped to 0** (`max(0, qty − sold)`): stock disappears without a trace | `Utility::warehouse_quantity` |
| P4 | Transfers: **no variant or lot**, no approval, no in-transit; the source row is **deleted** when it reaches ≤ 0 | `Utility::warehouse_transfer_qty` |
| P5 | Voids restore warehouse and total quantity but **not lot quantities** | `PosLineStockRestoreService`, `StockRestoreService` |
| P6 | The deduction ladder is **duplicated in 5 places**, so rules differ by path | POS store, send-to-production, invoice service, 2 restore services |
| P7 | Two deduction timings (restaurant at send, retail at payment) controlled by a hidden flag | `stock_deducted_at` |
| P8 | Only **one tax** per product (`tax_id` string, `taxes()` hasOne) | `ProductService` |
| P9 | Alert thresholds are **integers** while quantities are decimal (kg, litres) | migrations |
| P10 | Categories mix product categories with **accounting types** (asset, liability, equity) | `ProductServiceCategory::$catTypes` |
| P11 | Variants limited to **two fixed attributes** (size, color) | `ProductVariant` |
| P12 | Units: product unit and kitchen conversions are separate; no purchase unit vs sale unit | `ProductServiceUnit`, `KitchenUnitConversion` |
| P13 | Shelf/row stored on both product and warehouse row | `product_services`, `warehouse_products` |
| P14 | Branch access is confusing: no pivot rows = all branches; single `pos_branch_id` + pivot | `User::filterBranchIdsForPosAccess` |
| P15 | Misleading names and bugs, e.g. `warehouse_id($warehouse_name)` takes an ID; `where('product_id', $request->warehouse_id)` | `warehouse.php`, `PosController` ~3269 |
| P16 | Product recipes and kitchen recipes are two linked structures (`kitchen_recipe_id`, `version`) | `ProductRecipe` |
| P17 | The warehouse picker opens on **every** restaurant add-to-cart, even when the current warehouse has plenty: one extra tap and a server call per item | `posRestaurantRunAddToCartAjax` always calls `posPromptWarehouseThenAdd` |
| P18 | Availability is checked for **quantity 1 only**, ignoring what is already in the cart, and is **rounded down to whole units** (`(int) floor`), so 0.5 kg of an ingredient counts as 0 | `restaurantWarehousesForProduct` (`quantity: 1`), `maxSellableQty(): int` |
| P19 | Picking a warehouse for one item **switches the whole order's warehouse**, so later items silently come from it | `posSetRestaurantWarehouseDropdown` |
| P20 | The modal shows only "sufficient / out of stock", not **how much** is available or **which ingredient** is missing | warehouse-picker-modal |
| P21 | Warehouse access exists twice (user ↔ branch and user ↔ warehouse) with different fallbacks | `User::branches`, `User::warehouses`, `users.warehouse_id`, `pos_branch_id` |

---

## 3. New design

### 3.1 Principles
1. **The stock ledger is the truth.** Every change is a movement row. Balances are a maintained summary, updated **only** by `StockService` in the same transaction.
2. **One consumption resolver:** a sale/production line becomes a list of stock consumptions (options, BOM, kit, variant, prepared batches, substitutions). It's used by POS, invoices, production and voids, so every path follows the same rules (fixes P6).
3. **Reversal, not restore:** voids and returns post reversal movements that point at the original. They put back the **same lots and serials** (fixes P5).
4. **Never silent:** if stock is short, the action is blocked with a clear message, or allowed (product setting or manager grant) and recorded as negative (fixes P3).
5. **Quantities are decimals everywhere**, with units and conversions in one UoM model.

### 3.2 Product form (new screen, compact and responsive)

Tabs/sections. The narrow layout stacks them as one column with section headers.

| Section | Fields |
|---------|--------|
| **General** | Kind (stock item, service, ingredient, kit, composite / dish), name, code/SKU (auto), category, brand (new, optional), description, image(s), active |
| **Sales & tax** | Sale price, price includes tax, **tax group (multiple taxes)**, discount / price level, show on POS, POS button colour (new, optional) |
| **Purchase** | Cost / last purchase price, preferred supplier (new, optional), purchase unit |
| **Units** | Base (stock) unit, sale unit, purchase unit, conversions (product-specific or global) |
| **Stock** | Track stock, allow negative, tracking: none / lot / serial; lot consumption FEFO / FIFO / LIFO; expiry alert days; serial kind (serial / MAC / both); warranty days |
| **Stock rules per warehouse** | Min, max, reorder qty (decimal), default bin/location |
| **Barcodes** | **Several barcodes** per product / variant / unit (e.g. box barcode = 12 units) |
| **Variants** | **Any attributes** (size, colour, flavour…) → generated combinations, each with SKU, barcode, price/cost override, active |
| **Options** (modifiers) | Option **groups** (name, required, min/max choices) → option items (product + qty + unit + price override) |
| **Kit** | Components (product/variant, qty, unit) |
| **Recipe** | One recipe model (shared with Kitchen): version, status (draft/approved), yield, lines (ingredient, qty, unit, loss %), alternatives per line |
| **Restaurant** | Production zone (kitchen / bar / both / by category), preparation time, source warehouse per zone (§3.5) |
| **Accounting** | Income, expense/COGS and inventory accounts. These default from the category, then from the **business mapping** (Accounting spec). |
| **Dimensions** | L×W×H + unit, weight, volume, area, volumetric divisor/weight (transport) |

### 3.3 Schema (module prefix `inv_`)

```
inv_category            id, parent_id, name, code, show_on_pos, production_zone, default_tax_group_id,
                        income_account_id, cogs_account_id, inventory_account_id, sort, active
inv_unit                id, name, symbol, kind (count|weight|volume|length|area|time), decimals
inv_unit_conversion     id, product_id NULL, from_unit_id, to_unit_id, factor            -- global or per product
inv_product             id, kind, code, name, description, category_id, brand_id NULL,
                        base_unit_id, sale_unit_id, purchase_unit_id,
                        sale_price, price_includes_tax, tax_group_id, price_level_id NULL, cost_price,
                        track_stock, allow_negative, tracking (none|lot|serial), lot_policy (fefo|fifo|lifo),
                        expiry_alert_days, serial_kind, warranty_days,
                        show_on_pos, production_zone, prep_minutes,
                        income_account_id NULL, cogs_account_id NULL, inventory_account_id NULL,
                        image_file_id NULL, active, + §3.1 PLAN columns
inv_product_dimension   product_id PK, length, width, height, dim_unit, weight, volume_m3, area_m2,
                        volumetric_divisor, volumetric_weight
inv_attribute           id, name                        -- Size, Colour, Flavour…
inv_attribute_value     id, attribute_id, value
inv_variant             id, product_id, code, sale_price NULL, cost_price NULL, active
inv_variant_value       variant_id, attribute_value_id
inv_barcode             id, product_id, variant_id NULL, unit_id, barcode UNIQUE, qty_per_unit
inv_option_group        id, product_id, name, required, min_choices, max_choices, sort
inv_option_item         id, group_id, option_product_id, option_variant_id NULL, qty, unit_id, price NULL, sort
inv_kit_component       id, kit_product_id, component_product_id, component_variant_id NULL, qty, unit_id
inv_recipe              id, product_id, variant_id NULL, version, status (draft|approved|retired),
                        yield_qty, yield_unit_id, approved_by, approved_at
inv_recipe_line         id, recipe_id, ingredient_product_id, qty, unit_id, loss_pct, sort
inv_recipe_alternative  id, recipe_line_id, alternative_product_id, qty, unit_id, sort

org_branch              id, code, name, address, timezone, is_retail, is_restaurant,
                        default_warehouse_id, active
inv_warehouse           id, branch_id NULL (NULL = central/company), code, name,
                        kind (store|kitchen|bar|central|transit), address, city, zip,
                        allow_sales, allow_negative (override), active
inv_bin                 id, warehouse_id, code (row/shelf), description           -- optional locations
inv_product_bin         product_id, warehouse_id, bin_id                           -- default location
inv_stock_rule          product_id, variant_id NULL, warehouse_id NULL, min_qty, max_qty, reorder_qty
iam_user_branch         user_id, branch_id, is_default                             -- explicit access
iam_user_warehouse      user_id, warehouse_id, is_default, can_sell, can_receive, can_transfer
inv_branch_zone_source  branch_id, production_zone (kitchen|bar), warehouse_id     -- §3.7 candidate 1

inv_lot                 id, product_id, variant_id NULL, lot_no, mfg_date, expiry_date,
                        supplier_id NULL, received_doc_type, received_doc_id
inv_serial              id, product_id, variant_id NULL, value, kind (serial|mac), status
                        (in_stock|reserved|sold|returned|scrapped), warehouse_id, lot_id NULL,
                        received_doc, sold_doc, customer_id NULL, warranty_end
inv_stock_movement      id, business_date, posted_at, warehouse_id, product_id, variant_id NULL,
                        lot_id NULL, serial_id NULL, qty (+in / −out, base unit), unit_cost, total_cost,
                        movement_type (enum, §3.4), source_type, source_id, source_line_id,
                        reversal_of_id NULL, negative_grant_id NULL, user_id, device_id, note
                        INDEX (product_id, warehouse_id, business_date), (source_type, source_id)
inv_stock_balance       warehouse_id, product_id, variant_id NULL, lot_id NULL → qty_on_hand,
                        avg_cost, last_movement_id, row_version        UNIQUE(...)
inv_negative_grant      id, source_line, product_id, warehouse_id, qty, authorized_by, method (direct|pin|password), at

-- stock documents (header + lines, each numbered by Document Series, PLAN §3.4)
inv_receipt             (stock introduction / opening / manual receipt)  lines: product, variant, qty, unit, cost, lot data, bin
inv_transfer            no, from_wh, to_wh, status (draft|sent|received|cancelled), sent_at/by, received_at/by
inv_transfer_line       product, variant, lot, serials, qty_sent, qty_received, unit
inv_adjustment          no, warehouse, kind (loss|write_off|correction|internal_use), reason, issuer,
                        authorized_by, witness, delivery_note_required, destination
inv_adjustment_line     product, variant, lot, qty, unit, unit_cost
inv_count               no, warehouse, scope (all|category|bin), period, status (open|counting|review|posted)
inv_count_line          product, variant, lot, bin, system_qty (snapshot), counted_qty, difference
```

### 3.4 Movement types (one enum, never free text)
`opening`, `receipt`, `purchase_receipt`, `purchase_return`, `sale`, `sale_return`, `pos_sale`, `pos_void`, `transfer_out`, `transfer_in`, `adjustment_in`, `adjustment_out`, `loss`, `internal_consumption`, `count_adjustment`, `production_consume`, `production_output`, `kitchen_loss`.

Each has a fixed sign, a required source document, and a **posting rule** to accounting (see the Accounting spec).

### 3.5 Flows (improved)

| Flow | New behaviour |
|------|---------------|
| **Sale line → stock** | `ConsumptionResolver(line)` returns consumptions: selected options (and their recipes), kit components, variant/product recipe (with substitutions), prepared batches, or the product itself. `StockService.Post(consumptions)` then allocates lots (FEFO/FIFO/LIFO) and serials and writes movements + balances in one transaction. **Same code for POS, invoice and production.** |
| **When stock moves** | An explicit **branch setting** instead of a hidden flag: retail = at payment; restaurant = at *send to production* (default) or at payment. |
| **Which warehouse** | Terminal → branch default warehouse. Restaurant: a **source warehouse per production zone** (kitchen items from the kitchen store, drinks from the bar store), with a per-product override. No "first warehouse" guess. |
| **Short stock** | Checked before saving: *allowed negative* (product or warehouse setting), *manager grant* (recorded), or *blocked* with "Only 2.5 kg left in Kitchen store". Lots and serials can't go negative. Offline POS: accepted and flagged (PLAN §3.3). |
| **Void / return** | Reversal movements of the exact original movements: same lots, serials back to `in_stock`, same cost. |
| **Transfer** | Draft → **Sent** (out of source, into *in transit*) → **Received** (into destination; quantity differences recorded). Lots and serials move with it. Optional one-step transfer for same-site warehouses. |
| **Purchase receipt** | Only goods-received (delivery note) moves stock. Lots/serials entered at receipt. Cost from the purchase line (feeds costing, AUDIT D7). |
| **Stock count** | Snapshot system qty at start → count (by bin, scanner-friendly) → review differences → post one adjustment document. |
| **Alerts** | Raised from balance vs stock rule, after each posting (event), not by a daily scan. A daily summary email is optional. |
| **Consistency check** | Nightly job: Σ movements = balance for every key. Any difference raises an alert (it should never happen; replaces the repair commands). |

### 3.6 Branch & warehouse access (fixes P14, P21)
- A user sees **only the branches assigned** in `iam_user_branch` (company admin sees all). No assignment = no branch access (no implicit "all").
- **Warehouse access** is one table, `iam_user_warehouse (user_id, warehouse_id, is_default, can_sell, can_receive, can_transfer)`. A user's warehouses must belong to their branches (or be central with permission). Exactly **one default per branch**. There's no separate `users.warehouse_id` fallback.
- A POS terminal is bound to **one branch** at pairing; the cashier must have access to it.
- Reports filter by branch and warehouse by default, according to access.
- On a shared restaurant terminal, access is checked for the **PIN-logged waiter**, as in erp-saas.

### 3.7 POS: which warehouse a line is sold from (picker, improved; fixes P17–P20)

Used by **restaurant and retail POS** (erp-saas only has it in restaurant).

**Candidate order for a line:**
1. The **source warehouse for the product's production zone** at this branch (kitchen store, bar store; §3.5), if set.
2. The **terminal / user default warehouse** for this branch.
3. The other warehouses of the branch that the user may sell from (`can_sell`), nearest first (sort order set per branch).

**Flow:**
1. The waiter taps a product (with variant and options). The POS asks the Hub `Availability(product, variant, options, qty = cart qty for this item + new qty, branch, user)`.
2. The Hub uses the **same ConsumptionResolver** as the real deduction (§3.5), so the check and the deduction can't disagree. It returns, per candidate warehouse: **sellable qty (decimal)**, `sufficient`, and the **limiting component** (e.g. "Mozzarella: 0.15 kg of 0.20 kg needed").
3. **If candidate 1 or 2 is sufficient → add the line straight away, no modal** (P17). The line shows a small warehouse tag only when it isn't the default.
4. **Otherwise → the warehouse picker** opens (compact, touch-friendly):
   - Every candidate warehouse with **available quantity** and status (✓ enough / ⚠ short + limiting ingredient). The best sufficient one is pre-selected (P20).
   - The choice applies **to this line only** (P19). A checkbox "Use this warehouse for the rest of this order" switches the order default.
   - If **none** is sufficient: **Manager authorization** (negative stock grant, recorded), **Request transfer** (new: creates a draft transfer from a warehouse that has stock to this branch's default, notifying the store keeper), or **Cancel**.
5. **Live:** SignalR stock changes refresh the cached availability, so the POS knows about shortages before the tap. Product tiles can show a "low / out" badge per default warehouse (new, optional).
6. **Offline till** (PLAN §3.3): no picker. The line is sold from the default warehouse using the cached snapshot and flagged if it goes short.

**Lines from several warehouses on one order** are allowed. Each line keeps its `source_warehouse_id`, and the stock movements are posted per line.

---

## 4. Prints (PRINT-DOCUMENTS.md)
\#28 / #33 labels and barcodes, #32 Mapa de inventário, #34–40 stock lists, receipt, transfer, loss, product reports and store check. New in the design: transfer **dispatch + receipt** notes, and count sheets by bin.

## 5. Open questions
1. Costing method (AUDIT D7): moving weighted average per warehouse (recommended) or keep cost price + FIFO lots?
2. Per-branch **prices** (different price per branch/price list)? erp-saas has price levels as discounts only.
3. Do any shops sell **weighed items** (scale barcodes with weight/price inside)?
4. Is the "AI generate description" button wanted? It needs the internet; otherwise drop it.
5. Should central warehouses (no branch) exist, or does every warehouse belong to a branch?
