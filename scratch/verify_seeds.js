const fs = require('fs');
const path = require('path');

const schemaDir = path.resolve(__dirname, '..', 'docker', 'sql', 'schema');
const seedDir = path.resolve(__dirname, '..', 'docker', 'sql', 'seed');

let allOk = true;
function fail(msg) {
  console.error(`[FAIL] ${msg}`);
  allOk = false;
}

// Parse SQL VALUES tuples for verification
function parseSqlValue(token) {
  const t = token.trim();
  if (t.toUpperCase() === 'NULL') return null;
  if (t.startsWith("N'") && t.endsWith("'")) {
    return t.slice(2, -1).replace(/''/g, "'");
  }
  if (t.startsWith("'") && t.endsWith("'")) {
    return t.slice(1, -1).replace(/''/g, "'");
  }
  if (t.startsWith('0x')) return t;
  const num = Number(t);
  return Number.isNaN(num) ? t : num;
}

function splitTopLevelCommas(str) {
  const out = [];
  let cur = '';
  let inStr = false;
  for (let i = 0; i < str.length; i++) {
    const ch = str[i];
    if (ch === "'" && inStr) {
      if (str[i + 1] === "'") {
        cur += "''";
        i++;
        continue;
      }
      inStr = false;
      cur += ch;
      continue;
    }
    if (ch === "'" && !inStr) {
      inStr = true;
      cur += ch;
      continue;
    }
    if (ch === ',' && !inStr) {
      out.push(cur);
      cur = '';
      continue;
    }
    cur += ch;
  }
  if (cur.length > 0) out.push(cur);
  return out;
}

function parseTuples(valuesBlock) {
  const rows = [];
  let i = 0;
  while (i < valuesBlock.length) {
    while (i < valuesBlock.length && valuesBlock[i] !== '(') i++;
    if (i >= valuesBlock.length) break;
    i++; // skip '('
    let cur = '';
    let inStr = false;
    while (i < valuesBlock.length) {
      const ch = valuesBlock[i];
      if (ch === "'" && inStr) {
        if (valuesBlock[i + 1] === "'") {
          cur += "''";
          i += 2;
          continue;
        }
        inStr = false;
        cur += ch;
        i++;
        continue;
      }
      if (ch === "'" && !inStr) {
        inStr = true;
        cur += ch;
        i++;
        continue;
      }
      if (ch === ')' && !inStr) {
        i++;
        break;
      }
      cur += ch;
      i++;
    }
    rows.push(splitTopLevelCommas(cur).map(parseSqlValue));
  }
  return rows;
}

function parseSeedDatabase(seedContent) {
  const tables = {};
  const stmtRegex = /INSERT\s+dbo\.\[?(\w+)\]?\s*\(([^)]+)\)\s*(?:VALUES\s*([\s\S]*?);|SELECT[\s\S]*?FROM\s*\(VALUES\s*([\s\S]*?)\)\s*AS\s+seed)/gi;
  let m;
  while ((m = stmtRegex.exec(seedContent)) !== null) {
    const table = m[1];
    const cols = m[2].split(',').map(c => c.trim().replace(/^\[|\]$/g, ''));
    const valuesBlock = m[3] || m[4];
    const tuples = parseTuples(valuesBlock);
    if (!tables[table]) tables[table] = [];
    for (const tuple of tuples) {
      if (tuple.length !== cols.length) {
        fail(`Tuple length mismatch in ${table}: expected ${cols.length}, got ${tuple.length}`);
        continue;
      }
      const obj = {};
      cols.forEach((c, idx) => { obj[c] = tuple[idx]; });
      tables[table].push(obj);
    }
  }
  return tables;
}

// 1. Schema Verification
const parsedDbs = {};
fs.readdirSync(schemaDir).forEach(file => {
  if (!file.endsWith('.sql')) return;
  const db = file.replace('.sql', '');
  const schemaContent = fs.readFileSync(path.join(schemaDir, file), 'utf-8');

  const tableBodies = {};
  const regex = /CREATE TABLE\s+(?:\[?dbo\]?\.)?\[?(\w+)\]?\s*\(([\s\S]*?)\n\s*\)/gi;
  let match;
  while ((match = regex.exec(schemaContent)) !== null) {
    const tbl = match[1];
    const body = match[2];
    const cols = new Set();
    body.split('\n').forEach(rawLine => {
      // Handle multiple column definitions on a single line separated by top-level commas
      let depth = 0;
      let cur = '';
      const segments = [];
      for (let i = 0; i < rawLine.length; i++) {
        const ch = rawLine[i];
        if (ch === '(') depth++;
        else if (ch === ')') depth = Math.max(0, depth - 1);
        if (ch === ',' && depth === 0) {
          segments.push(cur);
          cur = '';
        } else {
          cur += ch;
        }
      }
      if (cur.trim()) segments.push(cur);

      for (const seg of segments) {
        const l = seg.trim();
        if (!l || l.startsWith('CONSTRAINT') || l.startsWith('PRIMARY KEY') || l.startsWith('--') || l.startsWith('WITH')) continue;
        const colMatch = l.match(/^\[?(\w+)\]?\s+/);
        if (colMatch && !['CONSTRAINT', 'PRIMARY', 'KEY', 'CHECK', 'FOREIGN', 'REFERENCES', 'UNIQUE', 'INDEX'].includes(colMatch[1].toUpperCase())) {
          cols.add(colMatch[1]);
        }
      }
    });
    tableBodies[tbl] = cols;
  }

  const seedFile = path.join(seedDir, file);
  if (!fs.existsSync(seedFile)) {
    fail(`[MISSING SEED FILE] ${file}`);
    return;
  }
  const seedContent = fs.readFileSync(seedFile, 'utf-8');
  const dbRows = parseSeedDatabase(seedContent);
  parsedDbs[db] = dbRows;

  for (const [tbl, rows] of Object.entries(dbRows)) {
    if (!tableBodies[tbl]) {
      fail(`[${db}] Inserted table dbo.[${tbl}] does not exist in schema!`);
      continue;
    }
    const cols = Object.keys(rows[0] || {});
    cols.forEach(c => {
      if (!tableBodies[tbl].has(c)) {
        fail(`[${db}] Column [${c}] in dbo.[${tbl}] does not exist in schema!`);
      }
    });
  }
  console.log(`[${db}] Schema OK (${Object.keys(dbRows).length} seeded tables verified).`);
});

// 2. Cross-DB & Domain Integrity Checks
const inv = parsedDbs.InventoryDb;
const ord = parsedDbs.OrderingDb;
const bill = parsedDbs.BillingDb;
const cust = parsedDbs.CustomerDb;
const rest = parsedDbs.RestaurantDb;
const cat = parsedDbs.CatalogDb;
const manifest = JSON.parse(fs.readFileSync(path.join(seedDir, 'demo-manifest.json'), 'utf-8'));
for (const [database, tables] of Object.entries(manifest.counts)) {
  for (const [table, expected] of Object.entries(tables)) {
    const actual = (parsedDbs[database][table] || []).length;
    if (actual < expected) fail(`${database}.${table}: expected at least ${expected}, seed count ${actual}`);
  }
}

// 2.1 Inventory: Ingredient.StockQuantity === SUM(StockMovement.QuantityChange) === SUM(Lot Remaining)
const moveSumByIng = {};
const lotChanges = {};
for (const lot of inv.GoodsReceiptItem) lotChanges[lot.GoodsReceiptItemId] = 0;

for (const m of inv.StockMovement) {
  moveSumByIng[m.IngredientId] = (moveSumByIng[m.IngredientId] || 0) + m.QuantityChange;
  if (m.MovementType !== 'Receipt') {
    if (!m.GoodsReceiptItemId || !(m.GoodsReceiptItemId in lotChanges)) {
      fail(`Non-Receipt StockMovement ${m.StockMovementId} missing valid GoodsReceiptItemId!`);
    } else {
      lotChanges[m.GoodsReceiptItemId] += m.QuantityChange;
    }
  }
}

for (const lot of inv.GoodsReceiptItem) {
  const rem = lot.ReceivedQuantity + (lotChanges[lot.GoodsReceiptItemId] || 0);
  if (rem < -0.0001) fail(`FIFO lot ${lot.GoodsReceiptItemId} went negative: ${rem}`);
  if (lot.PurchaseAmount === null || lot.PurchaseAmount <= 0) fail(`Lot ${lot.GoodsReceiptItemId} missing PurchaseAmount`);
}

for (const ing of inv.Ingredient) {
  const moveSum = Math.round((moveSumByIng[ing.IngredientId] || 0) * 1e6) / 1e6;
  const stockQty = Math.round(ing.StockQuantity * 1e6) / 1e6;
  if (Math.abs(moveSum - stockQty) > 0.001) {
    fail(`Ingredient ${ing.IngredientCode} StockQuantity (${stockQty}) != StockMovement SUM (${moveSum})`);
  }
}

// 2.2 RecipeIngredient unit matches Ingredient.BaseUnit (since factor == 1)
const unitCodeById = Object.fromEntries(inv.Unit.map(u => [u.UnitId, u.Code]));
const ingById = Object.fromEntries(inv.Ingredient.map(i => [i.IngredientId, i]));
for (const ri of cat.RecipeIngredient) {
  const uCode = unitCodeById[ri.UnitRef];
  const ing = ingById[ri.IngredientRef];
  if (ri.ConversionFactorSnapshot === 1 && uCode !== ing.BaseUnit) {
    fail(`RecipeIngredient ${ri.RecipeIngredientId} uses unit '${uCode}' while Ingredient ${ing.IngredientCode} BaseUnit is '${ing.BaseUnit}'`);
  }
}

// 2.3 Cooking COGS matches across Inventory StockMovement -> Ordering KitchenTask -> Billing BillLine
const taskCostFromMoves = {};
for (const m of inv.StockMovement.filter(x => x.MovementType === 'Cooking')) {
  if (!m.KitchenTaskRef) fail(`Cooking StockMovement ${m.StockMovementId} missing KitchenTaskRef`);
  if (m.CookingCostSnapshot === null) fail(`Cooking StockMovement ${m.StockMovementId} missing CookingCostSnapshot`);
  taskCostFromMoves[m.KitchenTaskRef] = (taskCostFromMoves[m.KitchenTaskRef] || 0) + m.CookingCostSnapshot;
}

const taskByOrderItem = {};
for (const t of ord.KitchenTask) {
  taskByOrderItem[t.OrderItemId] = t;
  if (t.CookingAt !== null) {
    const expectedCogs = Math.round((taskCostFromMoves[t.KitchenTaskId] || 0) * 100) / 100;
    if (Math.abs(expectedCogs - (t.CookingCostSnapshot || 0)) > 0.01) {
      fail(`KitchenTask ${t.KitchenTaskId} CookingCostSnapshot (${t.CookingCostSnapshot}) != StockMovement sum (${expectedCogs})`);
    }
  }
}

// 2.4 Billing: Bill == BillLines, ItemSnapshot valid, CashHandover & CashMovement & ShiftReport reconcile
const linesByBill = {};
for (const bl of bill.BillLine) {
  if (!linesByBill[bl.BillId]) linesByBill[bl.BillId] = [];
  linesByBill[bl.BillId].push(bl);
  let snap;
  try {
    snap = JSON.parse(bl.ItemSnapshot);
  } catch {
    fail(`BillLine ${bl.BillLineId} ItemSnapshot is not valid JSON`);
    continue;
  }
  if (!snap.OrderId || !snap.ItemId || !snap.Name) {
    fail(`BillLine ${bl.BillLineId} ItemSnapshot missing OrderId/ItemId/Name`);
  }
  const optSum = (snap.Options || []).reduce((s, o) => s + o.ExtraPrice * o.Quantity, 0);
  if (Math.abs((snap.BaseUnitPrice + optSum) - bl.UnitPriceSnapshot) > 0.01) {
    fail(`BillLine ${bl.BillLineId} UnitPriceSnapshot mismatch`);
  }
  const kt = taskByOrderItem[bl.OrderItemRef];
  if (!kt || Math.abs((kt.CookingCostSnapshot || 0) - (bl.CogsSnapshot || 0)) > 0.01) {
    fail(`BillLine ${bl.BillLineId} CogsSnapshot (${bl.CogsSnapshot}) != KitchenTask cost (${kt?.CookingCostSnapshot})`);
  }
}

const billById = Object.fromEntries(bill.Bill.map(b => [b.BillId, b]));
for (const b of bill.Bill) {
  const lines = linesByBill[b.BillId] || [];
  const sub = Math.round(lines.reduce((s, l) => s + l.Quantity * l.UnitPriceSnapshot, 0) * 100) / 100;
  const disc = Math.round(lines.reduce((s, l) => s + l.DiscountAllocated, 0) * 100) / 100;
  const vat = Math.round(lines.reduce((s, l) => s + l.VatAllocated, 0) * 100) / 100;
  const svc = Math.round(lines.reduce((s, l) => s + l.ServiceAllocated, 0) * 100) / 100;
  const calcTotal = Math.round(b.SubTotal - b.DiscountAmount + b.VatAmount + b.ServiceAmount);
  if (sub !== b.SubTotal || disc !== b.DiscountAmount || vat !== b.VatAmount || svc !== b.ServiceAmount || calcTotal !== b.TotalAmount) {
    fail(`Bill ${b.BillNumber} totals mismatch: sub=${sub}/${b.SubTotal}, disc=${disc}/${b.DiscountAmount}, vat=${vat}/${b.VatAmount}, total=${calcTotal}/${b.TotalAmount}`);
  }
}

const handoverByPay = Object.fromEntries(bill.CashHandover.map(h => [h.PaymentId, h]));
const saleByPay = Object.fromEntries(bill.CashMovement.filter(m => m.Type === 'Sale').map(m => [m.PaymentId, m]));
for (const p of bill.Payment) {
  const b = billById[p.BillId];
  if (!b || p.Amount !== b.TotalAmount) fail(`Payment ${p.PaymentId} Amount mismatch`);
  if (p.MethodCode === 'Cash') {
    const h = handoverByPay[p.PaymentId];
    const s = saleByPay[p.PaymentId];
    if (!h || h.ConfirmedAmount !== p.CashReceived || h.ConfirmedAt !== p.PaidAt) {
      fail(`Cash Payment ${p.PaymentId} CashHandover mismatch`);
    }
    if (!s || s.SignedAmount !== p.Amount || s.CashShiftId !== p.CashShiftId) {
      fail(`Cash Payment ${p.PaymentId} Sale CashMovement mismatch`);
    }
  } else if (p.MethodCode === 'BankTransfer') {
    if (p.VerificationSource !== 'PayOSQuery' || p.ConfirmedByRef !== null || !p.IdempotencyKey.startsWith('PayOS:')) {
      fail(`BankTransfer Payment ${p.PaymentId} PayOS validation mismatch`);
    }
  } else {
    fail(`Unsupported MethodCode '${p.MethodCode}' on Payment ${p.PaymentId}`);
  }
}

const activeShifts = bill.CashShift.filter(s => s.Status === 'Active');
const activeShiftRestaurants = new Set(activeShifts.map(s => s.RestaurantId));
if (activeShifts.length !== rest.Restaurant.length || activeShiftRestaurants.size !== rest.Restaurant.length) {
  fail(`Expected exactly 1 Active CashShift per restaurant (${rest.Restaurant.length}), found ${activeShifts.length}`);
}

const moveByShift = {};
for (const m of bill.CashMovement) {
  if (!['Sale', 'CashIn', 'CashOut'].includes(m.Type)) {
    fail(`Unsupported CashMovement Type '${m.Type}'`);
  }
  moveByShift[m.CashShiftId] = (moveByShift[m.CashShiftId] || 0) + m.SignedAmount;
}
const reportByShift = Object.fromEntries(bill.ShiftReport.map(r => [r.CashShiftId, r]));
for (const s of bill.CashShift.filter(x => x.Status === 'Closed')) {
  const rep = reportByShift[s.CashShiftId];
  const expected = s.OpeningCash + (moveByShift[s.CashShiftId] || 0);
  if (!rep || rep.ExpectedCash !== expected) {
    fail(`Closed CashShift ${s.CashShiftId} ShiftReport ExpectedCash (${rep?.ExpectedCash}) != calculated (${expected})`);
  }
}

// 2.5 Takeaway OnlinePayments vs Order
const orderById = Object.fromEntries(ord.Order.map(o => [o.OrderId, o]));
const itemsByOrder = {};
const optsByOrderItem = {};
for (const o of ord.OrderItemOption) {
  if (!optsByOrderItem[o.OrderItemId]) optsByOrderItem[o.OrderItemId] = [];
  optsByOrderItem[o.OrderItemId].push(o);
}
for (const oi of ord.OrderItem) {
  if (!itemsByOrder[oi.OrderId]) itemsByOrder[oi.OrderId] = [];
  itemsByOrder[oi.OrderId].push(oi);
}
for (const op of bill.OnlinePayments) {
  const o = orderById[op.OrderId];
  if (!o || o.Channel !== 'Takeaway' || o.TableSessionRef !== null) {
    fail(`OnlinePayments ${op.OrderId} does not point to a valid TableSessionRef=NULL Takeaway Order`);
    continue;
  }
  const quoteSum = (itemsByOrder[op.OrderId] || []).reduce((sum, oi) => {
    const optExtra = (optsByOrderItem[oi.OrderItemId] || []).reduce((s, opt) => s + opt.ExtraPriceSnapshot * opt.Quantity, 0);
    return sum + oi.Quantity * (oi.UnitPriceSnapshot + optExtra);
  }, 0);
  if (quoteSum !== op.Amount) {
    fail(`OnlinePayments ${op.OrderId} Amount (${op.Amount}) != Order quote sum (${quoteSum})`);
  }
}

// 2.6 Customer Loyalty Tiers vs EligibleSpend
const spendByCust = {};
const ptsByCust = {};
for (const e of cust.LoyaltyEntry) {
  if (e.Type === 'Earn') spendByCust[e.CustomerId] = (spendByCust[e.CustomerId] || 0) + e.EligibleSpend;
  ptsByCust[e.CustomerId] = (ptsByCust[e.CustomerId] || 0) + e.SignedPoint;
}
for (const c of cust.Customer) {
  const spent = spendByCust[c.CustomerId] || 0;
  const restTiers = cust.LoyaltyTier
    .filter(t => t.RestaurantId === c.RestaurantId)
    .sort((a, b) => b.RequiredSpend - a.RequiredSpend);
  const expectedTier = restTiers.find(t => spent >= t.RequiredSpend);
  if (!expectedTier || expectedTier.LoyaltyTierId !== c.LoyaltyTierId) {
    fail(`Customer ${c.CustomerName} spent ${spent} -> expected ${expectedTier?.LoyaltyTierCode}, got ${c.LoyaltyTierId}`);
  }
  if ((ptsByCust[c.CustomerId] || 0) < 0) {
    fail(`Customer ${c.CustomerName} negative point balance`);
  }
}

// 2.7 Restaurant Status Checks
for (const r of rest.Reservation) {
  if (!['Expired', 'Pending', 'Confirmed', 'Rejected', 'Cancelled', 'NoShow', 'CheckedIn'].includes(r.Status)) {
    fail(`Invalid Reservation.Status '${r.Status}'`);
  }
}
for (const t of rest.TableTransferSession) {
  if (!['Split', 'Merge'].includes(t.Mode)) {
    fail(`Invalid TableTransferSession.Mode '${t.Mode}'`);
  }
}

// Cross-service references cannot be protected by SQL foreign keys.
const identity = parsedDbs.IdentityDb;
function references(rows, field, parents, key, description) {
  if (rows.length > 0 && !Object.hasOwn(rows[0], field)) {
    fail(`${description}: unknown source field ${field}`);
    return;
  }
  const keys = new Set(parents.map(row => row[key]));
  for (const row of rows) {
    if (row[field] !== null && row[field] !== undefined && !keys.has(row[field])) {
      fail(`${description}: orphan ${field}=${row[field]}`);
    }
  }
}
references(rest.RestaurantStaff, 'UserIdRef', identity.User, 'UserId', 'Restaurant staff');
references(rest.TableSession, 'LoyaltyCustomerRef', cust.Customer, 'CustomerId', 'Session loyalty');
references(rest.TableSession, 'OpenedByRef', identity.User, 'UserId', 'Session opener');
references(ord.Order, 'TableSessionRef', rest.TableSession, 'TableSessionId', 'Order session');
references(ord.Order, 'CustomerUserRef', identity.User, 'UserId', 'Online customer');
references(ord.Order, 'CreatedByRef', identity.User, 'UserId', 'Order creator');
references(ord.OrderItem, 'ItemRef', cat.Item, 'ItemId', 'Order menu item');
references(ord.OrderItem, 'RecipeVersionRef', cat.RecipeVersion, 'RecipeVersionId', 'Order recipe');
references(ord.OrderItem, 'OriginalTableRef', rest.Table, 'TableId', 'Order table');
references(ord.OrderItemOption, 'OptionRef', cat.Option, 'OptionId', 'Order option');
references(ord.KitchenAssignment, 'UserRef', identity.User, 'UserId', 'Kitchen assignment');
references(bill.Bill, 'CustomerRef', cust.Customer, 'CustomerId', 'Bill customer');
references(bill.BillLine, 'OrderItemRef', ord.OrderItem, 'OrderItemId', 'Bill order item');
references(bill.BillLine, 'TableSessionRef', rest.TableSession, 'TableSessionId', 'Bill session');
references(bill.BillAdjustment, 'ActorUserRef', identity.User, 'UserId', 'Bill adjustment actor');
references(bill.CashShift, 'CashierUserRef', identity.User, 'UserId', 'Shift cashier');
references(inv.GoodsReceipt, 'CreatedByRef', identity.User, 'UserId', 'Receipt creator');
references(inv.StockMovement, 'PerformedByRef', identity.User, 'UserId', 'Stock actor');
references(inv.StockMovement, 'KitchenTaskRef', ord.KitchenTask, 'KitchenTaskId', 'Cooking task');
references(inv.StockMovement, 'OrderItemRef', ord.OrderItem, 'OrderItemId', 'Cooking order item');
references(inv.StockMovement, 'StockIssueId', inv.StockIssue, 'StockIssueId', 'Stock issue');
references(cat.RecipeIngredient, 'IngredientRef', inv.Ingredient, 'IngredientId', 'Recipe ingredient');
references(cat.RecipeIngredient, 'UnitRef', inv.Unit, 'UnitId', 'Recipe unit');
references(cust.LoyaltyEntry, 'BillRef', bill.Bill, 'BillId', 'Loyalty bill');
references(cust.Feedback, 'OrderRef', ord.Order, 'OrderId', 'Feedback order');
references(cust.FeedbackItem, 'OrderItemRef', ord.OrderItem, 'OrderItemId', 'Feedback item');

const restaurantId = '20000000-0000-0000-0000-000000000001';
const allowedRestaurantIds = new Set(rest.Restaurant.map(r => r.RestaurantId));
if (!rest.Restaurant.some(r => r.RestaurantId === restaurantId && r.RestaurantName === 'Sen Việt')) {
  fail('The demo must contain Sen Việt.');
}
for (const [db, tables] of Object.entries(parsedDbs)) {
  for (const [table, rows] of Object.entries(tables)) {
    for (const row of rows) {
      for (const field of ['RestaurantId', 'RestaurantRef']) {
        if (row[field] != null && !allowedRestaurantIds.has(row[field])) fail(`${db}.${table}: unknown restaurant scope ${row[field]}`);
      }
      if (db === 'RestaurantDb' && table === 'Qr' && row.ImageUrl != null) {
        fail(`${db}.${table}: QR image must be generated locally by service, not external URL`);
      }
      for (const field of ['ImageUrl', 'LogoUrl', 'AvatarUrl']) {
        if (row[field] != null && !/^https:\/\/images\.unsplash\.com\//.test(row[field])) {
          fail(`${db}.${table}: ${field} must be empty or a curated Unsplash demo URL`);
        }
      }
    }
  }
}
for (const payment of bill.OnlinePayments) {
  const snapshot = JSON.parse(payment.ReportSnapshot || 'null');
  if (!snapshot || snapshot.Version !== 1 || snapshot.OrderId !== payment.OrderId || snapshot.RestaurantId !== payment.RestaurantId
    || snapshot.TotalAmount !== payment.Amount || snapshot.SubTotal - snapshot.DiscountAmount + snapshot.VatAmount + snapshot.ServiceAmount !== payment.Amount) {
    fail(`Missing or inconsistent takeaway financial snapshot ${payment.OrderId}`);
  }
}
for (const session of rest.TableSession) {
  if (session.JoinCodeHash && !/^[A-Za-z0-9+/]{22}==:[A-Za-z0-9+/]{43}=$/.test(session.JoinCodeHash)) {
    fail(`Invalid PBKDF2 join-code format ${session.TableSessionId}`);
  }
}

if (allOk) {
  console.log('\nSUCCESS: Static seed checks passed. Run Test-DemoSeed.ps1 for real SQL constraints and API checks.');
} else {
  process.exit(1);
}
