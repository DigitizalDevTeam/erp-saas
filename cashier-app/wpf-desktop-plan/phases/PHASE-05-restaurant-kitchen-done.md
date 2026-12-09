# Phase 5 — Restaurant POS & Kitchen

**Status:** done 2026-12-01 (the offline restaurant till moved to Phase 9). The restaurant POS follows the erp-saas layout: controls on top, the order on the left, products on the right.

**Goal:** a restaurant runs tables, sends to production with live kitchen/bar screens and tickets, and manages kitchen production and cost.
**Specs:** PLAN §3.2a, [PRODUCTS-INVENTORY](../specs/PRODUCTS-INVENTORY.md) §1.5/§3.7, [LOGIN-POS-SECURITY](../specs/LOGIN-POS-SECURITY.md). **Size:** L · 12–16 person-weeks.

## Module 11 — Restaurant POS
Progress (2026-11-27/28): server (`f40ff63`) and desktop screens (`c5977a1`) for tables, send to production, kitchen screen, table actions, pre-bill and pay. Open items are marked below.
- [x] Areas, tables, **floor layout designer**, table status live on all tills — *designer (2026-11-29): POS setup → Floor layout, drag on a 40 px grid, size and round / square; the restaurant floor draws the plan once every table of the area is placed*
- [x] Order types: dine-in, takeaway, delivery, kiosk
- [x] Waiter PIN login on shared terminals, switch user, tables owned by the waiter — *login / switch user from Phase 0; another waiter needs `pos.table.others` or a manager approval to send to or pay a table (waiters: with approval; cashiers, managers: yes)*
- [x] Order: open / transfer / merge / split, item transfer, prep-time modal — *move, join, split lines / part of a line, split equally into N checks, transfer items; minutes-until-ready asked before Send to production (2026-12-01)*
- [x] **Send to production** (new lines only, batch shortage check, zone routing) → **kitchen / bar tickets** (80 mm, zone printer per branch)
- [x] **Production screen** (full screen, live, zones, timers, In preparation / Ready, ingredient substitute, sound) — *own window per zone, timers, In preparation / Ready, sound on new lines; ingredient substitute (missing ingredient back to stock, substitute taken, the dish cost follows, "→ substitute" note for the waiter; a later void returns exactly what was taken)*
- [x] Line states: pending → in preparation → ready → served / cancelled
- [x] **Void sent line / delete sent line / cancel order** with the permission matrix + approval; void ticket to the kitchen — *80 mm void ticket printed on the kitchen-ticket printer after a void*
- [x] Pre-payment bill (VAD) and payment (same modal and series as retail)
- [x] Warehouse picker per line (only on shortage)
- [~] Offline restaurant till: quick sale + local kitchen ticket — *moved to Phase 9 with the retail offline till (shops run a LAN server)*
- [x] **Not ported:** hotel "charge to room" (D6)

## Module 12 — Kitchen
- [x] Kitchen recipes (shared recipe model; costing; approval) — the Inventory recipe model (draft → approved, loss %, yield)
- [x] Production plans (**manual expected guests** instead of hotel occupancy) → production orders (start, requisition, validate, complete, lot usage) — Production page; start takes the ingredients (611), complete puts the batch in stock at exactly their cost, lot = order number; cancel gives them back; #72 sheet; report with yield and unit cost
- [x] Requisitions, kitchen stock / prepared batches (FEFO), losses — transfers to the kitchen store, batches as lots with use-by dates, losses through stock adjustments
- [x] Buffet events, daily specials, cost control & alerts, kitchen reports — *buffets: plan per cover, prepare through production orders, close with used / leftover / waste (series BUF); daily specials: per week and on the spot, own product shown on the POS only on its date; cost control: food cost per dish vs net price, bands 28/32/36/41, alerts; restaurant reports: by category / product / waiter, cancellations, discounts, best selling, gross profit, cash discrepancies*
- [x] Unit conversions (shared UoM model)

## Improvements over erp-saas
SignalR instead of 60-second reloads; the picker only opens on a shortage and is per line; one recipe model; configurable void/delete permissions with a recorded approver.

## Prints
\#24 VAD bill (80 mm), #93 kitchen/bar ticket + void ticket (80 mm), #71 kitchen reports (A4), #72 production order sheet (A4).

## Exit test
3 waiters on 2 tablets + 1 till; send to the kitchen and bar → the screens update in under 1 s; a missing ingredient → substitute; void after preparation → loss + kitchen notified; split bill → pay; stock matches the recipe consumption.
