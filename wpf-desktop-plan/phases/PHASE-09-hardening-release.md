# Phase 9 — Hardening & Release

**Goal:** ready for general release.
**Size:** M · 6–8 person-weeks.
**Before starting:** licence issuer decided (D20).

## Work
- [ ] **Auto-update from the Hub** (signed packages; clients update without internet)
- [ ] Licence tool / server + licence check in the Hub (grace period)
- [ ] Performance: 100k+ products, 1M+ sales lines, 10 tills, slow Wi-Fi, minimum-spec hardware (D16)
- [ ] **Offline till (moved from Phase 2 part 5):** local cache (products, prices, users + PIN hashes, managers, costs), sale queue with the till's own series, upload, offline sales review (shortages); the 20-offline-sales exit test. The server already saves a sale sent twice only once. Also the offline restaurant till from Phase 5.
- [ ] Long-offline till tests (24 h / 72 h limits), server crash / restore drills, "move server" drill
- [ ] Accessibility and UI review at 1280×800 / 1366×768 / 1920×1080, 100–150% scaling, touch-only
- [ ] Security review: PIN lockout, pairing brute force, certificate pinning, permissions enforced in the Hub
- [ ] Installer polish, setup sheet, user guide (PT / EN), admin guide (backup, restore, reset admin)
- [ ] Library licence check (QuestPDF terms, MariaDB GPL notice; D27)

## Exit test
A clean install on minimum-spec PCs runs a simulated busy day for 10 tills with no errors; an update rolls out from the Hub; restore from backup works.
