const fs = require('fs');
const path = require('path');
const crypto = require('crypto');

const dateArgument = process.argv.find(value => value.startsWith('--date='));
const DEMO_DATE = dateArgument ? dateArgument.slice(7) : '2026-12-14';
if (!/^\d{4}-\d{2}-\d{2}$/.test(DEMO_DATE) || new Date(DEMO_DATE).toISOString().slice(0, 10) !== DEMO_DATE) {
  throw new Error('Use --date=YYYY-MM-DD with a valid demo date.');
}

const SEED_DIR = path.resolve(__dirname, '..', 'docker', 'sql', 'seed');
if (!fs.existsSync(SEED_DIR)) {
  fs.mkdirSync(SEED_DIR, { recursive: true });
}

function escapeSql(val) {
  if (val === null || val === undefined) return 'NULL';
  if (typeof val === 'number') return val.toString();
  if (typeof val === 'boolean') return val ? '1' : '0';
  if (typeof val === 'string') {
    if (val.startsWith('0x')) return val;
    return `N'${val.replace(/'/g, "''")}'`;
  }
  return `N'${val.toString().replace(/'/g, "''")}'`;
}

function buildInserts(table, columns, rows) {
  if (!rows || rows.length === 0) return '';
  const colList = columns.map(c => `[${c}]`).join(', ');
  const chunks = [];
  const chunkSize = 100;
  for (let i = 0; i < rows.length; i += chunkSize) {
    const slice = rows.slice(i, i + chunkSize);
    const valuesList = slice.map(row => {
      const vals = columns.map(c => escapeSql(row[c]));
      return `(${vals.join(', ')})`;
    }).join(',\n');
    if (table === 'PaymentMethod') {
      const selected = columns.map(c => `seed.[${c}]`).join(', ');
      chunks.push(`INSERT dbo.[${table}] (${colList})\nSELECT ${selected}\nFROM (VALUES\n${valuesList}) AS seed (${colList})\nWHERE NOT EXISTS (\n    SELECT 1 FROM dbo.[PaymentMethod] WITH (UPDLOCK, HOLDLOCK)\n    WHERE [MethodCode] = seed.[MethodCode]\n);`);
    } else {
      chunks.push(`INSERT dbo.[${table}] (${colList}) VALUES\n${valuesList};`);
    }
  }
  return chunks.join('\n\n') + '\n\n';
}

function uuid(prefix, num) {
  const hexNum = num.toString(16).padStart(12, '0');
  return `${prefix}${hexNum}`;
}

function sha256Hex(text) {
  return crypto.createHash('sha256').update(text).digest('hex');
}


// Demo-only deterministic code hashes. The backend uses the identical PBKDF2 format.
function joinCodeHash(code, sessionId) {
  const salt = crypto.createHash('sha256').update(`demo-salt:${sessionId}`).digest().subarray(0, 16);
  return `${salt.toString('base64')}:${crypto.pbkdf2Sync(code, salt, 100000, 32, 'sha256').toString('base64')}`;
}

function pad(n) { return n < 10 ? '0' + n : n.toString(); }

function fmtUtcDate(d) {
  return `${d.getUTCFullYear()}-${pad(d.getUTCMonth() + 1)}-${pad(d.getUTCDate())} ${pad(d.getUTCHours())}:${pad(d.getUTCMinutes())}:${pad(d.getUTCSeconds())}`;
}

function fmtDateOnly(d) {
  return `${d.getUTCFullYear()}-${pad(d.getUTCMonth() + 1)}-${pad(d.getUTCDate())}`;
}

// Convert VN wall-clock date ('YYYY-MM-DD') + time ('HH:mm:ss') to UTC SQL string
function vnToUtc(dayStr, timeStr) {
  const [y, m, d] = dayStr.split('-').map(Number);
  const [hh, mm, ss] = timeStr.split(':').map(Number);
  const utcMs = Date.UTC(y, m - 1, d, hh - 7, mm, ss);
  return fmtUtcDate(new Date(utcMs));
}

function vnToMs(dayStr, timeStr) {
  const [y, m, d] = dayStr.split('-').map(Number);
  const [hh, mm, ss] = timeStr.split(':').map(Number);
  return Date.UTC(y, m - 1, d, hh - 7, mm, ss);
}

function round2(n) {
  return Math.round((n + Number.EPSILON) * 100) / 100;
}

function round6(n) {
  return Math.round((n + Number.EPSILON) * 1000000) / 1000000;
}

function round8(n) {
  return Math.round((n + Number.EPSILON) * 100000000) / 100000000;
}

function allocateAcrossLines(lines, subTotal, totalAmountToAllocate, setter) {
  if (lines.length === 0) return;
  if (totalAmountToAllocate === 0 || subTotal <= 0) {
    lines.forEach(l => setter(l, 0));
    return;
  }
  let remaining = round2(totalAmountToAllocate);
  for (let i = 0; i < lines.length; i++) {
    if (i === lines.length - 1) {
      setter(lines[i], round2(remaining));
    } else {
      const lineGross = round2(lines[i].Quantity * lines[i].UnitPriceSnapshot);
      const part = round2((totalAmountToAllocate * lineGross) / subTotal);
      setter(lines[i], part);
      remaining = round2(remaining - part);
    }
  }
}

console.log('Generating synthetic Sen Việt demo seed; verify SQL and APIs before deployment.');

// ==========================================
// 1. BASE IDENTIFIERS (Preserving static IDs required by scripts & tests)
// ==========================================
const R1_ID = '20000000-0000-0000-0000-000000000001'; // Nhà hàng Sen Việt

// Staff Users
const U_ADMIN = '10000000-0000-0000-0000-000000000001';
const U_MGR   = '10000000-0000-0000-0000-000000000002';
const U_W1    = '10000000-0000-0000-0000-000000000003';
const U_W2    = '10000000-0000-0000-0000-000000000013';
const U_C1    = '10000000-0000-0000-0000-000000000004';
const U_C2    = '10000000-0000-0000-0000-000000000014';
const U_K1    = '10000000-0000-0000-0000-000000000005';
const U_K2    = '10000000-0000-0000-0000-000000000015';
const U_K3    = '10000000-0000-0000-0000-000000000016';
const U_K4    = '10000000-0000-0000-0000-000000000017';
const U_K5    = '10000000-0000-0000-0000-000000000018';
const U_K6    = '10000000-0000-0000-0000-000000000019';
const U_K7    = '10000000-0000-0000-0000-000000000020';
const U_INV   = '10000000-0000-0000-0000-000000000006';
const U_PLT   = '10000000-0000-0000-0000-000000000007';

// Online Customer Users
const U_CUST = [
  { id: '10000000-0000-0000-0000-000000000021', name: 'Nguyễn Văn An', email: 'an.nguyen@gmail.com', phone: '0901234567' },
  { id: '10000000-0000-0000-0000-000000000022', name: 'Trần Thị Bình', email: 'binh.tran@gmail.com', phone: '0912345678' },
  { id: '10000000-0000-0000-0000-000000000023', name: 'Lê Hoàng Cường', email: 'cuong.le@gmail.com', phone: '0923456789' },
  { id: '10000000-0000-0000-0000-000000000024', name: 'Phạm Thị Dung', email: 'dung.pham@gmail.com', phone: '0934567890' },
  { id: '10000000-0000-0000-0000-000000000025', name: 'Hoàng Văn Em', email: 'em.hoang@gmail.com', phone: '0945678901' },
];

const PWD_HASH = '$2a$11$36mwcLNIUUJz6qqA5XoxMe9TXyIYr5fKU6qy1a9GDbbNhpxVijQEa'; // '123'

// CustomerDb Loyalty Tiers
const TIER_BRONZE  = '30000000-0000-0000-0000-000000000001';
const TIER_SILVER  = '30000000-0000-0000-0000-000000000002';
const TIER_GOLD    = '30000000-0000-0000-0000-000000000003';
const TIER_DIAMOND = '30000000-0000-0000-0000-000000000004';
const LOYALTY_TIERS = [
  { id: TIER_DIAMOND, code: 'DIAMOND', name: 'Thành viên Kim Cương', requiredSpend: 10000000, discountPercent: 15.0 },
  { id: TIER_GOLD,    code: 'GOLD',    name: 'Thành viên Vàng',      requiredSpend: 5000000,  discountPercent: 10.0 },
  { id: TIER_SILVER,  code: 'SILVER',  name: 'Thành viên Bạc',       requiredSpend: 2000000,  discountPercent: 5.0 },
  { id: TIER_BRONZE,  code: 'BRONZE',  name: 'Thành viên Đồng',      requiredSpend: 0,        discountPercent: 0.0 },
];
const LOYALTY_POLICY_ID = '30000000-0000-0000-0000-000000000010';

const CUSTOMERS = [
  { id: '30000000-0000-0000-0000-000000000101', phone: '0901234567', name: 'Nguyễn Văn An',  userRef: U_CUST[0].id, weight: 10, spend: 0 },
  { id: '30000000-0000-0000-0000-000000000102', phone: '0912345678', name: 'Trần Thị Bình',  userRef: U_CUST[1].id, weight: 6,  spend: 0 },
  { id: '30000000-0000-0000-0000-000000000103', phone: '0923456789', name: 'Lê Hoàng Cường', userRef: U_CUST[2].id, weight: 2,  spend: 0 },
  { id: '30000000-0000-0000-0000-000000000104', phone: '0934567890', name: 'Phạm Thị Dung',  userRef: U_CUST[3].id, weight: 2,  spend: 0 },
  { id: '30000000-0000-0000-0000-000000000105', phone: '0945678901', name: 'Hoàng Văn Em',   userRef: U_CUST[4].id, weight: 1,  spend: 0 },
  { id: '30000000-0000-0000-0000-000000000106', phone: '0988776655', name: 'Vũ Thị Phương',  userRef: null,         weight: 4,  spend: 0 },
  { id: '30000000-0000-0000-0000-000000000107', phone: '0977665544', name: 'Đặng Quốc Huy',  userRef: null,         weight: 1,  spend: 0 },
  { id: '30000000-0000-0000-0000-000000000108', phone: '0966554433', name: 'Bùi Mai Lan',    userRef: null,         weight: 2,  spend: 0 },
  { id: '30000000-0000-0000-0000-000000000109', phone: '0911223344', name: 'Ngô Kiến Huy',   userRef: null,         weight: 1,  spend: 0 },
  { id: '30000000-0000-0000-0000-000000000110', phone: '0933445566', name: 'Đỗ Thùy Trang',  userRef: null,         weight: 3,  spend: 0 },
];
// Weighted selector so loyal regulars accumulate Diamond/Gold/Silver naturally
const CUSTOMER_POOL = [];
CUSTOMERS.forEach(c => {
  for (let i = 0; i < c.weight; i++) CUSTOMER_POOL.push(c);
});

// RestaurantDb Areas & Tables
const AREA_MAIN   = '20000000-0000-0000-0000-000000000002'; // Tầng 1 - Sảnh chính
const AREA_VIP    = '20000000-0000-0000-0000-000000000003'; // Tầng 2 - Phòng VIP
const AREA_GARDEN = '20000000-0000-0000-0000-000000000004'; // Sân vườn ngoài trời

const TABLES = [
  { id: '20000000-0000-0000-0000-000000000011', area: AREA_MAIN,   code: 'T01',   cap: 4,  x: 10, y: 10 },
  { id: '20000000-0000-0000-0000-000000000012', area: AREA_MAIN,   code: 'T02',   cap: 4,  x: 20, y: 10 },
  { id: '20000000-0000-0000-0000-000000000013', area: AREA_MAIN,   code: 'T03',   cap: 4,  x: 30, y: 10 },
  { id: '20000000-0000-0000-0000-000000000014', area: AREA_MAIN,   code: 'T04',   cap: 6,  x: 40, y: 10 },
  { id: '20000000-0000-0000-0000-000000000015', area: AREA_MAIN,   code: 'T05',   cap: 6,  x: 50, y: 10 },
  { id: '20000000-0000-0000-0000-000000000016', area: AREA_MAIN,   code: 'T06',   cap: 2,  x: 60, y: 10 },
  { id: '20000000-0000-0000-0000-000000000017', area: AREA_VIP,    code: 'VIP01', cap: 10, x: 10, y: 30 },
  { id: '20000000-0000-0000-0000-000000000018', area: AREA_VIP,    code: 'VIP02', cap: 8,  x: 20, y: 30 },
  { id: '20000000-0000-0000-0000-000000000019', area: AREA_GARDEN, code: 'G01',   cap: 4,  x: 10, y: 50 },
  { id: '20000000-0000-0000-0000-000000000020', area: AREA_GARDEN, code: 'G02',   cap: 6,  x: 20, y: 50 },
];

// Ordering Kitchen Stations
const KS_HOT  = '20000000-0000-0000-0000-000000000021'; // Bếp nóng
const KS_BAR  = '20000000-0000-0000-0000-000000000022'; // Quầy bar & tráng miệng
const KS_COLD = '20000000-0000-0000-0000-000000000023'; // Bếp nguội / salad

// Inventory Units
const U_GRAM  = '20000000-0000-0000-0000-000000000100';
const U_KG    = '20000000-0000-0000-0000-000000000101';
const U_ML    = '20000000-0000-0000-0000-000000000102';
const U_L     = '20000000-0000-0000-0000-000000000103';
const U_CAN   = '20000000-0000-0000-0000-000000000104';
const U_PIECE = '20000000-0000-0000-0000-000000000105';

function unitIdForCode(code) {
  switch (code) {
    case 'g': return U_GRAM;
    case 'kg': return U_KG;
    case 'ml': return U_ML;
    case 'l': return U_L;
    case 'lon': return U_CAN;
    case 'qua': return U_PIECE;
    default: return U_GRAM;
  }
}

// Inventory Ingredients (unitCost is VND per BaseUnit!)
const ING = [
  { id: '20000000-0000-0000-0000-000000000031', code: 'RICE',        name: 'Gạo ST25',             unit: 'g',   low: 5000,  unitCost: 35,   weeklyQty: 35000 },
  { id: '20000000-0000-0000-0000-000000000032', code: 'BEEF',        name: 'Thịt bò Úc tươi',      unit: 'g',   low: 4000,  unitCost: 320,  weeklyQty: 36000 },
  { id: '20000000-0000-0000-0000-000000000033', code: 'PORK',        name: 'Thịt ba chỉ heo',      unit: 'g',   low: 4000,  unitCost: 145,  weeklyQty: 36000 },
  { id: '20000000-0000-0000-0000-000000000034', code: 'CHICKEN',     name: 'Gà ta làm sạch',       unit: 'g',   low: 4000,  unitCost: 135,  weeklyQty: 32000 },
  { id: '20000000-0000-0000-0000-000000000035', code: 'SHRIMP',      name: 'Tôm sú tươi',          unit: 'g',   low: 3000,  unitCost: 290,  weeklyQty: 26000 },
  { id: '20000000-0000-0000-0000-000000000036', code: 'NOODLE',      name: 'Bún phở tươi',         unit: 'g',   low: 5000,  unitCost: 22,   weeklyQty: 55000 },
  { id: '20000000-0000-0000-0000-000000000037', code: 'VEG',         name: 'Rau sống & củ quả',    unit: 'g',   low: 6000,  unitCost: 40,   weeklyQty: 32000 },
  { id: '20000000-0000-0000-0000-000000000038', code: 'HOTPOT_BASE', name: 'Cốt nước dùng lẩu',    unit: 'g',   low: 2000,  unitCost: 90,   weeklyQty: 18000 },
  { id: '20000000-0000-0000-0000-000000000039', code: 'LOTUS_SEED',  name: 'Hạt sen Huế',          unit: 'g',   low: 1500,  unitCost: 160,  weeklyQty: 12000 },
  { id: '20000000-0000-0000-0000-00000000003A', code: 'TEA_LEAF',    name: 'Trà búp xanh',         unit: 'g',   low: 1000,  unitCost: 180,  weeklyQty: 1100 },
  { id: '20000000-0000-0000-0000-00000000003B', code: 'MILK',        name: 'Sữa tươi thanh trùng', unit: 'ml',  low: 3000,  unitCost: 38,   weeklyQty: 26000 },
  { id: '20000000-0000-0000-0000-00000000003C', code: 'COCA',        name: 'Coca/Pepsi lon 330ml', unit: 'lon', low: 40,    unitCost: 8500, weeklyQty: 260 },
];
const ING_BY_ID = Object.fromEntries(ING.map(i => [i.id, i]));

// Catalog Categories
const CAT_APPETIZER = '20000000-0000-0000-0000-000000000040';
const CAT_MAIN      = '20000000-0000-0000-0000-000000000041';
const CAT_HOTPOT    = '20000000-0000-0000-0000-000000000042';
const CAT_DESSERT   = '20000000-0000-0000-0000-000000000043';
const CAT_DRINK     = '20000000-0000-0000-0000-000000000044';

// Catalog Items (note: ing unit matches ING[x].unit!)
const DISH_IMAGES = {
  APPETIZER: 'https://images.unsplash.com/photo-1512621776951-a57141f2eefd',
  FRIED:     'https://images.unsplash.com/photo-1467003909585-2f8a72700288',
  NOODLE:    'https://images.unsplash.com/photo-1546069901-ba9599a7e63c',
  RICE_BEEF: 'https://images.unsplash.com/photo-1432139555190-58524dae6a55',
  HOTPOT:    'https://images.unsplash.com/photo-1540420773420-3366772f4999',
  DESSERT:   'https://images.unsplash.com/photo-1488477181946-6428a0291777',
  DRINK:     'https://images.unsplash.com/photo-1613478223719-2ab802602423',
};

const ITEMS = [
  { id: '20000000-0000-0000-0000-000000000051', cat: CAT_APPETIZER, code: 'APP-01', name: 'Gỏi cuốn tôm thịt (3 cuốn)', price: 45000, ks: KS_COLD, chef: U_K1, prep: 10, image: DISH_IMAGES.APPETIZER, ings: [{ ing: ING[4].id, qty: 60 }, { ing: ING[2].id, qty: 50 }, { ing: ING[6].id, qty: 50 }] },
  { id: '20000000-0000-0000-0000-000000000052', cat: CAT_APPETIZER, code: 'APP-02', name: 'Nem rán Hà Nội giòn rụm', price: 55000, ks: KS_HOT, chef: U_K1, prep: 15, image: DISH_IMAGES.FRIED, ings: [{ ing: ING[2].id, qty: 80 }, { ing: ING[6].id, qty: 40 }] },
  { id: '20000000-0000-0000-0000-000000000053', cat: CAT_MAIN,      code: 'PHO-01', name: 'Phở bò tái lăn đặc biệt', price: 65000, ks: KS_HOT, chef: U_K1, prep: 12, image: DISH_IMAGES.NOODLE, ings: [{ ing: ING[1].id, qty: 120 }, { ing: ING[5].id, qty: 180 }, { ing: ING[6].id, qty: 30 }] },
  { id: '20000000-0000-0000-0000-000000000054', cat: CAT_MAIN,      code: 'BUN-01', name: 'Bún chả nướng than hoa', price: 60000, ks: KS_HOT, chef: U_K1, prep: 15, image: DISH_IMAGES.NOODLE, ings: [{ ing: ING[2].id, qty: 130 }, { ing: ING[5].id, qty: 180 }, { ing: ING[6].id, qty: 50 }] },
  { id: '20000000-0000-0000-0000-000000000055', cat: CAT_MAIN,      code: 'COM-01', name: 'Cơm sườn nướng mật ong', price: 55000, ks: KS_HOT, chef: U_K1, prep: 12, image: DISH_IMAGES.RICE_BEEF, ings: [{ ing: ING[0].id, qty: 150 }, { ing: ING[2].id, qty: 140 }] },
  { id: '20000000-0000-0000-0000-000000000056', cat: CAT_MAIN,      code: 'BO-01',  name: 'Bò lúc lắc khoai tây', price: 85000, ks: KS_HOT, chef: U_K1, prep: 15, image: DISH_IMAGES.RICE_BEEF, ings: [{ ing: ING[1].id, qty: 150 }, { ing: ING[6].id, qty: 80 }] },
  { id: '20000000-0000-0000-0000-000000000057', cat: CAT_HOTPOT,    code: 'LAU-01', name: 'Lẩu Thái hải sản chua cay', price: 299000, ks: KS_HOT, chef: U_K1, prep: 20, image: DISH_IMAGES.HOTPOT, ings: [{ ing: ING[4].id, qty: 250 }, { ing: ING[1].id, qty: 150 }, { ing: ING[7].id, qty: 100 }, { ing: ING[5].id, qty: 250 }] },
  { id: '20000000-0000-0000-0000-000000000058', cat: CAT_HOTPOT,    code: 'LAU-02', name: 'Lẩu gà lá é Tao Ngộ', price: 259000, ks: KS_HOT, chef: U_K1, prep: 20, image: DISH_IMAGES.HOTPOT, ings: [{ ing: ING[3].id, qty: 500 }, { ing: ING[6].id, qty: 150 }, { ing: ING[5].id, qty: 250 }] },
  { id: '20000000-0000-0000-0000-000000000059', cat: CAT_DESSERT,   code: 'DES-01', name: 'Chè hạt sen long nhãn', price: 35000, ks: KS_BAR, chef: U_K2, prep: 5, image: DISH_IMAGES.DESSERT, ings: [{ ing: ING[8].id, qty: 50 }] },
  { id: '20000000-0000-0000-0000-00000000005A', cat: CAT_DESSERT,   code: 'DES-02', name: 'Kem dừa Côn Đảo', price: 35000, ks: KS_BAR, chef: U_K2, prep: 5, image: DISH_IMAGES.DESSERT, ings: [{ ing: ING[10].id, qty: 80 }] },
  { id: '20000000-0000-0000-0000-00000000005B', cat: CAT_DRINK,     code: 'DRK-01', name: 'Trà sen vàng kem cheese', price: 40000, ks: KS_BAR, chef: U_K2, prep: 5, image: DISH_IMAGES.DRINK, ings: [{ ing: ING[9].id, qty: 10 }, { ing: ING[8].id, qty: 20 }, { ing: ING[10].id, qty: 50 }] },
  { id: '20000000-0000-0000-0000-00000000005C', cat: CAT_DRINK,     code: 'DRK-02', name: 'Trà đào cam sả thanh nhiệt', price: 35000, ks: KS_BAR, chef: U_K2, prep: 5, image: DISH_IMAGES.DRINK, ings: [{ ing: ING[9].id, qty: 10 }] },
  { id: '20000000-0000-0000-0000-00000000005D', cat: CAT_DRINK,     code: 'DRK-03', name: 'Cà phê sữa đá Sài Gòn', price: 28000, ks: KS_BAR, chef: U_K2, prep: 5, image: DISH_IMAGES.DRINK, ings: [{ ing: ING[10].id, qty: 40 }] },
  { id: '20000000-0000-0000-0000-00000000005E', cat: CAT_DRINK,     code: 'DRK-04', name: 'Nước ngọt Coca Cola lon', price: 18000, ks: KS_BAR, chef: U_K2, prep: 2, image: DISH_IMAGES.DRINK, ings: [{ ing: ING[11].id, qty: 1 }] },
];

// Option Groups & Options
const OG_TOPPING = '20000000-0000-0000-0000-000000000071';
const OG_SUGAR   = '20000000-0000-0000-0000-000000000072';
const OG_ICE     = '20000000-0000-0000-0000-000000000073';

const OPTIONS = [
  { id: '20000000-0000-0000-0000-000000000081', og: OG_TOPPING, name: 'Thêm thịt bò tươi', price: 25000, ings: [{ ing: ING[1].id, qty: 50 }] },
  { id: '20000000-0000-0000-0000-000000000082', og: OG_TOPPING, name: 'Thêm cơm trắng',     price: 10000, ings: [{ ing: ING[0].id, qty: 120 }] },
  { id: '20000000-0000-0000-0000-000000000083', og: OG_TOPPING, name: 'Thêm bún tươi',      price: 10000, ings: [{ ing: ING[5].id, qty: 120 }] },
  { id: '20000000-0000-0000-0000-000000000084', og: OG_TOPPING, name: 'Thêm chả nướng',     price: 15000, ings: [{ ing: ING[2].id, qty: 60 }] },
  { id: '20000000-0000-0000-0000-000000000085', og: OG_SUGAR,   name: '100% đường (chuẩn)', price: 0, ings: [] },
  { id: '20000000-0000-0000-0000-000000000086', og: OG_SUGAR,   name: '50% đường (ít ngọt)', price: 0, ings: [] },
  { id: '20000000-0000-0000-0000-000000000087', og: OG_SUGAR,   name: 'Không đường',        price: 0, ings: [] },
  { id: '20000000-0000-0000-0000-000000000088', og: OG_ICE,     name: 'Bình thường (nhiều đá)', price: 0, ings: [] },
  { id: '20000000-0000-0000-0000-000000000089', og: OG_ICE,     name: 'Ít đá',            price: 0, ings: [] },
  { id: '20000000-0000-0000-0000-00000000008A', og: OG_ICE,     name: 'Không đá',         price: 0, ings: [] },
];

// Billing Config
const CASH_REG_ID    = '40000000-0000-0000-0000-000000000001';
const TAX_POLICY_ID  = '40000000-0000-0000-0000-000000000002';
const PROMO_1_ID     = '40000000-0000-0000-0000-000000000011'; // Giảm 10% đơn >= 200k
const PROMO_2_ID     = '40000000-0000-0000-0000-000000000012'; // Giảm 20k cho món chính
const VOUCHER_1_ID   = '40000000-0000-0000-0000-000000000021'; // SENVIET2026 (50k)
const VOUCHER_2_ID   = '40000000-0000-0000-0000-000000000022'; // VIPMEMBER (100k)
const VOUCHER_3_ID   = '40000000-0000-0000-0000-000000000023'; // FREESHIP (30k)

// Database Collections
const db_identity = {
  Role: [], User: [], UserSession: [], AuditLog: [],
  Notification: [], NotificationRecipient: [], Announcement: [],
  NotificationSetting: [], StaffTransfer: []
};
const db_restaurant = {
  Restaurant: [], Area: [], OpeningHour: [], Table: [],
  RestaurantStaff: [], Qr: [], Reservation: [], ReservationTable: [],
  TableSession: [], SessionTable: [], GuestAccess: [], ServiceRequest: [],
  StaffTransferReceipt: [], TableTransferSession: [], RestaurantRegistration: [], NotificationOutbox: []
};
const db_catalog = {
  Category: [], Item: [], Price: [], OptionGroup: [],
  Option: [], ItemOptionGroup: [], RecipeVersion: [],
  RecipeIngredient: [], RecipeMedia: []
};
const db_inventory = {
  Unit: [], Ingredient: [], IngredientUnit: [],
  GoodsReceipt: [], GoodsReceiptItem: [], StockIssue: [],
  Stocktake: [], StocktakeItem: [], StockMovement: []
};
const db_ordering = {
  KitchenStation: [], KitchenAssignment: [],
  Cart: [], CartItem: [], CartItemOption: [], CheckoutLock: [],
  Order: [], OrderItem: [], OrderItemOption: [],
  KitchenTask: [], Event: [], ServiceRecord: [],
  CancellationRequest: [], TableTransfer: [], NotificationOutbox: []
};
const db_customer = {
  LoyaltyTier: [], LoyaltyPolicy: [], Customer: [],
  LoyaltyEntry: [], PointReservation: [],
  FeedbackAccess: [], Feedback: [], FeedbackItem: []
};
const db_billing = {
  PaymentMethod: [], PaymentProviderConfig: [], DiscountLimit: [],
  TaxFeePolicy: [], Promotion: [], PromotionTarget: [], Voucher: [],
  CashRegister: [], CashShift: [], ShiftReport: [],
  Bill: [], BillLine: [], BillCheckout: [], BillAdjustment: [],
  Payment: [], CashMovement: [], CashHandover: [],
  OnlinePayments: [], PaymentWebhook: [], ReceiptPrint: [],
  ElectronicInvoice: [], VoucherRedemption: [], NotificationOutbox: []
};

// ----------------------------------------------------
// POPULATE STATIC MASTER DATA
// ----------------------------------------------------
[
  { RoleId: 'admin', RoleName: 'Quản trị viên', Description: 'Quản trị toàn quyền hệ thống' },
  { RoleId: 'manager', RoleName: 'Quản lý', Description: 'Quản lý vận hành nhà hàng' },
  { RoleId: 'waiter', RoleName: 'Nhân viên phục vụ', Description: 'Phục vụ bàn và đón tiếp khách' },
  { RoleId: 'cashier', RoleName: 'Thu ngân', Description: 'Quản lý ca thanh toán và sổ quỹ' },
  { RoleId: 'kitchen', RoleName: 'Nhân viên bếp', Description: 'Chế biến món ăn và đồ uống' },
  { RoleId: 'inventory', RoleName: 'Thủ kho', Description: 'Quản lý nhập xuất kiểm kê kho' },
  { RoleId: 'customer', RoleName: 'Khách hàng', Description: 'Khách hàng đặt món online' },
  { RoleId: 'platform_admin', RoleName: 'Quản trị nền tảng', Description: 'Quản trị hệ thống đa chi nhánh' }
].forEach(r => db_identity.Role.push(r));

[
  { UserId: U_ADMIN, RoleId: 'admin', UserName: 'admin', Email: 'admin@sen-viet.test', PhoneNumber: '0900000001', FullName: 'Nguyễn Văn Minh (Admin)', AvatarUrl: 'https://images.unsplash.com/photo-1534528741775-53994a69daeb', PasswordHash: PWD_HASH, IsActive: true, CreatedAt: '2026-01-01 00:00:00', UpdatedAt: null, RestaurantId: R1_ID, ProvisioningPending: false },
  { UserId: U_MGR,   RoleId: 'manager', UserName: 'manager', Email: 'manager@sen-viet.test', PhoneNumber: '0900000002', FullName: 'Trần Thị Thu (Quản lý)', AvatarUrl: 'https://images.unsplash.com/photo-1544005313-94ddf0286df2', PasswordHash: PWD_HASH, IsActive: true, CreatedAt: '2026-01-01 00:00:00', UpdatedAt: null, RestaurantId: R1_ID, ProvisioningPending: false },
  { UserId: U_W1,    RoleId: 'waiter', UserName: 'waiter1', Email: 'waiter1@sen-viet.test', PhoneNumber: '0900000003', FullName: 'Lê Hoàng Long (Phục vụ 1)', AvatarUrl: null, PasswordHash: PWD_HASH, IsActive: true, CreatedAt: '2026-01-01 00:00:00', UpdatedAt: null, RestaurantId: R1_ID, ProvisioningPending: false },
  { UserId: U_W2,    RoleId: 'waiter', UserName: 'waiter2', Email: 'waiter2@sen-viet.test', PhoneNumber: '0900000013', FullName: 'Vũ Quốc Bảo (Phục vụ 2)', AvatarUrl: null, PasswordHash: PWD_HASH, IsActive: true, CreatedAt: '2026-01-01 00:00:00', UpdatedAt: null, RestaurantId: R1_ID, ProvisioningPending: false },
  { UserId: U_C1,    RoleId: 'cashier', UserName: 'cashier1', Email: 'cashier1@sen-viet.test', PhoneNumber: '0900000004', FullName: 'Nguyễn Mai Anh (Thu ngân 1)', AvatarUrl: null, PasswordHash: PWD_HASH, IsActive: true, CreatedAt: '2026-01-01 00:00:00', UpdatedAt: null, RestaurantId: R1_ID, ProvisioningPending: false },
  { UserId: U_C2,    RoleId: 'cashier', UserName: 'cashier2', Email: 'cashier2@sen-viet.test', PhoneNumber: '0900000014', FullName: 'Đặng Thùy Linh (Thu ngân 2)', AvatarUrl: null, PasswordHash: PWD_HASH, IsActive: true, CreatedAt: '2026-01-01 00:00:00', UpdatedAt: null, RestaurantId: R1_ID, ProvisioningPending: false },
  { UserId: U_K1,    RoleId: 'kitchen', UserName: 'kitchen_hot', Email: 'kitchen1@sen-viet.test', PhoneNumber: '0900000005', FullName: 'Phạm Đức Thành (Bếp nóng 1)', AvatarUrl: null, PasswordHash: PWD_HASH, IsActive: true, CreatedAt: '2026-01-01 00:00:00', UpdatedAt: null, RestaurantId: R1_ID, ProvisioningPending: false },
  { UserId: U_K3,    RoleId: 'kitchen', UserName: 'kitchen_hot2', Email: 'kitchen3@sen-viet.test', PhoneNumber: '0900000016', FullName: 'Nguyễn Minh Tuấn (Bếp nóng 2)', AvatarUrl: null, PasswordHash: PWD_HASH, IsActive: true, CreatedAt: '2026-01-01 00:00:00', UpdatedAt: null, RestaurantId: R1_ID, ProvisioningPending: false },
  { UserId: U_K4,    RoleId: 'kitchen', UserName: 'kitchen_hot3', Email: 'kitchen4@sen-viet.test', PhoneNumber: '0900000017', FullName: 'Trần Quốc Việt (Bếp nóng 3)', AvatarUrl: null, PasswordHash: PWD_HASH, IsActive: true, CreatedAt: '2026-01-01 00:00:00', UpdatedAt: null, RestaurantId: R1_ID, ProvisioningPending: false },
  { UserId: U_K2,    RoleId: 'kitchen', UserName: 'kitchen_bar', Email: 'kitchen2@sen-viet.test', PhoneNumber: '0900000015', FullName: 'Hoàng Kim Ngân (Pha chế 1)', AvatarUrl: null, PasswordHash: PWD_HASH, IsActive: true, CreatedAt: '2026-01-01 00:00:00', UpdatedAt: null, RestaurantId: R1_ID, ProvisioningPending: false },
  { UserId: U_K5,    RoleId: 'kitchen', UserName: 'kitchen_bar2', Email: 'kitchen5@sen-viet.test', PhoneNumber: '0900000018', FullName: 'Lê Bảo Ngọc (Pha chế 2)', AvatarUrl: null, PasswordHash: PWD_HASH, IsActive: true, CreatedAt: '2026-01-01 00:00:00', UpdatedAt: null, RestaurantId: R1_ID, ProvisioningPending: false },
  { UserId: U_K6,    RoleId: 'kitchen', UserName: 'kitchen_cold1', Email: 'kitchen6@sen-viet.test', PhoneNumber: '0900000019', FullName: 'Vũ Hải Yến (Bếp nguội 1)', AvatarUrl: null, PasswordHash: PWD_HASH, IsActive: true, CreatedAt: '2026-01-01 00:00:00', UpdatedAt: null, RestaurantId: R1_ID, ProvisioningPending: false },
  { UserId: U_K7,    RoleId: 'kitchen', UserName: 'kitchen_cold2', Email: 'kitchen7@sen-viet.test', PhoneNumber: '0900000020', FullName: 'Đỗ Anh Khoa (Bếp nguội 2)', AvatarUrl: null, PasswordHash: PWD_HASH, IsActive: true, CreatedAt: '2026-01-01 00:00:00', UpdatedAt: null, RestaurantId: R1_ID, ProvisioningPending: false },
  { UserId: U_INV,   RoleId: 'inventory', UserName: 'inventory', Email: 'inventory@sen-viet.test', PhoneNumber: '0900000006', FullName: 'Bùi Tuấn Kiệt (Thủ kho)', AvatarUrl: null, PasswordHash: PWD_HASH, IsActive: true, CreatedAt: '2026-01-01 00:00:00', UpdatedAt: null, RestaurantId: R1_ID, ProvisioningPending: false },
  { UserId: U_PLT,   RoleId: 'platform_admin', UserName: 'platform-admin', Email: 'platform-admin@sen-viet.test', PhoneNumber: '0900000007', FullName: 'Quản trị Nền tảng Sen Việt', AvatarUrl: null, PasswordHash: PWD_HASH, IsActive: true, CreatedAt: '2026-01-01 00:00:00', UpdatedAt: null, RestaurantId: null, ProvisioningPending: false }
].forEach(u => db_identity.User.push(u));

U_CUST.forEach((c, idx) => {
  db_identity.User.push({
    UserId: c.id,
    RoleId: 'customer',
    UserName: `cust_${idx + 1}`,
    Email: c.email,
    PhoneNumber: c.phone,
    FullName: c.name,
    AvatarUrl: null,
    PasswordHash: PWD_HASH,
    IsActive: true,
    CreatedAt: '2026-01-01 00:00:00',
    UpdatedAt: null,
    RestaurantId: R1_ID,
    ProvisioningPending: false
  });
});

['OrderCreated', 'LowStockAlert', 'ShiftClosed', 'ServiceRequestCall', 'CancellationRequested'].forEach(t => {
  db_identity.NotificationSetting.push({ RestaurantId: R1_ID, Type: t, Enabled: true });
});

// Restaurants
db_restaurant.Restaurant.push(
  { RestaurantId: R1_ID, RestaurantName: 'Sen Việt', TaxCode: '0109876543', Address: 'Số 18 Tràng Tiền, Quận Hoàn Kiếm, Hà Nội', Hotline: '02439876543', LogoUrl: 'https://images.unsplash.com/photo-1517248135467-4c7edcad34c4', TimeZone: 'Asia/Ho_Chi_Minh', Latitude: 21.0245, Longitude: 105.8542 },
);

db_restaurant.Area.push(
  { AreaId: AREA_MAIN,   RestaurantId: R1_ID, AreaCode: 'MAIN',   AreaName: 'Tầng 1 - Sảnh chính',   ServiceType: 'DineIn', SpaceType: 'Indoor',  IsActive: true },
  { AreaId: AREA_VIP,    RestaurantId: R1_ID, AreaCode: 'VIP',    AreaName: 'Tầng 2 - Phòng VIP',    ServiceType: 'DineIn', SpaceType: 'Indoor',  IsActive: true },
  { AreaId: AREA_GARDEN, RestaurantId: R1_ID, AreaCode: 'GARDEN', AreaName: 'Sân vườn ngoài trời',   ServiceType: 'DineIn', SpaceType: 'Outdoor', IsActive: true },
);

TABLES.forEach((t, index) => {
  db_restaurant.Table.push({
    TableId: t.id,
    AreaId: t.area,
    TableCode: t.code,
    Capacity: t.cap,
    PositionX: t.x,
    PositionY: t.y,
    IsActive: true,
    CleaningStatus: 'Clean'
  });
  const qrToken = sha256Hex(`SENVIET_DEMO_QR_${t.code}`).toUpperCase();
  db_restaurant.Qr.push({
    QrId: uuid('20000000-0000-0000-0001-', index + 1),
    TableId: t.id,
    TokenHash: sha256Hex(qrToken),
    CreatedAt: '2026-01-01 00:00:00',
    RevokedAt: null,
    ImageUrl: null
  });
});

[U_ADMIN, U_MGR, U_W1, U_W2, U_C1, U_C2, U_K1, U_K2, U_K3, U_K4, U_K5, U_K6, U_K7, U_INV].forEach(uid => {
  db_restaurant.RestaurantStaff.push({ RestaurantId: R1_ID, UserIdRef: uid, IsActive: true });
});

for (let d = 0; d <= 6; d++) {
  db_restaurant.OpeningHour.push({
    OpeningHourId: uuid('20000000-0000-0000-0002-', d + 1),
    RestaurantId: R1_ID,
    DayOfWeek: d,
    OpenAt: '08:00:00',
    CloseAt: '22:30:00'
  });

}

// Catalog Master
db_catalog.Category.push(
  { CategoryId: CAT_APPETIZER, CategoryCode: 'APPETIZER', CategoryName: 'Khai vị đặc sắc',         IsActive: true, RestaurantId: R1_ID },
  { CategoryId: CAT_MAIN,      CategoryCode: 'MAIN',      CategoryName: 'Món chính truyền thống',  IsActive: true, RestaurantId: R1_ID },
  { CategoryId: CAT_HOTPOT,    CategoryCode: 'HOTPOT',    CategoryName: 'Lẩu & Đặc sản Sen Việt',  IsActive: true, RestaurantId: R1_ID },
  { CategoryId: CAT_DESSERT,   CategoryCode: 'DESSERT',   CategoryName: 'Tráng miệng thanh tao',   IsActive: true, RestaurantId: R1_ID },
  { CategoryId: CAT_DRINK,     CategoryCode: 'DRINK',     CategoryName: 'Đồ uống & Trà hoa quả',   IsActive: true, RestaurantId: R1_ID }
);

let recipeIngSeq = 1;
ITEMS.forEach((it, idx) => {
  db_catalog.Item.push({
    ItemId: it.id,
    CategoryId: it.cat,
    ItemCode: it.code,
    ItemName: it.name,
    Description: `Món ngon tinh hoa ẩm thực Sen Việt - ${it.name}`,
    ImageUrl: it.image,
    Availability: 'Available',
    KitchenStationRef: it.ks,
    PreparationTimeMinutes: it.prep,
    RestaurantRef: R1_ID
  });

  db_catalog.Price.push({
    PriceId: uuid('20000000-0000-0000-0003-', idx + 1),
    ItemId: it.id,
    Channel: 'AllChannels',
    Amount: it.price,
    EffectiveFrom: '2026-01-01 00:00:00',
    EffectiveTo: null,
    DailyStart: null,
    DailyEnd: null,
    RestaurantId: R1_ID
  });

  const recipeVerId = uuid('20000000-0000-0000-0004-', idx + 1);
  db_catalog.RecipeVersion.push({
    RecipeVersionId: recipeVerId,
    ItemId: it.id,
    OptionId: null,
    Version: 1,
    EffectiveFrom: '2026-01-01 00:00:00',
    EffectiveTo: null,
    Instructions: `Chế biến ${it.name} theo đúng tiêu chuẩn công thức nhà hàng.`,
    RestaurantId: R1_ID
  });

  it.ings.forEach(ing => {
    const ingMaster = ING_BY_ID[ing.ing];
    db_catalog.RecipeIngredient.push({
      RecipeIngredientId: uuid('20000000-0000-0000-0005-', recipeIngSeq++),
      RecipeVersionId: recipeVerId,
      IngredientRef: ing.ing,
      UnitRef: unitIdForCode(ingMaster.unit),
      Quantity: ing.qty,
      BaseQuantitySnapshot: ing.qty,
      ConversionFactorSnapshot: 1,
      RestaurantId: R1_ID
    });
  });

  db_catalog.RecipeMedia.push({
    RecipeMediaId: uuid('20000000-0000-0000-0006-', idx + 1),
    RecipeVersionId: recipeVerId,
    MediaType: 'image',
    Url: it.image,
    DisplayOrder: 1,
    RestaurantId: R1_ID
  });
});

db_catalog.OptionGroup.push(
  { OptionGroupId: OG_TOPPING, OptionGroupName: 'Món ăn kèm & Topping thêm', RestaurantId: R1_ID },
  { OptionGroupId: OG_SUGAR,   OptionGroupName: 'Độ ngọt (Mức đường)',        RestaurantId: R1_ID },
  { OptionGroupId: OG_ICE,     OptionGroupName: 'Lượng đá lạnh',              RestaurantId: R1_ID }
);

OPTIONS.forEach((opt, idx) => {
  db_catalog.Option.push({
    OptionId: opt.id,
    OptionGroupId: opt.og,
    OptionName: opt.name,
    ExtraPrice: opt.price,
    Availability: 'Available',
    RestaurantId: R1_ID
  });

  if (opt.ings.length > 0) {
    const rVerId = uuid('20000000-0000-0000-0007-', idx + 1);
    db_catalog.RecipeVersion.push({
      RecipeVersionId: rVerId,
      ItemId: null,
      OptionId: opt.id,
      Version: 1,
      EffectiveFrom: '2026-01-01 00:00:00',
      EffectiveTo: null,
      Instructions: `Chuẩn bị topping thêm: ${opt.name}`,
      RestaurantId: R1_ID
    });
    opt.ings.forEach(ing => {
      const ingMaster = ING_BY_ID[ing.ing];
      db_catalog.RecipeIngredient.push({
        RecipeIngredientId: uuid('20000000-0000-0000-0005-', recipeIngSeq++),
        RecipeVersionId: rVerId,
        IngredientRef: ing.ing,
        UnitRef: unitIdForCode(ingMaster.unit),
        Quantity: ing.qty,
        BaseQuantitySnapshot: ing.qty,
        ConversionFactorSnapshot: 1,
        RestaurantId: R1_ID
      });
    });
  }
});

ITEMS.forEach(it => {
  if (it.cat === CAT_MAIN) {
    db_catalog.ItemOptionGroup.push({
      ItemId: it.id, OptionGroupId: OG_TOPPING, MinSelection: 0, MaxSelection: 2, RestaurantId: R1_ID
    });
  } else if (it.cat === CAT_DRINK && it.id !== ITEMS[13].id) {
    db_catalog.ItemOptionGroup.push(
      { ItemId: it.id, OptionGroupId: OG_SUGAR, MinSelection: 0, MaxSelection: 1, RestaurantId: R1_ID },
      { ItemId: it.id, OptionGroupId: OG_ICE,   MinSelection: 0, MaxSelection: 1, RestaurantId: R1_ID }
    );
  }
});

// Inventory Units
db_inventory.Unit.push(
  { UnitId: U_GRAM,  Code: 'g',   Name: 'Gram',       RestaurantId: R1_ID },
  { UnitId: U_KG,    Code: 'kg',  Name: 'Kilogram',   RestaurantId: R1_ID },
  { UnitId: U_ML,    Code: 'ml',  Name: 'Milliliter', RestaurantId: R1_ID },
  { UnitId: U_L,     Code: 'l',   Name: 'Lít',        RestaurantId: R1_ID },
  { UnitId: U_CAN,   Code: 'lon', Name: 'Lon',        RestaurantId: R1_ID },
  { UnitId: U_PIECE, Code: 'qua', Name: 'Quả',        RestaurantId: R1_ID }
);

ING.forEach(ing => {
  if (ing.unit === 'g') {
    db_inventory.IngredientUnit.push({ IngredientId: ing.id, UnitId: U_KG, ConversionFactor: 1000, RestaurantId: R1_ID });
  } else if (ing.unit === 'ml') {
    db_inventory.IngredientUnit.push({ IngredientId: ing.id, UnitId: U_L,  ConversionFactor: 1000, RestaurantId: R1_ID });
  }
});

// Ordering KitchenStations & Assignments
db_ordering.KitchenStation.push(
  { KitchenStationId: KS_HOT,  KitchenStationCode: 'HOT',  KitchenStationName: 'Bếp nóng & Lẩu chính',       IsActive: true, RestaurantId: R1_ID },
  { KitchenStationId: KS_BAR,  KitchenStationCode: 'BAR',  KitchenStationName: 'Quầy pha chế & Tráng miệng', IsActive: true, RestaurantId: R1_ID },
  { KitchenStationId: KS_COLD, KitchenStationCode: 'COLD', KitchenStationName: 'Bếp nguội & Khai vị',        IsActive: true, RestaurantId: R1_ID }
);
db_ordering.KitchenAssignment.push(
  { KitchenStationId: KS_HOT,  UserRef: U_K1, RestaurantId: R1_ID },
  { KitchenStationId: KS_HOT,  UserRef: U_K3, RestaurantId: R1_ID },
  { KitchenStationId: KS_HOT,  UserRef: U_K4, RestaurantId: R1_ID },
  { KitchenStationId: KS_BAR,  UserRef: U_K2, RestaurantId: R1_ID },
  { KitchenStationId: KS_BAR,  UserRef: U_K5, RestaurantId: R1_ID },
  { KitchenStationId: KS_COLD, UserRef: U_K6, RestaurantId: R1_ID },
  { KitchenStationId: KS_COLD, UserRef: U_K7, RestaurantId: R1_ID }
);

// Customer Master (Customers pushed AFTER calculating spend & assigning matching Tiers!)
db_customer.LoyaltyTier.push(
  { LoyaltyTierId: TIER_BRONZE,  LoyaltyTierCode: 'BRONZE',  LoyaltyTierName: 'Thành viên Đồng',      RequiredSpend: 0,        DiscountPercent: 0.0,  RestaurantId: R1_ID },
  { LoyaltyTierId: TIER_SILVER,  LoyaltyTierCode: 'SILVER',  LoyaltyTierName: 'Thành viên Bạc',       RequiredSpend: 2000000,  DiscountPercent: 5.0,  RestaurantId: R1_ID },
  { LoyaltyTierId: TIER_GOLD,    LoyaltyTierCode: 'GOLD',    LoyaltyTierName: 'Thành viên Vàng',      RequiredSpend: 5000000,  DiscountPercent: 10.0, RestaurantId: R1_ID },
  { LoyaltyTierId: TIER_DIAMOND, LoyaltyTierCode: 'DIAMOND', LoyaltyTierName: 'Thành viên Kim Cương', RequiredSpend: 10000000, DiscountPercent: 15.0, RestaurantId: R1_ID }
);
db_customer.LoyaltyPolicy.push({
  PolicyId: LOYALTY_POLICY_ID,
  Version: 1,
  SpendPerPoint: 1000,
  MoneyPerRedeemedPoint: 100,
  EffectiveFrom: '2026-01-01 00:00:00',
  RestaurantId: R1_ID
});

// Billing Master
db_billing.PaymentMethod.push(
  { MethodCode: 'Cash',         IsEnabled: true },
  { MethodCode: 'BankTransfer', IsEnabled: true }
);

db_billing.DiscountLimit.push(
  { DiscountLimitId: uuid('40000000-0000-0000-0001-', 1), RoleRef: null, UserRef: U_MGR, LimitType: 'Percentage', MaximumValue: 20, EffectiveFrom: '2026-01-01 00:00:00', RestaurantId: R1_ID },
  { DiscountLimitId: uuid('40000000-0000-0000-0001-', 2), RoleRef: null, UserRef: U_C1,  LimitType: 'Percentage', MaximumValue: 10, EffectiveFrom: '2026-01-01 00:00:00', RestaurantId: R1_ID },
  { DiscountLimitId: uuid('40000000-0000-0000-0001-', 3), RoleRef: null, UserRef: U_C2,  LimitType: 'Percentage', MaximumValue: 10, EffectiveFrom: '2026-01-01 00:00:00', RestaurantId: R1_ID }
);
db_billing.TaxFeePolicy.push(
  { TaxFeePolicyId: TAX_POLICY_ID,    Version: 1, VatRate: 0.08, ServiceRate: 0.0, ServiceEnabled: false, EffectiveFrom: '2026-01-01 00:00:00', RestaurantId: R1_ID },
);
db_billing.Promotion.push(
  { PromotionId: PROMO_1_ID, PromotionName: 'Khuyến mãi Thu Đông - Giảm 10% tổng hóa đơn', DiscountType: 'Percentage',  Type: 'Order', DiscountValue: 10,    UsageLimit: 500, MinimumSpend: 200000, StartAt: '2026-10-01 00:00:00', EndAt: '2026-12-31 16:59:59', IsActive: true, RestaurantId: R1_ID },
  { PromotionId: PROMO_2_ID, PromotionName: 'Combo Trưa Vui Vẻ - Giảm 20.000đ',           DiscountType: 'FixedAmount', Type: 'Order', DiscountValue: 20000, UsageLimit: 200, MinimumSpend: 100000, StartAt: '2026-10-01 00:00:00', EndAt: '2026-12-31 16:59:59', IsActive: true, RestaurantId: R1_ID }
);
db_billing.PromotionTarget.push(
  { PromotionTargetId: uuid('40000000-0000-0000-0002-', 1), PromotionId: PROMO_1_ID, ItemRef: null, CategoryRef: null,     Role: 'AppliesTo', RequiredQuantity: 1, RestaurantId: R1_ID },
  { PromotionTargetId: uuid('40000000-0000-0000-0002-', 2), PromotionId: PROMO_2_ID, ItemRef: null, CategoryRef: CAT_MAIN, Role: 'AppliesTo', RequiredQuantity: 1, RestaurantId: R1_ID }
);
db_billing.Voucher.push(
  { VoucherId: VOUCHER_1_ID, NormalizedVoucherCode: 'SENVIET2026', DiscountType: 'FixedAmount', DiscountValue: 50000,  MaximumDiscount: 50000,  UsageLimit: 100, StartAt: '2026-10-01 00:00:00', EndAt: '2026-12-31 16:59:59', IsActive: true, RestaurantId: R1_ID },
  { VoucherId: VOUCHER_2_ID, NormalizedVoucherCode: 'VIPMEMBER',   DiscountType: 'FixedAmount', DiscountValue: 100000, MaximumDiscount: 100000, UsageLimit: 50,  StartAt: '2026-10-01 00:00:00', EndAt: '2026-12-31 16:59:59', IsActive: true, RestaurantId: R1_ID },
  { VoucherId: VOUCHER_3_ID, NormalizedVoucherCode: 'FREESHIP',    DiscountType: 'FixedAmount', DiscountValue: 30000,  MaximumDiscount: 30000,  UsageLimit: 100, StartAt: '2026-10-01 00:00:00', EndAt: '2026-12-31 16:59:59', IsActive: true, RestaurantId: R1_ID }
);
db_billing.CashRegister.push(
  { CashRegisterId: CASH_REG_ID,    RestaurantId: R1_ID, Code: 'DEFAULT' },
);

// Single restaurant: no fabricated staff transfer or uploaded registration certificates.
[
  { id: uuid('10000000-0000-0000-0009-', 1), title: 'Kế hoạch vệ sinh an toàn thực phẩm tháng 11', msg: 'Yêu cầu toàn bộ các bộ phận bếp, kho và sảnh kiểm tra kỹ hạn sử dụng và lưu mẫu thực phẩm đúng quy trình.', day: '2026-11-06', ver: 1 },
  { id: uuid('10000000-0000-0000-0009-', 2), title: 'Triển khai chương trình tri ân thành viên Sen Việt tháng 12', msg: 'Nhân viên thu ngân và phục vụ hướng dẫn khách hàng quét mã tích điểm và áp dụng voucher khi thanh toán.', day: '2026-12-01', ver: 2 }
].forEach(a => {
  db_identity.Announcement.push({
    AnnouncementId: a.id,
    RestaurantId: R1_ID,
    CreatedBy: U_MGR,
    Title: a.title,
    Message: a.msg,
    AllStaff: true,
    RecipientRoles: 'waiter,cashier,kitchen,inventory',
    Version: uuid('10000000-0000-0000-000A-', a.ver),
    CreatedAt: vnToUtc(a.day, '09:00:00'),
    SentAt: vnToUtc(a.day, '09:00:00'),
    NotificationId: null
  });
});

// ==========================================
// 2. INVENTORY FIFO LOT ENGINE
// ==========================================
const activeLots = {}; // ingredientId -> array of lot objects in FIFO order
ING.forEach(i => { activeLots[i.id] = []; });

let stockMovementSeq = 1;
let stockIssueSeq = 1;

function getIngredientBalance(ingId) {
  return round6(activeLots[ingId].reduce((acc, lot) => acc + lot.remaining, 0));
}

function receiveLot(ing, qty, expiryDate, createdUtc, grItemId, receiptCode, priceMultiplier = 1) {
  const unitPrice = round2(ing.unitCost * priceMultiplier);
  const purchaseAmount = round2(qty * unitPrice);
  const inputUnitId = ing.unit === 'g' ? U_KG : (ing.unit === 'ml' ? U_L : U_CAN);
  const factor = (ing.unit === 'g' || ing.unit === 'ml') ? 1000 : 1;
  db_inventory.GoodsReceiptItem.push({
    GoodsReceiptItemId: grItemId,
    GoodsReceiptId: currentGrId,
    IngredientId: ing.id,
    ReceivedQuantity: qty,
    ExpiryDate: expiryDate,
    InputUnitId: inputUnitId,
    InputQuantity: round6(qty / factor),
    ConversionFactorSnapshot: factor,
    PurchaseAmount: purchaseAmount,
    RestaurantId: R1_ID
  });
  db_inventory.StockMovement.push({
    StockMovementId: uuid('50000000-0000-0000-0003-', stockMovementSeq++),
    IngredientId: ing.id,
    GoodsReceiptItemId: grItemId,
    StocktakeItemId: null,
    MovementType: 'Receipt',
    QuantityChange: qty,
    CookingEventRef: null,
    KitchenTaskRef: null,
    CookingCostSnapshot: null,
    OrderItemRef: null,
    PerformedByRef: U_INV,
    Reason: receiptCode,
    CreatedAt: createdUtc,
    StockIssueId: null,
    RestaurantId: R1_ID
  });
  activeLots[ing.id].push({
    id: grItemId,
    ingredientId: ing.id,
    received: qty,
    remaining: qty,
    purchaseAmount
  });
}

// Allocate FIFO deductions from lots for cooking; returns exact total cost (decimal(18,2))
function deductCookingFifo(cookingEventId, createdUtc, taskId, orderItemId, dishName, chefUserId, reqIngredients) {
  let taskCost = 0;
  for (const req of reqIngredients) {
    let rem = req.qty;
    const lots = activeLots[req.ing];
    for (const lot of lots) {
      if (lot.remaining <= 0) continue;
      const take = round6(Math.min(rem, lot.remaining));
      if (take <= 0) continue;
      const allocCost = round8(lot.purchaseAmount * (take / lot.received));
      lot.remaining = round6(lot.remaining - take);
      rem = round6(rem - take);
      taskCost = round8(taskCost + allocCost);
      db_inventory.StockMovement.push({
        StockMovementId: uuid('50000000-0000-0000-0003-', stockMovementSeq++),
        IngredientId: req.ing,
        GoodsReceiptItemId: lot.id,
        StocktakeItemId: null,
        MovementType: 'Cooking',
        QuantityChange: -take,
        CookingEventRef: cookingEventId,
        KitchenTaskRef: taskId,
        CookingCostSnapshot: allocCost,
        OrderItemRef: orderItemId,
        PerformedByRef: chefUserId,
        Reason: `Chế biến món: ${dishName} (Vé: ${taskId})`,
        CreatedAt: createdUtc,
        StockIssueId: cookingEventId,
        RestaurantId: R1_ID
      });
      if (rem <= 0) break;
    }
    if (rem > 0.000001) {
      throw new Error(`Insufficient stock for ingredient ${req.ing} at ${createdUtc}, shortage=${rem}`);
    }
  }
  return round2(taskCost);
}

// Allocate FIFO deduction for Adjustment (stocktake) or Disposal/Issue
function deductNonCookingFifo(ingId, qtyToDeduct, movementType, createdUtc, actorRef, reason, extra = {}) {
  let rem = qtyToDeduct;
  const lots = activeLots[ingId];
  for (const lot of lots) {
    if (lot.remaining <= 0) continue;
    const take = round6(Math.min(rem, lot.remaining));
    lot.remaining = round6(lot.remaining - take);
    rem = round6(rem - take);
    db_inventory.StockMovement.push({
      StockMovementId: uuid('50000000-0000-0000-0003-', stockMovementSeq++),
      IngredientId: ingId,
      GoodsReceiptItemId: lot.id,
      StocktakeItemId: extra.stocktakeItemId || null,
      MovementType: movementType,
      QuantityChange: -take,
      CookingEventRef: null,
      KitchenTaskRef: null,
      CookingCostSnapshot: null,
      OrderItemRef: null,
      PerformedByRef: actorRef,
      Reason: reason,
      CreatedAt: createdUtc,
      StockIssueId: extra.stockIssueId || null,
      RestaurantId: R1_ID
    });
    if (rem <= 0) break;
  }
  if (rem > 0.000001) {
    throw new Error(`Insufficient stock for ${movementType} on ${ingId}: shortage=${rem}`);
  }
}

// Track current GoodsReceipt ID helper
let currentGrId = null;

// ==========================================
// 3. Reproducible 31-day operational simulation ending on DEMO_DATE
// ==========================================
const START_DATE_VN = new Date(new Date(DEMO_DATE + 'T00:00:00Z').getTime() - 31 * 86400000);
const TOTAL_DAYS = 31;

const RECEIPT_DAY_OFFSETS = [0, 7, 14, 21, 28]; // Nov 05, Nov 12, Nov 19, Nov 26, Dec 03
const STOCKTAKE_OFFSETS   = [13, 26];           // Nov 18, Dec 01
const DISPOSAL_OFFSETS    = [9, 23];            // Nov 14, Nov 28

let orderGlobalIndex = 1;
let billGlobalIndex = 1;
let sessionGlobalIndex = 1;
let feedbackGlobalIndex = 1;
let taskGlobalIndex = 1;
let eventGlobalIndex = 1;
let reservationGlobalIndex = 1;
let onlineOrderCodeSeq = 26120000001;
let dineInOrderCodeSeq = 26110000001;

// Hold references for a clean mid-month split TableTransfer on Day 4 morning
let splitSourceSessionId = null;

for (let dayOffset = 0; dayOffset < TOTAL_DAYS; dayOffset++) {
  const curDay = new Date(START_DATE_VN.getTime() + dayOffset * 86400000);
  const dayStr = fmtDateOnly(curDay);
  const compactDay = dayStr.replace(/-/g, '');
  const isLastDay = dayOffset === TOTAL_DAYS - 1;

  // 3.1. Goods Receipt at 08:15 VN on scheduled receipt days
  const receiptIdx = RECEIPT_DAY_OFFSETS.indexOf(dayOffset);
  if (receiptIdx !== -1) {
    const grUtc = vnToUtc(dayStr, '08:15:00');
    currentGrId = uuid('50000000-0000-0000-0001-', receiptIdx + 1);
    const receiptCode = `GR-${compactDay}-0${receiptIdx + 1}`;
    db_inventory.GoodsReceipt.push({
      GoodsReceiptId: currentGrId,
      ReceiptCode: receiptCode,
      Status: 'Confirmed',
      CreatedByRef: U_INV,
      CreatedAt: grUtc,
      ConfirmAt: grUtc,
      Note: `Nhập nguyên liệu định kỳ đợt ${receiptIdx + 1} (${dayStr})`,
      RestaurantId: R1_ID
    });

    // Slight realistic batch price fluctuation (+/- 3%), and staggered expiry dates (>= 2026-12-05)
    const expiryDate = receiptIdx === 0
      ? fmtDateOnly(new Date(new Date(DEMO_DATE).getTime() + 5 * 86400000)) // oldest remaining lots expire soon within 5 days (ExpiringSoon)
      : fmtDateOnly(new Date(new Date(DEMO_DATE).getTime() + (receiptIdx <= 2 ? 60 : 120) * 86400000));

    ING.forEach((ing, iIdx) => {
      const lotId = uuid('50000000-0000-0000-0002-', receiptIdx * 20 + iIdx + 1);
      // On last receipt for TEA_LEAF, keep small batch so TEA_LEAF ends slightly below threshold (LowStock demo)
      const qty = (receiptIdx === 4 && ing.code === 'TEA_LEAF') ? 100 : ing.weeklyQty;
      const mult = receiptIdx % 2 === 0 ? 1 : 1.03;
      receiveLot(ing, qty, expiryDate, grUtc, lotId, receiptCode, mult);
    });
  }

  // 3.2. Shifts (Morning: Closed; Evening: Closed on days 0..29, Active on day 30)
  const mShiftId = uuid('60000000-0000-0000-0001-', dayOffset * 2 + 1);
  const mOpenUtc  = vnToUtc(dayStr, '08:00:00');
  const mCloseUtc = vnToUtc(dayStr, '15:30:00');
  db_billing.CashShift.push({
    CashShiftId: mShiftId,
    CashRegisterId: CASH_REG_ID,
    CashierUserRef: U_C1,
    OpeningCash: 1000000,
    OpenedAt: mOpenUtc,
    ClosedAt: mCloseUtc,
    Status: 'Closed',
    RestaurantId: R1_ID
  });

  const eShiftId = uuid('60000000-0000-0000-0001-', dayOffset * 2 + 2);
  const eOpenUtc  = vnToUtc(dayStr, '15:30:00');
  const eCloseUtc = vnToUtc(dayStr, '22:30:00');
  db_billing.CashShift.push({
    CashShiftId: eShiftId,
    CashRegisterId: CASH_REG_ID,
    CashierUserRef: U_C2,
    OpeningCash: 1500000,
    OpenedAt: eOpenUtc,
    ClosedAt: eCloseUtc,
    Status: 'Closed',
    RestaurantId: R1_ID
  });

  let morningCashSales = 0;
  let morningCashInOut = 0;
  let eveningCashSales = 0;
  let eveningCashInOut = 0;

  // Periodic realistic CashOut (buying ice/gas/herbs petty cash) on Mondays (dayOffset % 7 === 3)
  if (dayOffset % 7 === 3) {
    const pettyAmt = -50000;
    morningCashInOut += pettyAmt;
    db_billing.CashMovement.push({
      CashMovementId: uuid('60000000-0000-0000-0002-', dayOffset * 4 + 1),
      CashShiftId: mShiftId,
      PaymentId: null,
      Type: 'CashOut',
      SignedAmount: pettyAmt,
      Reason: 'Chi tiền mặt mua đá viên và rau gia vị phát sinh ca sáng',
      PostedAt: vnToUtc(dayStr, '10:30:00'),
      IdempotencyKey: `ManualCash:PETTY_${compactDay}`,
      RestaurantId: R1_ID
    });
  }

  // 3.3. Build DineIn + Takeaway operations for the day across realistic peak & off-peak hours
  // Peak lunch: 11:00-13:30 VN | Peak dinner: 18:00-20:30 VN | Off-peak: 09:30, 14:30, 20:30
  const dineInSlots = [
    {
      openTime: '11:05:00', cookTime: '11:10:00', serveTime: '11:25:00', payTime: '11:50:00',
      shiftId: mShiftId, cashier: U_C1, waiter: U_W1,
      table: TABLES[dayOffset % 6],
      payMethod: (dayOffset % 2 === 0) ? 'Cash' : 'BankTransfer',
      withPromo: (dayOffset % 4 === 0),
      withRedeemPoints: (dayOffset % 10 === 5)
    },
    {
      openTime: '11:55:00', cookTime: '12:00:00', serveTime: '12:18:00', payTime: '12:45:00',
      shiftId: mShiftId, cashier: U_C1, waiter: U_W2,
      table: TABLES[(dayOffset + 1) % 6],
      payMethod: (dayOffset % 2 === 1) ? 'Cash' : 'BankTransfer',
      withPromo: (dayOffset % 6 === 0),
      withRedeemPoints: false
    },
    {
      openTime: '18:05:00', cookTime: '18:10:00', serveTime: '18:28:00', payTime: '18:55:00',
      shiftId: eShiftId, cashier: U_C2, waiter: U_W2,
      table: TABLES[(dayOffset + 3) % 10],
      payMethod: (dayOffset % 2 === 1) ? 'Cash' : 'BankTransfer',
      withPromo: (dayOffset % 5 === 1),
      withRedeemPoints: false
    },
    {
      openTime: '19:00:00', cookTime: '19:06:00', serveTime: '19:22:00', payTime: '19:50:00',
      shiftId: eShiftId, cashier: U_C2, waiter: U_W1,
      table: TABLES[(dayOffset + 5) % 10],
      payMethod: (dayOffset % 2 === 0) ? 'Cash' : 'BankTransfer',
      withPromo: (dayOffset % 7 === 2),
      withRedeemPoints: false
    }
  ];

  // Add off-peak morning, afternoon, and late-dinner sessions for realistic hourly curve
  if (dayOffset % 3 === 0) {
    dineInSlots.push({
      openTime: '09:15:00', cookTime: '09:20:00', serveTime: '09:35:00', payTime: '10:05:00',
      shiftId: mShiftId, cashier: U_C1, waiter: U_W1,
      table: TABLES[(dayOffset + 2) % 6],
      payMethod: 'Cash',
      withPromo: false,
      withRedeemPoints: false
    });
  }
  if (dayOffset % 4 === 1) {
    dineInSlots.push({
      openTime: '13:30:00', cookTime: '13:35:00', serveTime: '13:50:00', payTime: '14:20:00',
      shiftId: mShiftId, cashier: U_C1, waiter: U_W2,
      table: TABLES[(dayOffset + 4) % 6],
      payMethod: 'BankTransfer',
      withPromo: false,
      withRedeemPoints: false
    });
  }
  if (dayOffset % 2 === 0 && !isLastDay) {
    dineInSlots.push({
      openTime: '19:50:00', cookTime: '19:55:00', serveTime: '20:10:00', payTime: '20:40:00',
      shiftId: eShiftId, cashier: U_C2, waiter: U_W2,
      table: TABLES[(dayOffset + 7) % 10],
      payMethod: 'BankTransfer',
      withPromo: false,
      withRedeemPoints: false
    });
  }

  // On last historical day, keep evening slots neatly inside evening shift window
  if (isLastDay) {
    dineInSlots[2].openTime  = '16:00:00';
    dineInSlots[2].cookTime  = '16:05:00';
    dineInSlots[2].serveTime = '16:25:00';
    dineInSlots[2].payTime   = '17:00:00';
    dineInSlots[2].payMethod = 'Cash';
    dineInSlots[3].openTime  = '17:10:00';
    dineInSlots[3].cookTime  = '17:15:00';
    dineInSlots[3].serveTime = '17:35:00';
    dineInSlots[3].payTime   = '18:05:00';
    dineInSlots[3].table     = TABLES[6]; // VIP01
    dineInSlots[3].payMethod = 'BankTransfer';
    dineInSlots[3].withPromo = true;
  }

  dineInSlots.forEach((slot, slotIdx) => {
    const sId = uuid('70000000-0000-0000-0001-', sessionGlobalIndex);
    const ordId = uuid('70000000-0000-0000-0002-', orderGlobalIndex);
    const billId = uuid('70000000-0000-0000-0003-', billGlobalIndex);
    const cust = (dayOffset === 15 && slotIdx === 1)
      ? CUSTOMERS[0]
      : (dayOffset === 18 && slotIdx === 1)
        ? CUSTOMERS[1]
        : ((sessionGlobalIndex % 5 === 0) ? null : CUSTOMER_POOL[(sessionGlobalIndex - 1) % CUSTOMER_POOL.length]);

    const openUtc  = vnToUtc(dayStr, slot.openTime);
    const cookUtc  = vnToUtc(dayStr, slot.cookTime);
    const serveUtc = vnToUtc(dayStr, slot.serveTime);
    const payUtc   = vnToUtc(dayStr, slot.payTime);
    const handoverCollectUtc = fmtUtcDate(new Date(vnToMs(dayStr, slot.payTime) - 60000));

    // Optional Reservation -> CheckedIn
    let resId = null;
    if (dayOffset % 3 === 0 && slotIdx === 1 && !isLastDay) {
      resId = uuid('70000000-0000-0000-0004-', reservationGlobalIndex++);
      db_restaurant.Reservation.push({
        ReservationId: resId,
        RestaurantId: R1_ID,
        RequestedAreaId: slot.table.area,
        ContactName: cust ? cust.name : 'Khách đặt bàn',
        Phone: cust ? cust.phone : '0989112233',
        PartySize: slot.table.cap,
        StartAt: vnToUtc(dayStr, '18:15:00'),
        EndAt: vnToUtc(dayStr, '20:30:00'),
        HoldUntil: vnToUtc(dayStr, '18:45:00'),
        Status: 'CheckedIn',
        ApprovedByRef: U_MGR,
        ConfirmedAt: vnToUtc(dayStr, '10:00:00'),
        CancelledAt: null,
        CancelledByRef: null,
        CustomerUserRef: cust ? cust.userRef : null
      });
      db_restaurant.ReservationTable.push({ ReservationId: resId, TableId: slot.table.id });
    }

    // TableSession (DineIn)
    db_restaurant.TableSession.push({
      TableSessionId: sId,
      ReservationId: resId,
      PartySize: Math.min(slot.table.cap, 4),
      Status: 'Closed',
      OpenedAt: openUtc,
      ClosedAt: payUtc,
      OpenedByRef: slot.waiter,
      JoinCodeHash: joinCodeHash(cust ? cust.phone.slice(-3) : '123', sId),
      JoinCodeSetAt: openUtc,
      LoyaltyCustomerRef: cust ? cust.id : null,
      PrebillPrintedAt: payUtc
    });

    // Demonstrate a realistic Split TableTransfer on Day 4 morning session
    if (dayOffset === 4 && slotIdx === 0) {
      splitSourceSessionId = sId;
    }
    const isSplitTargetDemo = (dayOffset === 4 && slotIdx === 1 && splitSourceSessionId !== null);
    if (isSplitTargetDemo) {
      const opId = uuid('70000000-0000-0000-0030-', 1);
      db_restaurant.SessionTable.push({
        SessionTableId: uuid('70000000-0000-0000-0005-', sessionGlobalIndex),
        TableSessionId: sId,
        TableId: slot.table.id,
        AssignedAt: openUtc,
        ReleasedAt: payUtc,
        ChangedByRef: slot.waiter,
        MoveReason: 'Tách món sang bàn mới theo yêu cầu khách'
      });
      db_restaurant.TableTransferSession.push({
        OperationId: opId,
        SourceSessionId: splitSourceSessionId,
        TargetSessionId: sId,
        TargetTableId: slot.table.id,
        ActorId: slot.waiter,
        RestaurantId: R1_ID,
        RequestHash: sha256Hex(`SPLIT_${opId}`),
        Mode: 'Split',
        Reason: 'Tách hóa đơn cho nhóm khách ngồi bàn riêng',
        Status: 'Completed',
        CreatedAt: openUtc,
        TargetCreated: true
      });
      db_ordering.TableTransfer.push({
        OperationId: opId,
        SourceSessionId: splitSourceSessionId,
        TargetSessionId: sId,
        TargetTableId: slot.table.id,
        ActorId: slot.waiter,
        RestaurantId: R1_ID,
        RequestHash: sha256Hex(`SPLIT_${opId}`),
        Mode: 'Split',
        Reason: 'Tách hóa đơn cho nhóm khách ngồi bàn riêng',
        Status: 'Applied',
        CreatedAt: openUtc
      });
    } else {
      db_restaurant.SessionTable.push({
        SessionTableId: uuid('70000000-0000-0000-0005-', sessionGlobalIndex),
        TableSessionId: sId,
        TableId: slot.table.id,
        AssignedAt: openUtc,
        ReleasedAt: payUtc,
        ChangedByRef: null,
        MoveReason: null
      });
    }

    const guestAccessId = uuid('70000000-0000-0000-0006-', sessionGlobalIndex);
    db_restaurant.GuestAccess.push({
      GuestAccessId: guestAccessId,
      TableSessionId: sId,
      TokenHash: sha256Hex(`GUEST_${sId}`),
      CreatedAt: openUtc,
      ExpiredAt: payUtc,
      RevokedAt: null
    });

    db_restaurant.ServiceRequest.push({
      ServiceRequestId: uuid('70000000-0000-0000-0007-', sessionGlobalIndex),
      TableSessionId: sId,
      Type: 'Payment',
      Status: 'Completed',
      RequestedAt: handoverCollectUtc,
      AcknowledgedAt: handoverCollectUtc,
      CompletedAt: payUtc,
      HandledByRef: slot.waiter
    });

    // Empty Cart after guest placed order
    db_ordering.Cart.push({
      CartId: uuid('70000000-0000-0000-0008-', sessionGlobalIndex),
      TableSessionRef: sId,
      GuestAccessRef: guestAccessId,
      ExpiredAt: payUtc,
      CustomerUserRef: null,
      RestaurantRef: R1_ID
    });

    // Pick 3 dishes with distinct signature favorites for loyal demo customers (Nguyễn Văn An & Trần Thị Bình)
    const foodPool = ITEMS.filter(x => x.cat !== CAT_DRINK);
    const drinkPool = ITEMS.filter(x => x.cat === CAT_DRINK);
    let item1;
    let item2;
    let item3;
    if (dayOffset === 15 && slotIdx === 2) {
      item1 = ITEMS[6];
      item2 = ITEMS[7];
      item3 = ITEMS[11];
    } else if (cust && cust.id === CUSTOMERS[0].id) {
      // Nguyễn Văn An (0901234567 / cust_1): signature favorites = Phở bò tái lăn, Gỏi cuốn tôm thịt, Trà đào cam sả
      item1 = ITEMS[2]; // Phở bò tái lăn đặc biệt
      item2 = (orderGlobalIndex % 3 === 0) ? ITEMS[5] : ITEMS[0]; // Gỏi cuốn tôm thịt (chính) / Bò lúc lắc
      item3 = ITEMS[11]; // Trà đào cam sả thanh nhiệt
    } else if (cust && cust.id === CUSTOMERS[1].id) {
      // Trần Thị Bình (0912345678 / cust_2): signature favorites = Bún chả nướng, Nem rán Hà Nội, Trà sen vàng
      item1 = ITEMS[3]; // Bún chả nướng than hoa
      item2 = ITEMS[1]; // Nem rán Hà Nội giòn rụm
      item3 = ITEMS[10]; // Trà sen vàng kem cheese
    } else {
      item1 = foodPool[(orderGlobalIndex * 2) % foodPool.length];
      item2 = foodPool[(orderGlobalIndex * 2 + 3) % foodPool.length];
      item3 = drinkPool[orderGlobalIndex % drinkPool.length];
    }
    const qtyMult = (dayOffset === 15 && slotIdx === 2) ? 4 : (dayOffset === 18 && slotIdx === 2) ? 3 : 1;

    const selItems = [
      { it: item1, qty: 2 * qtyMult, cancelledQty: 0, opt: (item1.cat === CAT_MAIN ? OPTIONS[0] : null) },
      { it: item2, qty: (dayOffset === 6 && slotIdx === 0) ? 2 : 1 * qtyMult, cancelledQty: (dayOffset === 6 && slotIdx === 0) ? 1 : 0, opt: null },
      { it: item3, qty: 2 * qtyMult, cancelledQty: 0, opt: (item3.id !== ITEMS[13].id ? OPTIONS[8] : null) }
    ];

    const orderNum = `ORD-${compactDay}-${pad(orderGlobalIndex)}`;
    const reqHash = sha256Hex(`DINEIN_${ordId}`);

    db_ordering.Order.push({
      OrderId: ordId,
      OrderNumber: orderNum,
      TableSessionRef: sId,
      CustomerRef: cust ? cust.id : null,
      Channel: 'DineIn',
      CreatedByRef: slot.waiter,
      IdempotencyKey: `DINEIN_${ordId}`,
      RequestHash: reqHash,
      CreatedAt: openUtc,
      Status: 'Served',
      ConfirmedAt: openUtc,
      ConfirmedByRef: slot.waiter,
      RestaurantRef: R1_ID,
      CustomerUserRef: null,
      PickupName: null,
      PickupPhone: null,
      PickupAt: null,
      PickupCode: null,
      PaymentStatus: null,
      CheckoutUrl: null,
      CancellationRequested: false,
      RejectionRequested: false,
      CancellationReason: null,
      ReadyForPickupAt: null,
      CompletedAt: null,
      RefundedAt: null,
      RefundBankName: null,
      RefundAccountNumber: null,
      RefundAccountHolder: null,
      RefundReference: null
    });

    db_ordering.CheckoutLock.push({
      CheckoutId: uuid('70000000-0000-0000-0009-', orderGlobalIndex),
      BillIdRef: billId,
      TableSessionRef: sId,
      SourceHash: sha256Hex(`LOCK_${sId}`),
      Status: 'Released',
      CreatedAt: handoverCollectUtc,
      ReleasedAt: payUtc,
      RestaurantId: R1_ID
    });

    // Cooking event for this order's FIFO StockIssue
    const cookingIssueId = uuid('50000000-0000-0000-0009-', orderGlobalIndex);
    db_inventory.StockIssue.push({
      StockIssueId: cookingIssueId,
      CreatedByRef: U_K1,
      CreatedAt: cookUtc,
      Reason: `Chế biến đơn tại bàn ${orderNum}`,
      RequestHash: sha256Hex(`COOK_${cookingIssueId}`),
      RestaurantId: R1_ID
    });

    const billLinesForThisBill = [];
    let billSubTotal = 0;

    selItems.forEach((si, siIdx) => {
      const orderItemId = uuid('70000000-0000-0000-000A-', orderGlobalIndex * 10 + siIdx);
      const effectiveQty = si.qty - si.cancelledQty;
      const itemIdx = ITEMS.indexOf(si.it);

      db_ordering.OrderItem.push({
        OrderItemId: orderItemId,
        OrderId: ordId,
        ItemRef: si.it.id,
        RecipeVersionRef: uuid('20000000-0000-0000-0004-', itemIdx + 1),
        OriginalTableRef: slot.table.id,
        ComboGroupId: null,
        NameSnapshot: si.it.name,
        UnitPriceSnapshot: si.it.price,
        Quantity: si.qty,
        CancelledQuantity: si.cancelledQty,
        Note: siIdx === 2 ? 'Ít đá' : null,
        Status: 'Served',
        RestaurantId: R1_ID
      });

      if (si.opt) {
        db_ordering.OrderItemOption.push({
          Id: uuid('70000000-0000-0000-000D-', orderGlobalIndex * 10 + siIdx),
          OrderItemId: orderItemId,
          OptionRef: si.opt.id,
          NameSnapshot: si.opt.name,
          ExtraPriceSnapshot: si.opt.price,
          Quantity: 1,
          RestaurantId: R1_ID
        });
      }

      // Partial CancellationRequest example (approved BEFORE cooking)
      if (si.cancelledQty > 0) {
        db_ordering.CancellationRequest.push({
          CancellationRequestId: uuid('70000000-0000-0000-001A-', 1),
          OrderItemId: orderItemId,
          Quantity: si.cancelledQty,
          Reason: 'Khách báo giảm bớt số lượng phần trước khi bếp nấu',
          Source: 'Customer',
          RequestedByRef: slot.waiter,
          DecidedByRef: U_MGR,
          DecidedAt: openUtc,
          DecisionReason: 'Đồng ý giảm số lượng trước khi chế biến',
          Status: 'Approved',
          RequestedAt: openUtc,
          RestaurantId: R1_ID
        });
      }

      // Compute ingredients for effectiveQty (dish + optional topping)
      const combinedIngsMap = {};
      si.it.ings.forEach(x => {
        combinedIngsMap[x.ing] = (combinedIngsMap[x.ing] || 0) + x.qty * effectiveQty;
      });
      if (si.opt && si.opt.ings.length > 0) {
        si.opt.ings.forEach(x => {
          combinedIngsMap[x.ing] = (combinedIngsMap[x.ing] || 0) + x.qty * effectiveQty;
        });
      }
      const reqIngs = Object.entries(combinedIngsMap).map(([ing, qty]) => ({ ing, qty: round6(qty) }));

      const taskId = uuid('70000000-0000-0000-000E-', taskGlobalIndex++);
      const itemCogs = deductCookingFifo(cookingIssueId, cookUtc, taskId, orderItemId, si.it.name, si.it.chef, reqIngs);

      db_ordering.KitchenTask.push({
        KitchenTaskId: taskId,
        KitchenStationId: si.it.ks,
        OrderItemId: orderItemId,
        BatchNumber: 1,
        Quantity: effectiveQty,
        Status: 'Served',
        Priority: 1,
        EstimatedMinutes: si.it.prep,
        QueuedAt: openUtc,
        CookingAt: cookUtc,
        CookingCostSnapshot: itemCogs,
        ReadyAt: serveUtc,
        RestaurantId: R1_ID
      });

      db_ordering.Event.push(
        { EventId: uuid('70000000-0000-0000-000F-', eventGlobalIndex++), KitchenTaskId: taskId, FromStatus: 'Pending', ToStatus: 'Cooking', ActorUserRef: si.it.chef, OccurredAt: cookUtc,   RestaurantId: R1_ID },
        { EventId: uuid('70000000-0000-0000-000F-', eventGlobalIndex++), KitchenTaskId: taskId, FromStatus: 'Cooking', ToStatus: 'Ready',   ActorUserRef: si.it.chef, OccurredAt: serveUtc,  RestaurantId: R1_ID },
        { EventId: uuid('70000000-0000-0000-000F-', eventGlobalIndex++), KitchenTaskId: taskId, FromStatus: 'Ready',   ToStatus: 'Served',  ActorUserRef: slot.waiter, OccurredAt: serveUtc, RestaurantId: R1_ID }
      );

      db_ordering.ServiceRecord.push({
        ServiceRecordId: uuid('70000000-0000-0000-0010-', orderGlobalIndex * 10 + siIdx),
        OrderItemId: orderItemId,
        QuantityServed: effectiveQty,
        WaiterUserRef: slot.waiter,
        ServedAt: serveUtc,
        IdempotencyKey: `SRV_${orderItemId}`,
        RestaurantId: R1_ID
      });

      const unitPriceWithOpt = round2(si.it.price + (si.opt ? si.opt.price : 0));
      billSubTotal = round2(billSubTotal + round2(unitPriceWithOpt * effectiveQty));

      const snapshotObj = {
        SourceFingerprint: sha256Hex(`FP_${ordId}`),
        OrderId: ordId,
        ItemId: si.it.id,
        Name: si.it.name,
        Status: 'Served',
        BaseUnitPrice: si.it.price,
        Options: si.opt ? [{ OptionId: si.opt.id, Name: si.opt.name, Quantity: 1, ExtraPrice: si.opt.price }] : []
      };

      billLinesForThisBill.push({
        BillLineId: uuid('70000000-0000-0000-000B-', orderGlobalIndex * 10 + siIdx),
        BillId: billId,
        OrderItemRef: orderItemId,
        TableSessionRef: sId,
        OriginalTableRef: slot.table.id,
        ComboGroupRef: null,
        ItemSnapshot: JSON.stringify(snapshotObj),
        Quantity: effectiveQty,
        UnitPriceSnapshot: unitPriceWithOpt,
        DiscountAllocated: 0,
        VatAllocated: 0,
        ServiceAllocated: 0,
        CogsSnapshot: itemCogs,
        RestaurantId: R1_ID
      });
    });

    // Bill Adjustments & Totals
    let discountAmount = 0;
    if (slot.withPromo && billSubTotal >= 200000) {
      const promoDiscount = Math.round(billSubTotal * 0.1);
      discountAmount += promoDiscount;
      db_billing.BillAdjustment.push({
        BillAdjustmentId: uuid('70000000-0000-0000-0013-', billGlobalIndex * 2),
        BillId: billId,
        VoucherId: null,
        PromotionId: PROMO_1_ID,
        Type: 'Promotion',
        Amount: promoDiscount,
        RuleSnapshot: JSON.stringify({ PromotionId: PROMO_1_ID, DiscountType: 'Percentage', DiscountValue: 10 }),
        ActorUserRef: slot.cashier,
        Reason: 'Khuyến mãi Thu Đông - Giảm 10% tổng hóa đơn',
        RestaurantId: R1_ID
      });
    } else if (dayOffset % 7 === 4 && slotIdx === 0 && billSubTotal >= 150000) {
      const vAmt = 50000;
      discountAmount += vAmt;
      db_billing.BillAdjustment.push({
        BillAdjustmentId: uuid('70000000-0000-0000-0013-', billGlobalIndex * 2),
        BillId: billId,
        VoucherId: VOUCHER_1_ID,
        PromotionId: null,
        Type: 'Voucher',
        Amount: vAmt,
        RuleSnapshot: JSON.stringify({ VoucherId: VOUCHER_1_ID, Code: 'SENVIET2026', DiscountValue: 50000 }),
        ActorUserRef: slot.cashier,
        Reason: 'Áp dụng mã voucher SENVIET2026',
        RestaurantId: R1_ID
      });
      db_billing.VoucherRedemption.push({
        VoucherRedemptionId: uuid('70000000-0000-0000-0014-', billGlobalIndex),
        VoucherId: VOUCHER_1_ID,
        BillId: billId,
        Status: 'Committed',
        ReservedUntil: payUtc,
        CommittedAt: payUtc,
        RestaurantId: R1_ID
      });
    }

    // Redeem 100 points (= 10,000đ) for loyal customer on a couple bills (only if customer already earned > 100 pts!)
    if (slot.withRedeemPoints && cust && cust.earnedPts >= 150 && discountAmount + 10000 <= billSubTotal) {
      const redeemPts = 100;
      const redeemMoney = redeemPts * 100;
      discountAmount += redeemMoney;
      const pointResId = uuid('80000000-0000-0000-0002-', billGlobalIndex);
      db_customer.PointReservation.push({
        PointReservationId: pointResId,
        CustomerId: cust.id,
        BillRef: billId,
        Point: redeemPts,
        Status: 'Committed',
        ExpiredAt: payUtc,
        RestaurantId: R1_ID
      });
      db_customer.LoyaltyEntry.push({
        LoyaltyEntryId: uuid('80000000-0000-0000-0006-', billGlobalIndex),
        CustomerId: cust.id,
        BillRef: billId,
        RefundRef: null,
        PolicyId: LOYALTY_POLICY_ID,
        Type: 'Redeem',
        SignedPoint: -redeemPts,
        EligibleSpend: 0,
        SourceEventId: `REDEEM-${billId.replace(/-/g, '')}`,
        PostedAt: payUtc,
        RestaurantId: R1_ID
      });
      db_billing.BillAdjustment.push({
        BillAdjustmentId: uuid('70000000-0000-0000-0013-', billGlobalIndex * 2 + 1),
        BillId: billId,
        VoucherId: null,
        PromotionId: null,
        Type: 'LoyaltyPoints',
        Amount: redeemMoney,
        RuleSnapshot: JSON.stringify({ CustomerId: cust.id, PointReservationId: pointResId, ReservedPoints: redeemPts, DiscountAmount: redeemMoney }),
        ActorUserRef: slot.cashier,
        Reason: `Đổi ${redeemPts} điểm tích lũy`,
        RestaurantId: R1_ID
      });
    }

    const discountedSubTotal = Math.max(0, round2(billSubTotal - discountAmount));
    const serviceAmount = 0;
    const vatAmount = round2(discountedSubTotal * 0.08);
    const totalAmount = Math.round(discountedSubTotal + serviceAmount + vatAmount);

    allocateAcrossLines(billLinesForThisBill, billSubTotal, discountAmount, (l, v) => { l.DiscountAllocated = v; });
    allocateAcrossLines(billLinesForThisBill, billSubTotal, serviceAmount,  (l, v) => { l.ServiceAllocated = v; });
    allocateAcrossLines(billLinesForThisBill, billSubTotal, vatAmount,      (l, v) => { l.VatAllocated = v; });
    billLinesForThisBill.forEach(l => db_billing.BillLine.push(l));

    const billNumber = `HD-${compactDay}-${pad(billGlobalIndex)}`;
    db_billing.Bill.push({
      BillId: billId,
      RestaurantId: R1_ID,
      BillNumber: billNumber,
      CustomerRef: cust ? cust.id : null,
      Status: 'Paid',
      SubTotal: billSubTotal,
      DiscountAmount: discountAmount,
      VatRateSnapshot: 0.08,
      ServiceRateSnapshot: 0.0,
      VatAmount: vatAmount,
      ServiceAmount: serviceAmount,
      TotalAmount: totalAmount,
      Currency: 'VND',
      PrebillPrintedAt: handoverCollectUtc,
      PaidAt: payUtc
    });

    const billSnapshotJson = JSON.stringify({ BillId: billId, BillNumber: billNumber, TotalAmount: totalAmount });
    db_billing.BillCheckout.push({
      CheckoutId: uuid('70000000-0000-0000-0012-', billGlobalIndex),
      BillId: billId,
      TableSessionRef: sId,
      SourceHash: sha256Hex(billSnapshotJson),
      Status: 'Paid',
      CreatedAt: handoverCollectUtc,
      ReleasedAt: payUtc,
      RestaurantId: R1_ID,
      CashRegisterId: CASH_REG_ID,
      SubmittedAt: handoverCollectUtc,
      PreparedByRef: slot.cashier,
      PreparedAt: handoverCollectUtc,
      PresentedAt: handoverCollectUtc
    });

    const paymentId = uuid('70000000-0000-0000-0015-', billGlobalIndex);
    const isCash = slot.payMethod === 'Cash';

    if (isCash) {
      const cashReceived = Math.ceil(totalAmount / 10000) * 10000;
      const changeAmount = cashReceived - totalAmount;
      db_billing.Payment.push({
        PaymentId: paymentId,
        BillId: billId,
        CashShiftId: slot.shiftId,
        MethodCode: 'Cash',
        Status: 'Paid',
        Amount: totalAmount,
        CashReceived: cashReceived,
        ChangeAmount: changeAmount,
        ProviderPaymentLinkId: null,
        ProviderCheckoutUrl: null,
        ProviderQrCode: null,
        ProviderOrderCode: null,
        ProviderTransactionId: null,
        IdempotencyKey: `Cash:${billId}`,
        ExpiredAt: null,
        PaidAt: payUtc,
        VerificationSource: 'Cashier',
        ConfirmedByRef: slot.cashier,
        EvidenceUrl: null,
        RestaurantId: R1_ID
      });

      db_billing.CashMovement.push({
        CashMovementId: uuid('70000000-0000-0000-0016-', billGlobalIndex),
        CashShiftId: slot.shiftId,
        PaymentId: paymentId,
        Type: 'Sale',
        SignedAmount: totalAmount,
        Reason: `Thu tiền mặt hóa đơn ${billNumber}`,
        PostedAt: payUtc,
        IdempotencyKey: `Sale:${paymentId}`,
        RestaurantId: R1_ID
      });

      db_billing.CashHandover.push({
        PaymentId: paymentId,
        WaiterUserRef: slot.waiter,
        CashierUserRef: slot.cashier,
        CollectedAt: handoverCollectUtc,
        ConfirmedAt: payUtc,
        ConfirmedAmount: cashReceived,
        Status: 'Confirmed',
        RestaurantId: R1_ID
      });

      if (slot.shiftId === mShiftId) morningCashSales += totalAmount;
      else eveningCashSales += totalAmount;
    } else {
      const provCode = (dineInOrderCodeSeq++).toString();
      const txRef = `TX-DINEIN-${compactDay}-${pad(billGlobalIndex)}`;
      db_billing.Payment.push({
        PaymentId: paymentId,
        BillId: billId,
        CashShiftId: slot.shiftId,
        MethodCode: 'BankTransfer',
        Status: 'Paid',
        Amount: totalAmount,
        CashReceived: null,
        ChangeAmount: null,
        ProviderPaymentLinkId: `LINK_DI_${billGlobalIndex}`,
        ProviderCheckoutUrl: `https://pay.payos.vn/web/senviet-di-${billGlobalIndex}`,
        ProviderQrCode: `00020101021238540010A0000007270124${provCode}`,
        ProviderOrderCode: provCode,
        ProviderTransactionId: txRef,
        IdempotencyKey: `PayOS:${billId}`,
        ExpiredAt: payUtc,
        PaidAt: payUtc,
        VerificationSource: 'PayOSQuery',
        ConfirmedByRef: null,
        EvidenceUrl: null,
        RestaurantId: R1_ID
      });

      db_billing.PaymentWebhook.push({
        PaymentWebhookId: uuid('70000000-0000-0000-0017-', billGlobalIndex),
        PaymentId: paymentId,
        Provider: 'PayOS',
        DedupeKey: `WH_DEDUPE_${paymentId}`,
        PayloadHash: sha256Hex(`WEBHOOK_${paymentId}`),
        SignatureValid: true,
        ReceivedAt: payUtc,
        ProcessedAt: payUtc,
        ProcessingStatus: 'Processed',
        RestaurantId: R1_ID
      });
    }

    db_billing.ReceiptPrint.push({
      ReceiptPrintId: uuid('70000000-0000-0000-0018-', billGlobalIndex),
      BillId: billId,
      Type: 'Receipt',
      CopyNumber: 1,
      PrintedByRef: slot.cashier,
      PrintedAt: payUtc,
      RestaurantId: R1_ID
    });

    if (billGlobalIndex % 15 === 3) {
      db_billing.ElectronicInvoice.push({
        ElectronicInvoiceId: uuid('70000000-0000-0000-0019-', billGlobalIndex),
        BillId: billId,
        CompanyName: 'CÔNG TY CỔ PHẦN CÔNG NGHỆ VÀ TRUYỀN THÔNG SEN VÀNG',
        TaxCode: '0108998877',
        Address: 'Tầng 12, Tòa nhà Landmark 72, Nam Từ Liêm, Hà Nội',
        Email: 'ketoan@senvangtech.vn',
        ProviderReference: `HDDT-${compactDay}-${pad(billGlobalIndex)}`,
        Status: 'Issued',
        IssuedAt: payUtc,
        RestaurantId: R1_ID
      });
    }

    // Customer Loyalty Earn + Feedback
    if (cust) {
      const earnedPoints = Math.floor(totalAmount / 1000);
      cust.spend += totalAmount;
      cust.earnedPts = (cust.earnedPts || 0) + earnedPoints;
      db_customer.LoyaltyEntry.push({
        LoyaltyEntryId: uuid('80000000-0000-0000-0001-', billGlobalIndex),
        CustomerId: cust.id,
        BillRef: billId,
        RefundRef: null,
        PolicyId: LOYALTY_POLICY_ID,
        Type: 'Earn',
        SignedPoint: earnedPoints,
        EligibleSpend: totalAmount,
        SourceEventId: `BILL-${billId.replace(/-/g, '')}`,
        PostedAt: payUtc,
        RestaurantId: R1_ID
      });
    }

    // Customer Feedback on ~50% of bills
    if (billGlobalIndex % 2 === 1) {
      const fbAccessId = uuid('80000000-0000-0000-0003-', feedbackGlobalIndex);
      const fbId = uuid('80000000-0000-0000-0004-', feedbackGlobalIndex);
      db_customer.FeedbackAccess.push({
        FeedbackAccessId: fbAccessId,
        OrderRef: ordId,
        TokenHash: sha256Hex(`FB_TOKEN_${ordId}`),
        ExpiredAt: vnToUtc(dayStr, '23:59:59'),
        UsedAt: payUtc,
        RestaurantId: R1_ID
      });
      db_customer.Feedback.push({
        FeedbackId: fbId,
        AccessId: fbAccessId,
        OrderRef: ordId,
        CustomerId: cust ? cust.id : null,
        Star: 5,
        Comment: 'Món ăn rất tươi ngon đậm vị, không gian sang trọng và phục vụ chu đáo!',
        SubmittedAt: payUtc,
        RestaurantId: R1_ID
      });
      db_customer.FeedbackItem.push({
        FeedbackItemId: uuid('80000000-0000-0000-0005-', feedbackGlobalIndex),
        FeedbackId: fbId,
        OrderItemRef: billLinesForThisBill[0].OrderItemRef,
        Star: 5,
        Comment: 'Món làm rất vừa miệng, trình bày bắt mắt.',
        RestaurantId: R1_ID
      });
      feedbackGlobalIndex++;
    }

    orderGlobalIndex++;
    billGlobalIndex++;
    sessionGlobalIndex++;
  });

  // 3.4. Takeaway Orders (daily across lunch & evening peak hours; clear customer favorites for Demo 2)
  const takeawaySlots = [
    { created: '11:40:00', paid: '11:42:00', cook: '11:45:00', ready: '12:00:00', done: '12:10:00', exp: '11:55:00' },
    { created: '12:15:00', paid: '12:17:00', cook: '12:20:00', ready: '12:35:00', done: '12:45:00', exp: '12:30:00' },
    { created: '17:35:00', paid: '17:37:00', cook: '17:40:00', ready: '17:55:00', done: '18:05:00', exp: '17:50:00' },
    { created: '18:35:00', paid: '18:37:00', cook: '18:40:00', ready: '18:55:00', done: '19:05:00', exp: '18:50:00' },
  ];
  if (dayOffset % 2 === 0 || isLastDay) {
    const taSlot = isLastDay ? takeawaySlots[2] : takeawaySlots[dayOffset % takeawaySlots.length];
    const cust = (dayOffset % 3 === 0) ? CUSTOMERS[0] : (dayOffset % 3 === 1 ? CUSTOMERS[1] : CUSTOMERS[dayOffset % 5]); // Must have userRef!
    const taOrdId = uuid('70000000-0000-0000-0002-', orderGlobalIndex);
    const taCreatedUtc = vnToUtc(dayStr, taSlot.created);
    const taPaidUtc    = vnToUtc(dayStr, taSlot.paid);
    const taCookUtc    = vnToUtc(dayStr, taSlot.cook);
    const taReadyUtc   = vnToUtc(dayStr, taSlot.ready);
    const taDoneUtc    = vnToUtc(dayStr, taSlot.done);

    const taItems = cust.id === CUSTOMERS[0].id
      ? [
          { it: ITEMS[2], qty: 2, opt: OPTIONS[0] },  // Phở bò tái lăn đặc biệt + thêm thịt bò
          { it: ITEMS[0], qty: 1, opt: null },        // Gỏi cuốn tôm thịt
          { it: ITEMS[11], qty: 2, opt: OPTIONS[8] }  // Trà đào cam sả thanh nhiệt + ít đá
        ]
      : cust.id === CUSTOMERS[1].id
        ? [
            { it: ITEMS[3], qty: 2, opt: OPTIONS[3] }, // Bún chả nướng than hoa + thêm chả
            { it: ITEMS[1], qty: 1, opt: null },       // Nem rán Hà Nội giòn rụm
            { it: ITEMS[10], qty: 2, opt: OPTIONS[8] } // Trà sen vàng kem cheese + ít đá
          ]
        : [
            { it: ITEMS[4], qty: 2, opt: OPTIONS[1] }, // Cơm sườn nướng mật ong
            { it: ITEMS[12], qty: 2, opt: OPTIONS[8] } // Cà phê sữa đá Sài Gòn
          ];

    let taTotal = 0;
    taItems.forEach(ti => {
      taTotal += ti.qty * (ti.it.price + (ti.opt ? ti.opt.price : 0));
    });

    const taCodeNum = onlineOrderCodeSeq++;
    const taOrderNumber = `TA-${compactDay.slice(2)}${pad(orderGlobalIndex)}`;
    const isPendingConfirmationToday = false; // Today has 1 live PendingConfirmation (Paid) takeaway order!

    db_ordering.Order.push({
      OrderId: taOrdId,
      OrderNumber: taOrderNumber,
      TableSessionRef: null,
      CustomerRef: null,
      Channel: 'Takeaway',
      CreatedByRef: null,
      IdempotencyKey: `online:${cust.userRef.replace(/-/g, '')}:${R1_ID.replace(/-/g, '')}:${sha256Hex(taOrdId)}`,
      RequestHash: sha256Hex(`TA_${taOrdId}`),
      CreatedAt: taCreatedUtc,
      Status: isPendingConfirmationToday ? 'PendingConfirmation' : 'Completed',
      ConfirmedAt: isPendingConfirmationToday ? null : taCookUtc,
      ConfirmedByRef: isPendingConfirmationToday ? null : U_C2,
      RestaurantRef: R1_ID,
      CustomerUserRef: cust.userRef,
      PickupName: cust.name,
      PickupPhone: cust.phone,
      PickupAt: isPendingConfirmationToday ? null : taDoneUtc,
      PickupCode: `${1000 + (orderGlobalIndex % 9000)}`,
      PaymentStatus: 'Paid',
      CheckoutUrl: `https://pay.payos.vn/web/senviet-ta-${taCodeNum}`,
      CancellationRequested: false,
      RejectionRequested: false,
      CancellationReason: null,
      ReadyForPickupAt: isPendingConfirmationToday ? null : taReadyUtc,
      CompletedAt: isPendingConfirmationToday ? null : taDoneUtc,
      RefundedAt: null,
      RefundBankName: null,
      RefundAccountNumber: null,
      RefundAccountHolder: null,
      RefundReference: null
    });

    const taCookingIssueId = isPendingConfirmationToday ? null : uuid('50000000-0000-0000-0009-', orderGlobalIndex);
    if (taCookingIssueId) {
      db_inventory.StockIssue.push({
        StockIssueId: taCookingIssueId,
        CreatedByRef: U_K1,
        CreatedAt: taCookUtc,
        Reason: `Chế biến đơn mang đi ${taOrderNumber}`,
        RequestHash: sha256Hex(`COOK_${taCookingIssueId}`),
        RestaurantId: R1_ID
      });
    }

    taItems.forEach((ti, tiIdx) => {
      const oiId = uuid('70000000-0000-0000-000A-', orderGlobalIndex * 10 + tiIdx);
      const itemIdx = ITEMS.indexOf(ti.it);

      db_ordering.OrderItem.push({
        OrderItemId: oiId,
        OrderId: taOrdId,
        ItemRef: ti.it.id,
        RecipeVersionRef: uuid('20000000-0000-0000-0004-', itemIdx + 1),
        OriginalTableRef: null,
        ComboGroupId: null,
        NameSnapshot: ti.it.name,
        UnitPriceSnapshot: ti.it.price,
        Quantity: ti.qty,
        CancelledQuantity: 0,
        Note: 'Đóng hộp mang về cẩn thận',
        Status: isPendingConfirmationToday ? 'PendingConfirmation' : 'Served',
        RestaurantId: R1_ID
      });

      if (ti.opt) {
        db_ordering.OrderItemOption.push({
          Id: uuid('70000000-0000-0000-000D-', orderGlobalIndex * 10 + tiIdx),
          OrderItemId: oiId,
          OptionRef: ti.opt.id,
          NameSnapshot: ti.opt.name,
          ExtraPriceSnapshot: ti.opt.price,
          Quantity: 1,
          RestaurantId: R1_ID
        });
      }

      if (!isPendingConfirmationToday) {
        const map = {};
        ti.it.ings.forEach(x => { map[x.ing] = (map[x.ing] || 0) + x.qty * ti.qty; });
        if (ti.opt && ti.opt.ings.length > 0) {
          ti.opt.ings.forEach(x => { map[x.ing] = (map[x.ing] || 0) + x.qty * ti.qty; });
        }
        const reqIngs = Object.entries(map).map(([ing, qty]) => ({ ing, qty: round6(qty) }));
        const taskId = uuid('70000000-0000-0000-000E-', taskGlobalIndex++);
        const taCogs = deductCookingFifo(taCookingIssueId, taCookUtc, taskId, oiId, ti.it.name, ti.it.chef, reqIngs);

        db_ordering.KitchenTask.push({
          KitchenTaskId: taskId,
          KitchenStationId: ti.it.ks,
          OrderItemId: oiId,
          BatchNumber: 1,
          Quantity: ti.qty,
          Status: 'Served',
          Priority: 50,
          EstimatedMinutes: ti.it.prep,
          QueuedAt: taCookUtc,
          CookingAt: taCookUtc,
          CookingCostSnapshot: taCogs,
          ReadyAt: taReadyUtc,
          RestaurantId: R1_ID
        });

        db_ordering.Event.push(
          { EventId: uuid('70000000-0000-0000-000F-', eventGlobalIndex++), KitchenTaskId: taskId, FromStatus: 'Pending', ToStatus: 'Cooking', ActorUserRef: ti.it.chef, OccurredAt: taCookUtc,  RestaurantId: R1_ID },
          { EventId: uuid('70000000-0000-0000-000F-', eventGlobalIndex++), KitchenTaskId: taskId, FromStatus: 'Cooking', ToStatus: 'Ready',   ActorUserRef: ti.it.chef, OccurredAt: taReadyUtc, RestaurantId: R1_ID },
          { EventId: uuid('70000000-0000-0000-000F-', eventGlobalIndex++), KitchenTaskId: taskId, FromStatus: 'Ready',   ToStatus: 'Served',  ActorUserRef: U_C2,       OccurredAt: taDoneUtc,  RestaurantId: R1_ID }
        );
      }
    });

    db_billing.OnlinePayments.push({
      OrderId: taOrdId,
      RestaurantId: R1_ID,
      CustomerUserId: cust.userRef,
      ProviderOrderCode: taCodeNum,
      Amount: taTotal,
      Status: 'Paid',
      LinkId: `LINK_TA_${taCodeNum}`,
      CheckoutUrl: `https://pay.payos.vn/web/senviet-ta-${taCodeNum}`,
      ExpiresAt: vnToUtc(dayStr, taSlot.exp),
      PaidAt: taPaidUtc,
      TransactionReference: `TX-ONLINE-${taCodeNum}`,
      RefundReason: null,
      RefundReference: null,
      RefundEvidence: null,
      RefundVerifiedBy: null,
      RefundedAt: null
    });

    orderGlobalIndex++;
  }

  // 3.5. Disposals (end of day, before close)
  const dispIdx = DISPOSAL_OFFSETS.indexOf(dayOffset);
  if (dispIdx !== -1) {
    const dispUtc = vnToUtc(dayStr, '21:15:00');
    const siId = uuid('50000000-0000-0000-0007-', dispIdx + 1);
    const reason = 'Xuất hủy rau củ dập hỏng cuối ngày theo kiểm tra chất lượng';
    db_inventory.StockIssue.push({
      StockIssueId: siId,
      CreatedByRef: U_INV,
      CreatedAt: dispUtc,
      Reason: reason,
      RequestHash: sha256Hex(`DISPOSAL_${siId}`),
      RestaurantId: R1_ID
    });
    deductNonCookingFifo(ING[6].id, 1500, 'Disposal', dispUtc, U_INV, reason, { stockIssueId: siId });
  }

  // 3.6. Periodic Stocktakes at 22:15 VN (exact running balance -> SystemQuantity, minor shrinkage -> Adjustment)
  const stkIdx = STOCKTAKE_OFFSETS.indexOf(dayOffset);
  if (stkIdx !== -1) {
    const stkUtc = vnToUtc(dayStr, '22:15:00');
    const stkId = uuid('50000000-0000-0000-0004-', stkIdx + 1);
    const stkCode = `STK-${compactDay}-0${stkIdx + 1}`;
    db_inventory.Stocktake.push({
      StocktakeId: stkId,
      StocktakeCode: stkCode,
      Status: 'Confirmed',
      CreatedByRef: U_INV,
      ApprovedByRef: U_MGR,
      CreatedAt: stkUtc,
      ConfirmedAt: stkUtc,
      RestaurantId: R1_ID
    });

    ING.forEach((ing, iIdx) => {
      const sysQty = getIngredientBalance(ing.id);
      const shrinkage = ing.unit === 'lon' ? 1 : (ing.unit === 'ml' ? 100 : 50);
      const diff = sysQty > shrinkage ? shrinkage : 0;
      const stkiId = uuid('50000000-0000-0000-0005-', stkIdx * 20 + iIdx + 1);
      db_inventory.StocktakeItem.push({
        StocktakeItemId: stkiId,
        StocktakeId: stkId,
        IngredientId: ing.id,
        SystemQuantity: sysQty,
        ActualQuantity: round6(sysQty - diff),
        SnapshotVersion: '0x0000000000000001',
        DiscrepancyReason: diff > 0 ? 'Hao hụt tự nhiên trong quá trình sơ chế bảo quản' : 'Khớp số dư kho thực tế',
        RestaurantId: R1_ID
      });
      if (diff > 0) {
        deductNonCookingFifo(ing.id, diff, 'Adjustment', stkUtc, U_INV, `Cân đối kho sau kiểm kê ${stkCode}`, { stocktakeItemId: stkiId });
      }
    });
  }

  // 3.7. ShiftReports (for Closed shifts: morning always, evening days 0..29)
  const mExpected = 1000000 + morningCashSales + morningCashInOut;
  db_billing.ShiftReport.push({
    ShiftReportId: uuid('60000000-0000-0000-0003-', dayOffset * 2 + 1),
    CashShiftId: mShiftId,
    ExpectedCash: mExpected,
    ActualCash: mExpected,
    CashHandleOver: mExpected,
    DifferenceReason: null,
    ClosedAt: mCloseUtc,
    RestaurantId: R1_ID
  });

  {
    const eExpected = 1500000 + eveningCashSales + eveningCashInOut;
    db_billing.ShiftReport.push({
      ShiftReportId: uuid('60000000-0000-0000-0003-', dayOffset * 2 + 2),
      CashShiftId: eShiftId,
      ExpectedCash: eExpected,
      ActualCash: eExpected,
      CashHandleOver: eExpected,
      DifferenceReason: null,
      ClosedAt: eCloseUtc,
      RestaurantId: R1_ID
    });
  }

  // 3.8. Identity AuditLogs, UserSessions, Notifications
  db_identity.UserSession.push(
    { UserSessionId: uuid('10000000-0000-0000-000B-', dayOffset * 2 + 1), UserId: U_C1, IpAddress: '192.168.1.101', UserAgent: 'SenViet POS Windows App v2.4', DeviceType: 'POS Terminal', RefreshTokenHash: sha256Hex(`TOK_C1_${dayOffset}`), LoggedInAt: mOpenUtc, ExpiresAt: vnToUtc(dayStr, '23:59:59'), RevokedAt: null },
    { UserSessionId: uuid('10000000-0000-0000-000B-', dayOffset * 2 + 2), UserId: U_C2, IpAddress: '192.168.1.102', UserAgent: 'SenViet POS Windows App v2.4', DeviceType: 'POS Terminal', RefreshTokenHash: sha256Hex(`TOK_C2_${dayOffset}`), LoggedInAt: eOpenUtc, ExpiresAt: vnToUtc(dayStr, '23:59:59'), RevokedAt: null }
  );

  db_identity.AuditLog.push(
    { AuditLogId: uuid('10000000-0000-0000-000C-', dayOffset * 2 + 1), UserId: U_C1, Action: 'OPEN_SHIFT',  EntityName: 'CashShift', EntityId: mShiftId, OldValue: null, NewValue: JSON.stringify({ openingCash: 1000000 }), IpAddress: '192.168.1.101', CreatedAt: mOpenUtc },
    { AuditLogId: uuid('10000000-0000-0000-000C-', dayOffset * 2 + 2), UserId: U_C1, Action: 'CLOSE_SHIFT', EntityName: 'CashShift', EntityId: mShiftId, OldValue: JSON.stringify({ status: 'Active' }), NewValue: JSON.stringify({ status: 'Closed', expectedCash: mExpected }), IpAddress: '192.168.1.101', CreatedAt: mCloseUtc }
  );

  const notifId = uuid('10000000-0000-0000-000D-', dayOffset + 1);
  db_identity.Notification.push({
    NotificationId: notifId,
    RestaurantId: R1_ID,
    EventKey: `EVT_DAILY_SUMMARY_${dayStr}`,
    Type: 'DailySummary',
    Title: `Báo cáo ca ngày ${dayStr}`,
    Message: `Đã hoàn thành các ca vận hành và chốt sổ quỹ ngày ${dayStr}.`,
    EntityType: 'CashShift',
    EntityId: mShiftId,
    CreatedAt: mCloseUtc,
    Suppressed: false
  });
  db_identity.NotificationRecipient.push({
    NotificationId: notifId,
    UserId: U_MGR,
    IsCustomer: false,
    ReadAt: isLastDay ? null : mCloseUtc
  });
}

// ==========================================
// 4. Live demo data on DEMO_DATE
// ==========================================
// 4.1. One active Open DineIn TableSession on T03 (unbilled, ready/cooking on KDS & Waiter)
{
  const liveDay = DEMO_DATE;
  const liveSessionId = uuid('70000000-0000-0000-0001-', 9001);
  const liveOrdId     = uuid('70000000-0000-0000-0002-', 9001);
  const liveTable     = TABLES[2]; // T03
  const liveOpenUtc   = vnToUtc(liveDay, '00:10:00');
  const liveCookUtc   = vnToUtc(liveDay, '00:15:00');
  const liveExpireUtc = vnToUtc(liveDay, '23:30:00');
  const liveCust      = CUSTOMERS[0];

  db_restaurant.TableSession.push({
    TableSessionId: liveSessionId,
    ReservationId: null,
    PartySize: 4,
    Status: 'Open',
    OpenedAt: liveOpenUtc,
    ClosedAt: null,
    OpenedByRef: U_W1,
    JoinCodeHash: joinCodeHash(liveCust.phone.slice(-3), liveSessionId),
    JoinCodeSetAt: liveOpenUtc,
    LoyaltyCustomerRef: liveCust.id,
    PrebillPrintedAt: null
  });
  db_restaurant.SessionTable.push({
    SessionTableId: uuid('70000000-0000-0000-0005-', 9001),
    TableSessionId: liveSessionId,
    TableId: liveTable.id,
    AssignedAt: liveOpenUtc,
    ReleasedAt: null,
    ChangedByRef: null,
    MoveReason: null
  });
  const liveGuestAccessId = uuid('70000000-0000-0000-0006-', 9001);
  db_restaurant.GuestAccess.push({
    GuestAccessId: liveGuestAccessId,
    TableSessionId: liveSessionId,
    TokenHash: sha256Hex(`GUEST_${liveSessionId}`),
    CreatedAt: liveOpenUtc,
    ExpiredAt: liveExpireUtc,
    RevokedAt: null
  });
  db_restaurant.ServiceRequest.push({
    ServiceRequestId: uuid('70000000-0000-0000-0007-', 9001),
    TableSessionId: liveSessionId,
    Type: 'WaterIce',
    Status: 'Requested',
    RequestedAt: liveCookUtc,
    AcknowledgedAt: null,
    CompletedAt: null,
    HandledByRef: null
  });
  db_ordering.Cart.push({
    CartId: uuid('70000000-0000-0000-0008-', 9001),
    TableSessionRef: liveSessionId,
    GuestAccessRef: liveGuestAccessId,
    ExpiredAt: liveExpireUtc,
    CustomerUserRef: null,
    RestaurantRef: R1_ID
  });
  db_ordering.Order.push({
    OrderId: liveOrdId,
    OrderNumber: 'ORD-20261205-LIVE1',
    TableSessionRef: liveSessionId,
    CustomerRef: liveCust.id,
    Channel: 'DineIn',
    CreatedByRef: U_W1,
    IdempotencyKey: `DINEIN_${liveOrdId}`,
    RequestHash: sha256Hex(`DINEIN_${liveOrdId}`),
    CreatedAt: liveOpenUtc,
    Status: 'Confirmed',
    ConfirmedAt: liveOpenUtc,
    ConfirmedByRef: U_W1,
    RestaurantRef: R1_ID,
    CustomerUserRef: null,
    PickupName: null, PickupPhone: null, PickupAt: null, PickupCode: null,
    PaymentStatus: null, CheckoutUrl: null,
    CancellationRequested: false, RejectionRequested: false, CancellationReason: null,
    ReadyForPickupAt: null, CompletedAt: null, RefundedAt: null,
    RefundBankName: null, RefundAccountNumber: null, RefundAccountHolder: null, RefundReference: null
  });

  const liveCookIssueId = uuid('50000000-0000-0000-0009-', 9001);
  db_inventory.StockIssue.push({
    StockIssueId: liveCookIssueId,
    CreatedByRef: U_K1,
    CreatedAt: liveCookUtc,
    Reason: 'Chế biến đơn đang phục vụ bàn T03',
    RequestHash: sha256Hex(`COOK_${liveCookIssueId}`),
    RestaurantId: R1_ID
  });

  // Item 1: Cooking (already deducted FIFO!)
  const liveOi1 = uuid('70000000-0000-0000-000A-', 90011);
  const liveDish1 = ITEMS[6]; // Lẩu Thái
  const liveTask1 = uuid('70000000-0000-0000-000E-', 90011);
  const liveCogs1 = deductCookingFifo(liveCookIssueId, liveCookUtc, liveTask1, liveOi1, liveDish1.name, liveDish1.chef, liveDish1.ings);
  db_ordering.OrderItem.push({
    OrderItemId: liveOi1, OrderId: liveOrdId, ItemRef: liveDish1.id,
    RecipeVersionRef: uuid('20000000-0000-0000-0004-', ITEMS.indexOf(liveDish1) + 1),
    OriginalTableRef: liveTable.id, ComboGroupId: null,
    NameSnapshot: liveDish1.name, UnitPriceSnapshot: liveDish1.price,
    Quantity: 1, CancelledQuantity: 0, Note: 'Ít cay', Status: 'Cooking', RestaurantId: R1_ID
  });
  db_ordering.KitchenTask.push({
    KitchenTaskId: liveTask1, KitchenStationId: liveDish1.ks, OrderItemId: liveOi1,
    BatchNumber: 1, Quantity: 1, Status: 'Cooking', Priority: 1, EstimatedMinutes: liveDish1.prep,
    QueuedAt: liveOpenUtc, CookingAt: liveCookUtc, CookingCostSnapshot: liveCogs1, ReadyAt: null, RestaurantId: R1_ID
  });
  db_ordering.Event.push({
    EventId: uuid('70000000-0000-0000-000F-', eventGlobalIndex++),
    KitchenTaskId: liveTask1, FromStatus: 'Pending', ToStatus: 'Cooking', ActorUserRef: liveDish1.chef, OccurredAt: liveCookUtc, RestaurantId: R1_ID
  });

  // Item 2: Pending in bar queue (not yet started cooking -> no stock deduction yet)
  const liveOi2 = uuid('70000000-0000-0000-000A-', 90012);
  const liveDish2 = ITEMS[10]; // Trà sen vàng
  const liveTask2 = uuid('70000000-0000-0000-000E-', 90012);
  db_ordering.OrderItem.push({
    OrderItemId: liveOi2, OrderId: liveOrdId, ItemRef: liveDish2.id,
    RecipeVersionRef: uuid('20000000-0000-0000-0004-', ITEMS.indexOf(liveDish2) + 1),
    OriginalTableRef: liveTable.id, ComboGroupId: null,
    NameSnapshot: liveDish2.name, UnitPriceSnapshot: liveDish2.price,
    Quantity: 2, CancelledQuantity: 0, Note: null, Status: 'Pending', RestaurantId: R1_ID
  });
  db_ordering.KitchenTask.push({
    KitchenTaskId: liveTask2, KitchenStationId: liveDish2.ks, OrderItemId: liveOi2,
    BatchNumber: 1, Quantity: 2, Status: 'Pending', Priority: 1, EstimatedMinutes: liveDish2.prep,
    QueuedAt: liveOpenUtc, CookingAt: null, CookingCostSnapshot: null, ReadyAt: null, RestaurantId: R1_ID
  });
}

// 4.2. Upcoming Reservations (1 Confirmed tonight, 1 Pending tomorrow)
{
  const rConfId = uuid('70000000-0000-0000-0004-', 9001);
  db_restaurant.Reservation.push({
    ReservationId: rConfId,
    RestaurantId: R1_ID,
    RequestedAreaId: AREA_VIP,
    ContactName: CUSTOMERS[1].name,
    Phone: CUSTOMERS[1].phone,
    PartySize: 8,
    StartAt: vnToUtc(DEMO_DATE, '19:30:00'),
    EndAt: vnToUtc(DEMO_DATE, '21:30:00'),
    HoldUntil: vnToUtc(DEMO_DATE, '20:00:00'),
    Status: 'Confirmed',
    ApprovedByRef: U_MGR,
    ConfirmedAt: vnToUtc(DEMO_DATE, '11:00:00'),
    CancelledAt: null, CancelledByRef: null,
    CustomerUserRef: CUSTOMERS[1].userRef
  });
  db_restaurant.ReservationTable.push({ ReservationId: rConfId, TableId: TABLES[7].id }); // VIP02

  const rPendId = uuid('70000000-0000-0000-0004-', 9002);
  db_restaurant.Reservation.push({
    ReservationId: rPendId,
    RestaurantId: R1_ID,
    RequestedAreaId: AREA_GARDEN,
    ContactName: CUSTOMERS[3].name,
    Phone: CUSTOMERS[3].phone,
    PartySize: 4,
    StartAt: vnToUtc(DEMO_DATE, '18:30:00'),
    EndAt: vnToUtc(DEMO_DATE, '20:30:00'),
    HoldUntil: vnToUtc(DEMO_DATE, '19:00:00'),
    Status: 'Pending',
    ApprovedByRef: null, ConfirmedAt: null, CancelledAt: null, CancelledByRef: null,
    CustomerUserRef: CUSTOMERS[3].userRef
  });
}

// 4.3. Finalize Ingredient StockQuantity from exact FIFO lot balances (= SUM(StockMovement.QuantityChange))
ING.forEach(ing => {
  const finalBalance = getIngredientBalance(ing.id);
  db_inventory.Ingredient.push({
    IngredientId: ing.id,
    IngredientCode: ing.code,
    IngredientName: ing.name,
    BaseUnit: ing.unit,
    StockQuantity: finalBalance,
    LowStockThreshold: ing.low,
    IsActive: true,
    RestaurantId: R1_ID
  });
});

// 4.4. Finalize Customer LoyaltyTierId from actual cumulative EligibleSpend!
CUSTOMERS.forEach(c => {
  const matchedTier = LOYALTY_TIERS.find(t => c.spend >= t.requiredSpend) || LOYALTY_TIERS[LOYALTY_TIERS.length - 1];
  db_customer.Customer.push({
    CustomerId: c.id,
    NormalizedPhone: c.phone,
    CustomerName: c.name,
    LoyaltyTierId: matchedTier.id,
    RestaurantId: R1_ID
  });
});

// 4.5. Notification Outboxes
[
  { db: db_restaurant, key: 'EVT_TABLE_SESSION_OPENED',   payload: JSON.stringify({ event: 'SessionOpened', table: 'T01' }) },
  { db: db_ordering,   key: 'EVT_ORDER_CREATED_ORD001',   payload: JSON.stringify({ event: 'OrderCreated', orderNumber: 'ORD-20261105-01' }) },
  { db: db_billing,    key: 'EVT_BILL_PAID_HD001',        payload: JSON.stringify({ event: 'BillPaid', billNumber: 'HD-20261105-01' }) }
].forEach((item, idx) => {
  item.db.NotificationOutbox.push({
    NotificationOutboxId: uuid('90000000-0000-0000-0001-', idx + 1),
    RestaurantId: R1_ID,
    EventKey: item.key,
    Payload: item.payload,
    CreatedAt: vnToUtc('2026-11-05', '12:00:00'),
    NextAttemptAt: vnToUtc('2026-11-05', '12:05:00'),
    ProcessedAt: vnToUtc('2026-11-05', '12:01:00'),
    Attempts: 1,
    LastError: null
  });
});

// ==========================================
// Start a fresh demo-day shift for the default cashier; historical shifts are all closed.
db_billing.CashShift.push({
  CashShiftId: uuid('60000000-0000-0000-0001-', 9001), CashRegisterId: CASH_REG_ID,
  CashierUserRef: U_C1, OpeningCash: 1000000, OpenedAt: vnToUtc(DEMO_DATE, '00:00:00'),
  ClosedAt: null, Status: 'Active', RestaurantId: R1_ID
});

// 5. Normalize every dataset to the one-restaurant demo contract.
const databases = {
  IdentityDb: db_identity, RestaurantDb: db_restaurant, CatalogDb: db_catalog,
  InventoryDb: db_inventory, OrderingDb: db_ordering, CustomerDb: db_customer, BillingDb: db_billing
};
for (const tables of Object.values(databases)) {
  for (const [table, rows] of Object.entries(tables)) {
    tables[table] = rows;
  }
}
db_restaurant.Restaurant[0].RestaurantName = 'Sen Việt';
db_billing.PaymentProviderConfig = []; // Real PayOS credentials must be configured by the admin.
db_billing.ElectronicInvoice = []; // No fake fiscal authority submissions.
db_identity.UserSession = []; // Login must issue real tokens.
for (const row of db_identity.User.filter(row => row.RoleId === 'customer')) row.RestaurantId = null;
for (const reservation of db_restaurant.Reservation) {
  reservation.RequestedAreaId = null;
  reservation.EndAt = fmtUtcDate(new Date(new Date(reservation.StartAt.replace(' ', 'T') + 'Z').getTime() + 120 * 60000));
  reservation.HoldUntil = fmtUtcDate(new Date(new Date(reservation.StartAt.replace(' ', 'T') + 'Z').getTime() + 15 * 60000));
}
// A booking is confirmed by telephone; it never reserves particular tables.
db_restaurant.ReservationTable = [];
for (const bill of db_billing.Bill) {
  const checkout = db_billing.BillCheckout.find(row => row.BillId === bill.BillId);
  bill.CreatedAt = checkout.CreatedAt;
}
for (const customer of db_customer.Customer) customer.CreatedAt = '2026-01-01 00:00:00';
// Master data predates every historical operation; do not assign today's default timestamps.
for (const [tables, names] of [[db_restaurant, ['Restaurant', 'Area', 'Table']],
  [db_catalog, ['Category', 'Item', 'Option', 'OptionGroup']],
  [db_inventory, ['Ingredient', 'Unit']], [db_ordering, ['KitchenStation', 'KitchenAssignment']],
  [db_billing, ['CashRegister']]]) {
  for (const name of names) {
    for (const row of tables[name]) row.CreatedAt = '2026-01-01 00:00:00';
  }
}
// Financial snapshots must describe the quote actually paid, including explicit zero VAT/fees.
for (const payment of db_billing.OnlinePayments) {
  payment.ReportSnapshot = JSON.stringify({ Version: 1, OrderId: payment.OrderId, RestaurantId: R1_ID,
    SubTotal: payment.Amount, DiscountAmount: 0, VatAmount: 0, ServiceAmount: 0, TotalAmount: payment.Amount });
}
// Synthetic historical bank references are data for demo, never real provider payment links.
for (const row of [...db_billing.Payment, ...db_billing.OnlinePayments, ...db_ordering.Order]) {
  for (const field of ['CheckoutUrl', 'ProviderCheckoutUrl']) {
    if (row[field]) row[field] = `https://payments.example.invalid/demo/${row.OrderId || row.PaymentId}`;
  }
}
// The historical ledger is already settled. Only NEW API settlements enqueue loyalty work.
db_billing.LoyaltySettlementOutbox = [];

function writeSeedFile(fileName, dbData) {
  const filePath = path.join(SEED_DIR, fileName);
  let sql = `-- SYNTHETIC DEMO ONLY: one Sen Viet restaurant; no real payment verification or cloud assets.\n`;
  sql += `-- Demo date: ${DEMO_DATE}. Generated by scratch/generate_seeds.js --date=${DEMO_DATE}\n\n`;
  for (const [table, rows] of Object.entries(dbData)) {
    if (rows.length === 0) continue;
    const cols = [...new Set(rows.flatMap(row => Object.keys(row)))];
    sql += `-- Table: dbo.[${table}] (${rows.length} rows)\n`;
    sql += buildInserts(table, cols, rows);
  }
  fs.writeFileSync(filePath, sql, 'utf-8');
  console.log(`Generated ${fileName}: ${Object.values(dbData).reduce((sum, rows) => sum + rows.length, 0)} rows`);
}
// Record every table from the current schema, including deliberately empty workflow tables.
// A new table is visible in the manifest even when it has no applicable demo record.
for (const [database, tables] of Object.entries(databases)) {
  const schema = fs.readFileSync(path.join(SEED_DIR, '..', 'schema', database + '.sql'), 'utf-8');
  for (const match of schema.matchAll(/CREATE TABLE\s+(?:\[?dbo\]?\.)?\[?(\w+)\]?\s*\(/gi)) {
    if (!Object.hasOwn(tables, match[1])) tables[match[1]] = [];
  }
}
for (const [database, tables] of Object.entries(databases)) writeSeedFile(database + '.sql', tables);
const manifest = {
  demoDate: DEMO_DATE, restaurantId: R1_ID, restaurantName: 'Sen Việt',
  synthetic: true, password: '123',
  accounts: db_identity.User.map(row => ({ email: row.Email, userName: row.UserName, role: row.RoleId })),
  tables: TABLES.map(table => ({ tableId: table.id, tableCode: table.code,
    token: sha256Hex(`SENVIET_DEMO_QR_${table.code}`).toUpperCase() })),
  liveSessionId: uuid('70000000-0000-0000-0001-', 9001), liveTable: 'T03', liveCode: CUSTOMERS[0].phone.slice(-3),
  counts: Object.fromEntries(Object.entries(databases).map(([db, tables]) => [db,
    Object.fromEntries(Object.entries(tables).map(([table, rows]) => [table, rows.length]))]))
};
fs.writeFileSync(path.join(SEED_DIR, 'demo-manifest.json'), JSON.stringify(manifest, null, 2) + '\n');
