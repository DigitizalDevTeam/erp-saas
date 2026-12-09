// Phase 2 part 4 live check: the posting engine against the live Hub and MySQL.
// Usage: node tools/exit-tests/phase2-accounting.mjs <path to dev.env with DEV_ID= and DEV_KEY= lines> (see phase1.mjs).
import { readFileSync } from 'node:fs';

process.env.NODE_TLS_REJECT_UNAUTHORIZED = '0';
const env = Object.fromEntries(readFileSync(process.argv[2], 'utf8').split(/\r?\n/).filter(l => l.includes('=')).map(l => [l.slice(0, l.indexOf('=')), l.slice(l.indexOf('=') + 1)]));
const B = 'https://127.0.0.1:5080';
const today = new Date().toISOString().slice(0, 10);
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
  if (r.status >= 400) throw new Error(`${method} ${path} → ${r.status} ${text.slice(0, 300)}`);
  return json;
}
const get = p => call('GET', p);
const post = (p, b) => call('POST', p, b ?? {});
const must = (r, what) => { if (!r || r.success === false) throw new Error(`${what}: ${JSON.stringify(r)}`); return r; };
async function login(name, pin) {
  token = null;
  const users = await get('/api/v1/auth/users');
  const u = users.find(x => x.displayName.startsWith(name));
  token = (await post('/api/v1/auth/login', { userId: u.userId, pin })).token;
}

await login('Ana', '2580');
const accounts = await get('/api/v1/accounting/accounts');
const byCode = Object.fromEntries(accounts.map(a => [a.code, a]));
check('Chart seeded (PGC-NIRF) with English names', accounts.length >= 50 && byCode['711']?.name === 'Sales of goods', `${accounts.length} accounts`);
const check0 = await get('/api/v1/accounting/mapping/check');
check('Every mapping key has a company account', check0.missingKeys.length === 0, check0.missingKeys.join(', '));
const tb = async () => get(`/api/v1/accounting/trial-balance?from=2000-01-01&to=${today}`);
const bal = async code => { const r = (await tb()).rows.find(x => x.code === code); return r ? r.closingDebit - r.closingCredit : 0; };

// 1. Stock receipt → INV journal (Dr goods / Cr goods received not invoiced).
const units = await get('/api/v1/inventory/units');
const un = units.find(u => u.symbol === 'un').id;
const warehouses = await get('/api/v1/inventory/warehouses');
const till = await get('/api/v1/pos/till');
const products = await get('/api/v1/inventory/products?includeInactive=false');
let soda = products.find(p => p.name === 'Agua Acc 1.5L');
if (!soda) {
  must(await post('/api/v1/inventory/products', { kind: 0, name: 'Agua Acc 1.5L', baseUnitId: un, salePrice: 58, priceIncludesTax: true, costPrice: 0, taxCodeIds: [],
    showOnPos: true, trackStock: true, allowNegative: false, tracking: 0, lotPolicy: 0, serialKind: 0, productionZone: 0, isActive: true, barcodes: [] }), 'product');
  soda = (await get('/api/v1/inventory/products?includeInactive=false')).find(p => p.name === 'Agua Acc 1.5L');
}
const goods0 = await bal('261');
const store = warehouses.find(w => w.id === till.warehouseId) ?? warehouses[0];
must(await post('/api/v1/inventory/receipts', { warehouseId: store.id, date: today, kind: 1, note: 'Accounting live check', lines: [{ productId: soda.id, qty: 10, unitId: un, unitCost: 30 }] }), 'receipt');
check('Stock receipt posts goods at cost', (await bal('261')) - goods0 === 300, `261 +${(await bal('261')) - goods0}`);

// 2. Shift + cash sale → POS journal: cash, revenue, cost of goods; clearing nets to zero.
let shift = await get('/api/v1/pos/shift');
if (!shift.shift) { must(await post('/api/v1/pos/shift/open', { openingFloat: shift.suggestedFloat }), 'open shift'); shift = await get('/api/v1/pos/shift'); }
const methods = await get('/api/v1/sales/payment-methods');
const cash = methods.find(m => m.code === 'CASH').id;
const [cash0, sales0, cogs0] = [await bal('112'), await bal('711'), await bal('611')];
const sale = must(await post('/api/v1/pos/sales', { clientOrderId: crypto.randomUUID(), documentType: 0, customerId: null, warehouseId: null,
  lines: [{ productId: soda.id, variantId: null, qty: 2 }], cartDiscount: 0, tip: 0, payments: [{ paymentMethodId: cash, amount: 116 }] }), 'sale');
const journals = await get(`/api/v1/accounting/journals?from=${today}&to=${today}&sourceType=pos_sale`);
const j = journals.find(x => x.reference === sale.number);
check('The sale has one POS journal with its number', !!j && j.number.startsWith('POS'), j ? `${j.number} ${j.reference} total ${j.total}` : 'none');
const [cash1, sales1, cogs1] = [await bal('112'), await bal('711'), await bal('611')];
check('Cash in the drawer account, revenue net of tax, cost of goods sold', cash1 - cash0 === 116 && sales1 - sales0 === -116 && cogs1 - cogs0 === 60,
  `112 +${cash1 - cash0}, 711 ${sales1 - sales0}, 611 +${cogs1 - cogs0} (no tax code on the product)`);

// 3. Void → reversal; clearing back to zero.
must(await post(`/api/v1/pos/sales/${sale.id}/void`, { reason: 'Live check' }), 'void');
check('Void takes it all back out', (await bal('112')) === cash0 && (await bal('711')) === sales0 && (await bal('611')) === cogs0);

// 4. Manual journal and the trial balance.
const manual = must(await post('/api/v1/accounting/journals', { date: today, description: 'Live check: owner puts capital in the bank', reference: 'LIVE', branchId: null,
  lines: [{ accountId: byCode['121'].id, debit: 1000, credit: 0 }, { accountId: byCode['51'].id, debit: 0, credit: 1000 }] }), 'manual journal');
must(await post(`/api/v1/accounting/journals/${manual.id}/reverse`, { reason: 'Live check done' }), 'reverse');
const t = await tb();
check('Trial balance balances', t.balanced, `debit ${t.totalDebit} = credit ${t.totalCredit}`);
const after = await get('/api/v1/accounting/mapping/check');
check('POS clearing is back to zero', !after.clearing.some(c => c.key === 'pos.sales_clearing'), JSON.stringify(after.clearing));

const failed = results.filter(r => !r.ok).length;
console.log(`\n${results.length - failed}/${results.length} passed`);
process.exit(failed ? 1 : 0);
