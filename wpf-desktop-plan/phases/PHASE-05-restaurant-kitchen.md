# Phase 5 — Restaurant POS & Kitchen

**Goal:** a restaurant runs tables, sends to production with live kitchen/bar screens and tickets, and manages kitchen production and cost.
**Specs:** PLAN §3.2a, [PRODUCTS-INVENTORY](../specs/PRODUCTS-INVENTORY.md) §1.5/§3.7, [LOGIN-POS-SECURITY](../specs/LOGIN-POS-SECURITY.md). **Size:** L · 12–16 person-weeks.

## Module 11 — Restaurant POS
Progress (2026-11-27/28): server (`f40ff63`) and desktop screens (`c5977a1`) for tables, send to production, kitchen screen, table actions, pre-bill and pay. Open items are marked below.
- [ ] Areas, tables, **floor layout designer**, table status live on all tills — *done: areas, tables, live status; open: layout designer*
- [ ] Order types: dine-in, takeaway, delivery, kiosk — *done: dine-in, takeaway, delivery; open: kiosk*
- [ ] Waiter PIN login on shared terminals, switch user, tables owned by the waiter
- [ ] Order: open / transfer / merge / split, item transfer, prep-time modal — *done: move, join, split lines / part of a line; open: prep-time modal*
- [x] **Send to production** (new lines only, batch shortage check, zone routing) → **kitchen / bar tickets** (80 mm, zone printer per branch)
- [ ] **Production screen** (full screen, live, zones, timers, In preparation / Ready, ingredient substitute, sound) — *done: own window per zone, timers, In preparation / Ready; open: ingredient substitute, sound*
- [x] Line states: pending → in preparation → ready → served / cancelled
- [ ] **Void sent line / delete sent line / cancel order** with the permission matrix + approval; void ticket to the kitchen — *done: void before / after preparation with approval, cancel order; open: void ticket print*
- [x] Pre-payment bill (VAD) and payment (same modal and series as retail)
- [x] Warehouse picker per line (only on shortage)
- [ ] Offline restaurant till: quick sale + local kitchen ticket
- [x] **Not ported:** hotel "charge to room" (D6)

## Module 12 — Kitchen
- [ ] Kitchen recipes (shared recipe model; costing; approval)
- [ ] Production plans (**manual expected guests** instead of hotel occupancy) → production orders (start, requisition, validate, complete, lot usage)
- [ ] Requisitions, kitchen stock / prepared batches (FEFO), losses
- [ ] Buffet events, daily specials, cost control & alerts, kitchen reports
- [ ] Unit conversions (shared UoM model)

## Improvements over erp-saas
SignalR instead of 60-second reloads; the picker only opens on a shortage and is per line; one recipe model; configurable void/delete permissions with a recorded approver.

## Prints
\#24 VAD bill (80 mm), #93 kitchen/bar ticket + void ticket (80 mm), #71 kitchen reports (A4), #72 production order sheet (A4).

## Exit test
3 waiters on 2 tablets + 1 till; send to the kitchen and bar → the screens update in under 1 s; a missing ingredient → substitute; void after preparation → loss + kitchen notified; split bill → pay; stock matches the recipe consumption.
