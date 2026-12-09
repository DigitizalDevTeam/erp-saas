# Spec — Login, Switch User, Manager Approval & POS Permissions

Feature reference: `erp-saas` (checked 2026-11-25). **Same features, new design.** This spec covers module 2 (Users, roles, permissions) and the sensitive actions of modules 10–11 (Retail and Restaurant POS). It's built in Phase 0 (login, users, approvals), with POS actions in Phases 2 and 5.

---

## 1. How it works in erp-saas today

### 1.1 Login
- Normal web login with **email + password** (`AuthenticatedSessionController`), optional 2FA (`TotpService`), and a public **registration** page (`RegisteredUserController`, SaaS sign-up).
- **Restaurant POS PIN mode:** a shared terminal shows a PIN pad (`pos.pin-entry`). `validateRestaurantPin` finds the user **by PIN value** (`users.pos_pin`, 4–8 digits, stored **as plain text**) and sets `pos_pin_user_id` in the session (`PosActorService::establishPinActor`). The acting user for all restaurant actions is this PIN user (`restaurantActor`).
- **Switch user:**
  - `pos-restaurant/switch-user` and `logout-pin`: the old behaviour cleared the PIN user and cart
  - now it's a **full logout** (session invalidated, back to the email login page)
  - `validateRestaurantPin` can also swap the PIN user directly
  - both log `ACTION_SWITCH_USER`

### 1.2 Sensitive POS actions
| Action | Rule in erp-saas |
|--------|------------------|
| **Void a sent line** (`pos-restaurant/void-line/{line}`) | Only lines **already sent to production**, not on a paid order, not already voided. **Reason required**, plus optional loss destination. **Managers / admins void directly** (`pos restaurant manager`, `manage pos`, company). **Cashier / waiter must type a manager / admin password or POS PIN** (`verifyManagerAdminOrPosPassword`: checks it against *any* active user with authority). Stock: before preparation it goes back to stock; after, it's a loss. |
| **Delete sent lines** (`pos-restaurant/delete-lines`) | **Only Admin / Company admin** (`manage pos` or company type). No PIN path. Unsent lines can be removed freely. |
| **Cancel order** (`pos/cancel-order`) | **Manager password required** (`requireManagerPassword`); refused if the order has payments; sent lines restored or written off. |
| **Negative stock sale** | Manager on the terminal, or manager password / PIN (`NegativeStockAuthorizationService`), recorded on the line |
| Audit | `PosAuditLog` actions: open/close/reopen table, send order, transfer items, cancel order, discount, cash drop, cash in, cash out expense, close shift, refund, void line, delete line, negative stock sale, switch user |
| Roles | `PosRestaurantRoleService`: **Cashier, Waiter, Manager, Bar, Kitchen**, each with a permission set |

---

## 2. Problems found (fix, don't copy)

| # | Problem |
|---|---------|
| S1 | **POS PINs stored in plain text** and the user is **found by PIN**, so two users can't safely share a PIN, and anyone with database access sees every PIN |
| S2 | Manager approval accepts the password or PIN of **any** user with authority, and returns only true/false. **Who approved isn't clearly recorded** with the action. |
| S3 | Rules are **hard-coded** (`type === 'company'`, `can('manage pos')`). "Delete sent lines = admin only" can't be changed per business. |
| S4 | Two different "switch user" paths (PIN swap vs full logout to the email page); the cart/order handling differs |
| S5 | Email + password login on a shop terminal is slow. Public sign-up exists in a single-company install. |
| S6 | No lockout for repeated wrong PINs; no idle auto-lock |

---

## 3. New design

### 3.1 Login screen (whole app: POS, back office, production screen)

```
┌──────────────────────────── ERP · SHOP-MAIN · Branch: Maputo Centro ─────────────────────────┐
│  Who is working?                                                     [Search user…]          │
│                                                                                              │
│   ┌──────┐  ┌──────┐  ┌──────┐  ┌──────┐  ┌──────┐  ┌──────┐                               │
│   │  AM  │  │  JS  │  │  RM  │  │  CK  │  │  BT  │  │  ⚙   │                               │
│   │Admin │  │João  │  │Rosa  │  │Carla │  │Bruno │  │      │                               │
│   │Admin │  │Waiter│  │Cashier│ │Kitchen│ │Bar   │  │      │                               │
│   └──────┘  └──────┘  └──────┘  └──────┘  └──────┘  └──────┘                               │
│                                                                                              │
│   (tap a user → PIN pad)        ● ● ● ●        [1][2][3] [4][5][6] [7][8][9] [⌫][0][✓]      │
│                                                              Forgot PIN? (admin only)        │
└──────────────────────────────────────────────────────────────────────────────────────────────┘
```

- Shows **all active users** who may use **this terminal's branch**, as tiles: photo or initials, name, role. Optional per user: *hide from login screen*. A search box appears with many users. Most recently used users come first.
- **Tap user → enter PIN → logged in.** No email, no password typing.
- **No sign-up anywhere.** Users are created **only by an admin** in Users & Roles.
- **First admin** is created **during first-run setup** (PLAN §2.3 step 4): name, PIN (twice), and a **recovery key** (§3.3).
- **Compact and responsive:** tiles wrap; on narrow screens it's a list plus a full-width PIN pad; works with touch, mouse or keyboard (type the digits).
- **PIN security:**
  - 4–6 digits, stored as a **salted hash** (BCrypt or Argon2), never plain text (S1)
  - PINs don't need to be unique, because the user is picked first
  - trivial PINs (0000, 1234) are refused
  - **lockout:** after 5 wrong attempts the tile locks for 1 minute, longer on repeats; it's logged and the admin can unlock
- **Offline till:** the user list and PIN hashes come from the POS cache (PLAN §3.3).
- Optional **TOTP 2FA** for admin back-office login (setting).

### 3.2 Switch user and auto-lock (S4, S6)
- A **"Switch user"** button is always visible in the top bar (POS and back office).
- It returns to the user tiles **without closing the app or losing work**:
  - **Restaurant:** open tables/orders stay with their waiter. The next user sees their own tables (managers see all).
  - **Retail:** the current cart is **parked** under its user and comes back when that user logs in again. A setting can pass an open cart to the next user.
  - Back office: unsaved forms stay open with a "changes not saved" marker.
- **Auto-lock after idle time:** a per-terminal setting, e.g. POS 2 min, back office 15 min. It locks back to the tiles.
- **Cash shift:** the shift belongs to the **till + cashier**. Another user selling on the same till either joins the open shift (setting) or must open their own. Each sale records its user.
- Every switch is logged (`switch_user`, terminal, from, to).

### 3.3 Forgot PIN / reset admin
| Who | How |
|-----|-----|
| **Normal user** | An admin or manager (with permission *reset user PIN*) sets a **temporary PIN** in Users. The user must change it at the next login. |
| **Admin, another admin exists** | The other admin resets it as above. |
| **Only admin forgot the PIN** | **"Forgot PIN?"** on the admin tile → enter the **Recovery Key** (24 characters, created at install, shown once, printed on the setup sheet and saved to a file the admin keeps) → set a new PIN. A new recovery key is issued. |
| **Recovery key lost too** | On the **server PC only**, a Windows administrator runs **"ERP Server → Reset admin"** (Start-menu tool, needs Windows admin rights / UAC). It creates a one-time reset code, valid 15 minutes, to set a new admin PIN. Logged, and shown to all admins at their next login. |

There are no reset emails (the app works without internet).

### 3.4 Manager approval (one dialog for every sensitive action) (S2)

```
┌──── Manager approval needed ─────────────────────┐
│  Void "Grilled chicken ×1" on Table 5            │
│  Reason:  [Customer changed mind ▼] [________]   │
│  Approved by:  [Rosa M. (Manager) ▼]             │
│  PIN:  ● ● ● ●                                   │
│                       [Cancel]  [Approve]        │
└──────────────────────────────────────────────────┘
```

- The approver is **chosen** from users who hold that action's permission, then enters **their own PIN**.
- The approval record holds: action, target (order/line), reason, requested by, **approved by**, terminal, time, offline flag. It's linked to the audit log entry.
- If the current user already has the "without approval" permission, no dialog is shown. A per-action setting **"always ask for PIN, even for managers"** covers cancel order, as erp-saas requires a password there.
- **Offline:** works with cached manager PIN hashes, and is flagged in the offline review.

### 3.5 POS permissions (configurable per role, defaults below) (S3)

Each sensitive action has **two permissions**: *may request* and *may do without approval*. An admin edits them in Roles; there are no hard-coded user types.

| Action | Cashier | Waiter | Manager | Admin | Notes |
|--------|:------:|:------:|:-------:|:-----:|-------|
| Remove an **unsent** line | ✓ | ✓ | ✓ | ✓ | free (not in production yet) |
| **Void a sent line** (reason required) | approval | approval | ✓ | ✓ | before preparation → stock back; in preparation / ready → loss (waste) with destination; kitchen gets a live "VOID" + void ticket |
| **Delete a sent line** (no trace on the order, admin clean-up) | ✗ | ✗ | approval* | ✓ | *default as erp-saas: admin only; can be opened to managers with PIN |
| Cancel whole order (no payments) | approval | approval | ✓ + PIN* | ✓ | *"always ask PIN" on by default |
| Discount above limit / price override | approval | approval | ✓ | ✓ | limit % per role |
| Change document type (internal consumption / credit sale) | approval | ✗ | ✓ | ✓ | |
| Credit sale above customer limit | ✗ | ✗ | approval | ✓ | |
| Negative stock sale | approval | approval | ✓ | ✓ | lots/serials never |
| Refund / return | approval | ✗ | ✓ | ✓ | |
| Reopen closed table / paid order | ✗ | ✗ | ✓ | ✓ | |
| Transfer / merge / split tables and items | ✓ | ✓ | ✓ | ✓ | logged |
| Cash in / cash drop / cash out expense | ✓ | ✗ | ✓ | ✓ | |
| Open drawer without sale | approval | ✗ | ✓ | ✓ | |
| Close shift, print Z report | ✓ (own) | ✗ | ✓ | ✓ | |
| Reprint receipt | ✓ | ✓ | ✓ | ✓ | marked "Copy / 2ª via" |
| Production screen (kitchen / bar) | ✗ | ✗ | ✓ | ✓ | Kitchen / Bar roles: their zone only |

Roles seeded: **Admin, Manager, Cashier, Waiter, Kitchen, Bar** (as erp-saas), plus back-office roles (Accountant, Store keeper, HR) from the permission catalogue. Permissions are per user role **and** limited to the user's branches/warehouses (PRODUCTS-INVENTORY §3.6).

### 3.6 Schema (prefix `iam_`)
```
iam_user                id, display_name, initials, photo_file_id NULL, pin_hash, pin_changed_at,
                        must_change_pin, show_on_login, active, language, failed_attempts, locked_until,
                        totp_secret NULL (admin option), last_login_at
iam_role                id, code, name, is_system
iam_permission          code, module, name, description, is_sensitive
iam_role_permission     role_id, permission_code, mode (allow|allow_without_approval)
iam_user_role           user_id, role_id
iam_user_branch / iam_user_warehouse   (see PRODUCTS-INVENTORY §3.6)
iam_recovery_key        id, key_hash, created_at, used_at NULL                 -- admin recovery
iam_approval            id, action_code, target_type, target_id, reason_code, reason_text,
                        requested_by, approved_by, terminal_id, offline, created_at
iam_audit               id, action_code, user_id, terminal_id, target_type, target_id, data_json,
                        approval_id NULL, created_at                         -- replaces PosAuditLog, all modules
iam_terminal            id, device_id, name, branch_id, kind (pos|back_office|production), auto_lock_minutes
```

---

## 4. Prints
Void ticket to the kitchen/bar printer (#93 variant), shift X/Z report (#25). Approval and audit reports go in the POS reports (Phase 8).

## 5. Open questions
1. PIN length: 4–6 digits (recommended), or allow 8 as erp-saas does?
2. Should the back office also use PIN only, or PIN + password for Admin/Accountant?
3. Shift on a shared till: one shift per till (users join) or one per cashier?
