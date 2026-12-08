// Phase 1 exit test against the live Hub (PHASE-01 "Exit test").
// Usage: node tools/exit-tests/phase1.mjs <path to dev.env with DEV_ID= and DEV_KEY= lines>.
// The device key is the PC's own (see DEV-LOGINS.md); delete the file after use. Local self-signed TLS only.
import { readFileSync } from 'node:fs';
import { dirname, join } from 'node:path';
import { fileURLToPath } from 'node:url';

process.env.NODE_TLS_REJECT_UNAUTHORIZED = '0';
const here = dirname(fileURLToPath(import.meta.url));
const env = Object.fromEntries(readFileSync(process.argv[2] ?? join(here, 'dev.env'), 'utf8').split(/\r?\n/).filter(l => l.includes('=')).map(l => [l.slice(0, l.indexOf('=')), l.slice(l.indexOf('=') + 1)]));
const B = 'https://127.0.0.1:5080';
const today = '2026-11-27';
const results = [];
const check = (name, ok, detail = '') => { results.push({ name, ok }); console.log(`${ok ? 'PASS' : 'FAIL'}  ${name}${detail ? '  — ' + detail : ''}`); };

let token = null;
async function call(method, path, body) {
  const headers = { 'X-Device-Id': env.DEV_ID, 'X-Device-Key': env.DEV_KEY, 'Accept-Language': 'en' };
  if (token) headers.Authorization = `Bearer ${token}`;
  if (body !== undefined) headers['Content-Type'] = 'application/json';
  const r = await fetch(B + path, { method, headers, body: body === undefined ? undefined : JSON.stringify(body) });
  const text = await r.text();
  let json = null; try { json = text ? JSON.parse(text) : null; } catch { json = text; }
  return { status: r.status, json };
}
const get = p => call('GET', p).then(r => r.json);
const post = (p, b) => call('POST', p, b ?? {}).then(r => r.json);
const put = (p, b) => call('PUT', p, b).then(r => r.json);
async function login(name, pin) {
  token = null;
  const users = await get('/api/v1/auth/users');
  const u = users.find(x => x.displayName.startsWith(name));
  const l = await post('/api/v1/auth/login', { userId: u.userId, pin });
  token = l.token;
  return u.userId;
}
const must = (r, what) => { if (!r || r.success === false) throw new Error(`${what}: ${JSON.stringify(r)}`); return r; };

// ---- admin ----
const anaId = await login('Ana', '2580');
const units = await get('/api/v1/inventory/units');
const un = units.find(u => u.symbol === 'un').id;

// 1. Two branches, each with a selling warehouse.
let branches = await get('/api/v1/settings/branches');
const branchA = branches[0];
let branchB = branches.find(b => b.code === 'B02');
if (!branchB) {
  must(await post('/api/v1/settings/branches', { code: 'B02', name: 'Beira', address: 'Av. Eduardo Mondlane, Beira', timeZoneId: branchA.timeZoneId, isRetail: true, isRestaurant: false, isActive: true }), 'branch B');
  branches = await get('/api/v1/settings/branches');
  branchB = branches.find(b => b.code === 'B02');
}
let warehouses = await get('/api/v1/inventory/warehouses');
const storeA = warehouses.find(w => w.code === 'B01-A');
let storeB = warehouses.find(w => w.code === 'B02-A');
if (!storeB) {
  must(await post('/api/v1/inventory/warehouses', { code: 'B02-A', name: 'Loja Beira', branchId: branchB.id, kind: 0, address: null, allowSales: true, allowNegative: null, sort: 1, isActive: true }), 'warehouse B');
  warehouses = await get('/api/v1/inventory/warehouses');
  storeB = warehouses.find(w => w.code === 'B02-A');
}
check('Two branches, each with its own store', storeA.branchId === branchA.id && storeB.branchId === branchB.id, `${branchA.name} → ${storeA.name}; ${branchB.name} → ${storeB.name}`);

// 2. One product of each kind (+ variants, options, kit, recipe from earlier parts) and a lot-tracked one.
let products = await get('/api/v1/inventory/products?includeInactive=false');
const product = (kind, name, extra = {}) => ({ kind, name, baseUnitId: un, salePrice: 0, priceIncludesTax: true, costPrice: 0, taxCodeIds: [], showOnPos: true,
  trackStock: kind === 0 || kind === 2, allowNegative: false, tracking: 0, lotPolicy: 0, serialKind: 0, productionZone: 0, isActive: true, barcodes: [], ...extra });
if (!products.some(p => p.kind === 1)) must(await post('/api/v1/inventory/products', product(1, 'Entrega ao domicilio', { salePrice: 100 })), 'service');
if (!products.some(p => p.name === 'Iogurte natural')) must(await post('/api/v1/inventory/products', product(0, 'Iogurte natural', { salePrice: 60, tracking: 1, lotPolicy: 0, expiryAlertDays: 5 })), 'lot product');
products = await get('/api/v1/inventory/products?includeInactive=false');
const kinds = [0, 1, 2, 3, 4].map(k => products.filter(p => p.kind === k).length);
check('One product of each kind (stock, service, ingredient, kit, dish)', kinds.every(n => n > 0), `counts ${kinds.join('/')}`);
const yogurt = products.find(p => p.name === 'Iogurte natural');
const shirt = products.find(p => p.name === 'Camiseta ERPPOS');
const burger = products.find(p => p.name === 'Hamburguer');
const menu = products.find(p => p.name === 'Menu Hamburguer');
const shirtComp = await get(`/api/v1/inventory/products/${shirt.id}/composition`);
const burgerComp = await get(`/api/v1/inventory/products/${burger.id}/composition`);
const menuComp = await get(`/api/v1/inventory/products/${menu.id}/composition`);
check('Variants, options, kit and an approved recipe exist', shirtComp.variants.length >= 6 && burgerComp.optionGroups.length >= 1
  && menuComp.kitComponents.length >= 2 && burgerComp.recipes.some(r => r.status === 1),
  `${shirtComp.variants.length} variants, ${burgerComp.optionGroups.length} option group, ${menuComp.kitComponents.length} kit parts`);

// 3. Receive stock with lots into the two stores (two branches).
const r1 = must(await post('/api/v1/inventory/receipts', { warehouseId: storeA.id, date: today, kind: 1, note: 'Exit test A',
  lines: [{ productId: yogurt.id, qty: 20, unitId: un, unitCost: 35, lotNo: 'IOG-A1', expiryDate: '2026-12-20' }] }), 'receipt A');
const r2 = must(await post('/api/v1/inventory/receipts', { warehouseId: storeB.id, date: today, kind: 1, note: 'Exit test B',
  lines: [{ productId: yogurt.id, qty: 8, unitId: un, unitCost: 37, lotNo: 'IOG-B1', expiryDate: '2026-12-15' }] }), 'receipt B');
const onHand = async (w) => (await get(`/api/v1/inventory/stock?warehouseId=${w}&q=Iogurte`)).reduce((s, r) => s + r.qtyOnHand, 0);
const a0 = await onHand(storeA.id), b0 = await onHand(storeB.id);
check('Receipts with lots into both branches', a0 >= 20 && b0 >= 8, `Maputo ${a0}, Beira ${b0}`);

// 4. Transfer A → B through in-transit, then receive.
const tr = must(await post('/api/v1/inventory/transfers', { fromWarehouseId: storeA.id, toWarehouseId: storeB.id, date: today, note: 'Exit test',
  lines: [{ productId: yogurt.id, qty: 5, unitId: un, lotNo: 'IOG-A1' }], sendNow: true, receiveNow: false }), 'transfer');
const sent = await get(`/api/v1/inventory/transfers/${tr.id}`);
const a1 = await onHand(storeA.id), b1 = await onHand(storeB.id);
check('Sent transfer is in transit (left A, not yet in B)', sent.summary.status === 1 && a1 === a0 - 5 && b1 === b0, `status ${sent.summary.status}, A ${a1}, B ${b1}`);
must(await post(`/api/v1/inventory/transfers/${tr.id}/receive`, { lines: sent.lines.map(l => ({ lineId: l.id, receivedQty: l.sentQty, missingSerials: null })) }), 'receive');
const b2 = await onHand(storeB.id);
const got = await get(`/api/v1/inventory/transfers/${tr.id}`);
check('Received transfer arrives in B with its lot', got.summary.status === 2 && b2 === b0 + 5 && got.lines[0].lotNo === 'IOG-A1', `B ${b2}, lot ${got.lines[0].lotNo}`);

// 5. Count in B with a difference (one yogurt missing), then post.
const cnt = must(await post('/api/v1/inventory/counts', { warehouseId: storeB.id, date: today, categoryId: null, note: 'Exit test' }), 'count');
const count = await get(`/api/v1/inventory/counts/${cnt.id}`);
const yLines = count.lines.filter(l => l.productId === yogurt.id);
const counted = yLines.map((l, i) => ({ lineId: l.id, qty: i === 0 ? l.systemQty - 1 : l.systemQty }));
must(await put(`/api/v1/inventory/counts/${cnt.id}/lines`, { lines: counted }), 'count save');
must(await post(`/api/v1/inventory/counts/${cnt.id}/post`), 'count post');
const b3 = await onHand(storeB.id);
const posted = (await get('/api/v1/inventory/counts')).find(c => c.id === cnt.id);
check('Count with a difference posts and corrects stock', posted.status === 1 && posted.differences >= 1 && b3 === b2 - 1, `B ${b2} → ${b3}, ${posted.differences} difference(s)`);

// 6. Ledger = balances.
const diff = await get('/api/v1/inventory/stock-check');
check('Ledger equals balances for every product, warehouse and lot', Array.isArray(diff) && diff.length === 0, diff.length ? diff.slice(0, 3).join('; ') : 'no differences');

// 7. A branch A user can't see branch B's warehouses.
const users = await get('/api/v1/auth/users');
const joao = users.find(u => u.displayName.startsWith('Joao'));
must(await put(`/api/v1/inventory/user-warehouses/${joao.userId}`, { warehouses: [
  { warehouseId: storeA.id, warehouseName: storeA.name, branchId: branchA.id, isDefault: true, canSell: true, canReceive: true, canTransfer: true }] }), 'joao access');
const receiptB = r2.id;
await login('Joao', '3917');
const mine = await get('/api/v1/inventory/my-warehouses');
const seesB = mine.some(w => w.warehouseId === storeB.id);
const stockB = await call('GET', `/api/v1/inventory/stock?warehouseId=${storeB.id}`);
const transferAll = await call('GET', '/api/v1/inventory/transfers');
const printB = await call('GET', `/api/v1/inventory/print/receipts/${receiptB}`);
const stockRowsB = Array.isArray(stockB.json) ? stockB.json.length : 'n/a';
check("Branch A user doesn't see branch B's warehouses", !seesB && mine.length >= 1 && (stockB.status === 403 || stockRowsB === 0) && printB.status !== 200,
  `my warehouses: ${mine.map(w => w.warehouseName).join(', ')}; stock in B: ${stockB.status}/${stockRowsB} rows; B receipt print: ${printB.status}; transfers list: ${transferAll.status}`);

const failed = results.filter(r => !r.ok).length;
console.log(`\n${results.length - failed}/${results.length} checks passed`);
process.exit(failed ? 1 : 0);
