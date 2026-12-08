# Phase 10 — Cloud sync

**Goal:** LAN Hubs sync with a Cloud Hub, for multi-site companies, remote access and off-site backup (PLAN §3.8).
**Size:** L · 10–14 person-weeks.
**Before starting:** remote branches decision (decision 13, D11); detailed sync design.

## Work
- [ ] Cloud Hub (same `ErpPos.Platform.Hub`, multi-company), HTTPS, site pairing
- [ ] Change log (outbox) in the LAN Hub; ordered cursor with a **safe high-water mark**; periodic checksum reconcile (old audit B3)
- [ ] Conflict rules: posted documents and stock movements are append-only; master data edited at two sites → field rules + review screen
- [ ] Per-site numbering prefixes (e.g. `S1-POS1-…`) if needed
- [ ] Company-wide jobs (closing, consolidated reports) on the Cloud Hub
- [ ] Remote PCs / laptops over the internet
- [ ] Off-site backup

## Exit test
2 shops (LAN Hubs) + cloud: both trade offline from each other for a day, then sync with no lost rows; consolidated reports match the sum of the sites.
