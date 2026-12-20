const fs = require('fs');
const path = require('path');
const crypto = require('crypto');

const dateArgument = process.argv.find(value => value.startsWith('--date='));
const DEMO_DATE = dateArgument ? dateArgument.slice(7) : '2026-12-14';
if (!/^\d{4}-\d{2}-\d{2}$/.test(DEMO_DATE) || new Date(DEMO_DATE).toISOString().slice(0, 10) !== DEMO_DATE) {
  throw new Error('Use --date=YYYY-MM-DD with a valid demo date.');
}

const SEED_DIR = path.resolve(__dirname, '..', 'docker', 'sql', 'seed');
const MARKER_START = '-- BEGIN EXTRA RESTAURANTS SEED (Bep Pho Hue & Hai San Bien Dong)';
const MARKER_END = '-- END EXTRA RESTAURANTS SEED';
const PWD_HASH = '$2a$11$36mwcLNIUUJz6qqA5XoxMe9TXyIYr5fKU6qy1a9GDbbNhpxVijQEa'; // '123'

function escapeSql(val) {
  if (val === null || val === undefined) return 'NULL';
  if (typeof val === 'number') return Number.isFinite(val) ? val.toString() : '0';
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
    chunks.push(`INSERT dbo.[${table}] (${colList}) VALUES\n${valuesList};`);
  }
  return chunks.join('\n\n') + '\n\n';
}

// Deterministic GUID builder: prefixHex is 2 chars (e.g. '21' or '22'), kindHex is 6 chars, groupHex is 4 chars, seq is integer
function makeUuid(p, kindHex, groupHex, seq) {
  const k = kindHex.padStart(6, '0').slice(-6);
  const g = groupHex.padStart(4, '0').slice(-4);
  const s = seq.toString(16).padStart(12, '0');
  return `${p}${k}-0000-0000-${g}-${s}`;
}

function sha256Hex(text) {
  return crypto.createHash('sha256').update(text).digest('hex');
}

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

function vnToUtc(dayStr, timeStr) {
  const [y, m, d] = dayStr.split('-').map(Number);
  const [hh, mm, ss] = timeStr.split(':').map(Number);
  return fmtUtcDate(new Date(Date.UTC(y, m - 1, d, hh - 7, mm, ss)));
}

function addMinutesUtc(utcStr, mins) {
  const d = new Date(utcStr.replace(' ', 'T') + 'Z');
  return fmtUtcDate(new Date(d.getTime() + mins * 60000));
}

function addDays(dayStr, delta) {
  const [y, m, d] = dayStr.split('-').map(Number);
  return fmtDateOnly(new Date(Date.UTC(y, m - 1, d + delta)));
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

// Simple deterministic PRNG (Mulberry32)
function makeRng(seed) {
  let a = seed >>> 0;
  return function () {
    a |= 0;
    a = (a + 0x6D2B79F5) | 0;
    let t = Math.imul(a ^ (a >>> 15), 1 | a);
    t = (t + Math.imul(t ^ (t >>> 7), 61 | t)) ^ t;
    return ((t ^ (t >>> 14)) >>> 0) / 4294967296;
  };
}

const IMAGES = {
  REST_HUE: 'https://images.unsplash.com/photo-1555396273-367ea4eb4db5',
  REST_SEA: 'https://images.unsplash.com/photo-1514933651103-005eec06c04b',
  APPETIZER: 'https://images.unsplash.com/photo-1512621776951-a57141f2eefd',
  FRIED: 'https://images.unsplash.com/photo-1467003909585-2f8a72700288',
  NOODLE: 'https://images.unsplash.com/photo-1546069901-ba9599a7e63c',
  RICE_BEEF: 'https://images.unsplash.com/photo-1432139555190-58524dae6a55',
  SEAFOOD: 'https://images.unsplash.com/photo-1559737558-2f5a35f4523b',
  SUSHI: 'https://images.unsplash.com/photo-1579871494447-9811cf80d66c',
  HOTPOT: 'https://images.unsplash.com/photo-1540420773420-3366772f4999',
  DESSERT: 'https://images.unsplash.com/photo-1488477181946-6428a0291777',
  DRINK: 'https://images.unsplash.com/photo-1613478223719-2ab802602423',
  COFFEE: 'https://images.unsplash.com/photo-1509042239860-f550ce710b93',
  AVATAR_1: 'https://images.unsplash.com/photo-1507003211169-0a1dd7228f2d',
  AVATAR_2: 'https://images.unsplash.com/photo-1494790108377-be9c29b29330',
};

// Link existing global customer accounts by phone where helpful
const GLOBAL_USER_BY_PHONE = {
  '0901234567': '10000000-0000-0000-0000-000000000021',
  '0912345678': '10000000-0000-0000-0000-000000000022',
  '0923456789': '10000000-0000-0000-0000-000000000023',
  '0934567890': '10000000-0000-0000-0000-000000000024',
  '0945678901': '10000000-0000-0000-0000-000000000025',
};

const RESTAURANTS_SPEC = [
  {
    prefix: '21',
    seed: 21001,
    qrTag: 'BEPHUE_DEMO_QR_',
    orderTag: 'BH',
    billTag: 'BH',
    providerBase: 26210000000n,
    restaurant: {
      name: 'Bếp Phố Huế',
      taxCode: '0401234567',
      address: 'Số 42 Bạch Đằng, Quận Hải Châu, Đà Nẵng',
      hotline: '02363456789',
      logoUrl: IMAGES.REST_HUE,
      lat: 16.0678,
      lon: 108.2240,
      openAt: '07:00:00',
      closeAt: '22:00:00',
    },
    staff: [
      { role: 'admin', userName: 'hue_admin', email: 'admin@bep-hue.test', phone: '0905000001', fullName: 'Trần Quang Huy (Admin)', avatar: IMAGES.AVATAR_1 },
      { role: 'manager', userName: 'hue_manager', email: 'manager@bep-hue.test', phone: '0905000002', fullName: 'Lê Thị Minh Tâm (Quản lý)', avatar: IMAGES.AVATAR_2 },
      { role: 'waiter', userName: 'hue_waiter1', email: 'waiter1@bep-hue.test', phone: '0905000003', fullName: 'Nguyễn Hữu Phước (Phục vụ 1)', avatar: null },
      { role: 'waiter', userName: 'hue_waiter2', email: 'waiter2@bep-hue.test', phone: '0905000004', fullName: 'Phạm Bảo Trâm (Phục vụ 2)', avatar: null },
      { role: 'cashier', userName: 'hue_cashier1', email: 'cashier1@bep-hue.test', phone: '0905000005', fullName: 'Võ Thị Thu Hà (Thu ngân)', avatar: null },
      { role: 'kitchen', userName: 'hue_kitchen_hot', email: 'kitchen_hot@bep-hue.test', phone: '0905000006', fullName: 'Đặng Công Sơn (Bếp nóng)', avatar: null, station: 0 },
      { role: 'kitchen', userName: 'hue_kitchen_cold', email: 'kitchen_cold@bep-hue.test', phone: '0905000007', fullName: 'Hồ Thị Lan (Quầy bánh Huế)', avatar: null, station: 1 },
      { role: 'kitchen', userName: 'hue_kitchen_bar', email: 'kitchen_bar@bep-hue.test', phone: '0905000008', fullName: 'Bùi Nhật Duy (Quầy chè & trà)', avatar: null, station: 2 },
      { role: 'inventory', userName: 'hue_inventory', email: 'inventory@bep-hue.test', phone: '0905000009', fullName: 'Phan Văn Tài (Thủ kho)', avatar: null },
    ],
    areas: [
      { code: 'MAIN', name: 'Tầng 1 - Sảnh Cố Đô', serviceType: 'DineIn', spaceType: 'Indoor' },
      { code: 'VIP', name: 'Tầng 2 - Phòng Ngự Thiện', serviceType: 'DineIn', spaceType: 'Indoor' },
      { code: 'BALCONY', name: 'Hiên Sông Hàn', serviceType: 'DineIn', spaceType: 'Outdoor' },
    ],
    tables: [
      { areaIdx: 0, code: 'H01', cap: 4, x: 10, y: 10 },
      { areaIdx: 0, code: 'H02', cap: 4, x: 22, y: 10 },
      { areaIdx: 0, code: 'H03', cap: 6, x: 34, y: 10 },
      { areaIdx: 0, code: 'H04', cap: 2, x: 46, y: 10 },
      { areaIdx: 1, code: 'SH01', cap: 10, x: 12, y: 30 },
      { areaIdx: 1, code: 'SH02', cap: 8, x: 28, y: 30 },
      { areaIdx: 2, code: 'BC01', cap: 4, x: 12, y: 50 },
      { areaIdx: 2, code: 'BC02', cap: 6, x: 26, y: 50 },
    ],
    liveTableCode: 'H02',
    liveCode: '567',
    stations: [
      { code: 'HOT', name: 'Bếp nóng Huế' },
      { code: 'COLD', name: 'Quầy bánh & khai vị' },
      { code: 'BAR', name: 'Quầy chè & trà cung đình' },
    ],
    ingredients: [
      { code: 'HUE_RICE', name: 'Gạo tấm & bột lọc Huế', unit: 'g', low: 4000, unitCost: 38, lotQty: 18000 },
      { code: 'HUE_BEEF', name: 'Thịt bắp bò tươi', unit: 'g', low: 3500, unitCost: 295, lotQty: 18000 },
      { code: 'HUE_PORK', name: 'Giò heo & chả cua Huế', unit: 'g', low: 3500, unitCost: 165, lotQty: 16000 },
      { code: 'HUE_ROAST', name: 'Thịt heo quay & nem lụi', unit: 'g', low: 3000, unitCost: 185, lotQty: 14000 },
      { code: 'HUE_SHRIMP', name: 'Tôm đất tươi miền Trung', unit: 'g', low: 2500, unitCost: 260, lotQty: 12000 },
      { code: 'HUE_BUN', name: 'Bún sợi to Huế', unit: 'g', low: 5000, unitCost: 24, lotQty: 26000 },
      { code: 'HUE_VEG', name: 'Rau sống & hoa chuối', unit: 'g', low: 4000, unitCost: 36, lotQty: 16000 },
      { code: 'HUE_BROTH', name: 'Mắm ruốc & cốt bún bò', unit: 'g', low: 2000, unitCost: 95, lotQty: 10000 },
      { code: 'HUE_CORN', name: 'Bắp non & đậu xanh', unit: 'g', low: 1500, unitCost: 55, lotQty: 8000 },
      { code: 'HUE_MILK', name: 'Sữa tươi & kem muối', unit: 'ml', low: 2500, unitCost: 42, lotQty: 12000 },
      { code: 'HUE_TEA', name: 'Trà thảo mộc cung đình', unit: 'g', low: 800, unitCost: 210, lotQty: 2500 },
      { code: 'HUE_SODA', name: 'Nước ngọt lon 330ml', unit: 'lon', low: 30, unitCost: 8500, lotQty: 120 },
    ],
    categories: [
      { code: 'APPETIZER', name: 'Khai vị & Bánh Huế' },
      { code: 'MAIN', name: 'Món bún & Cơm Huế' },
      { code: 'HOTPOT', name: 'Lẩu & Đặc sản miền Trung' },
      { code: 'DRINK', name: 'Chè & Trà cung đình' },
    ],
    items: [
      { catIdx: 0, code: 'BH-APP01', name: 'Bánh bèo chén tôm chấy (6 chén)', price: 42000, stIdx: 1, prep: 10, image: IMAGES.APPETIZER, ings: [[0, 100], [4, 50], [6, 30]] },
      { catIdx: 0, code: 'BH-APP02', name: 'Bánh bột lọc nhân tôm thịt', price: 45000, stIdx: 1, prep: 10, image: IMAGES.APPETIZER, ings: [[0, 90], [4, 55], [3, 35]] },
      { catIdx: 0, code: 'BH-APP03', name: 'Nem lụi Huế nướng sả (5 cây)', price: 65000, stIdx: 0, prep: 14, image: IMAGES.FRIED, ings: [[3, 140], [6, 60]] },
      { catIdx: 1, code: 'BH-BUN01', name: 'Bún bò Huế đặc biệt', price: 68000, stIdx: 0, prep: 12, image: IMAGES.NOODLE, ings: [[1, 110], [2, 90], [5, 190], [7, 40], [6, 40]] },
      { catIdx: 1, code: 'BH-BUN02', name: 'Bún bò Huế tái giò', price: 58000, stIdx: 0, prep: 12, image: IMAGES.NOODLE, ings: [[1, 90], [2, 60], [5, 180], [7, 35], [6, 35]] },
      { catIdx: 1, code: 'BH-COM01', name: 'Cơm hến Phú Vang', price: 45000, stIdx: 0, prep: 10, image: IMAGES.RICE_BEEF, ings: [[0, 140], [4, 45], [6, 60]] },
      { catIdx: 1, code: 'BH-BUN03', name: 'Bún thịt nướng nem lụi', price: 55000, stIdx: 0, prep: 12, image: IMAGES.NOODLE, ings: [[3, 120], [5, 170], [6, 50]] },
      { catIdx: 2, code: 'BH-KHO01', name: 'Bánh khoái cung đình', price: 75000, stIdx: 0, prep: 15, image: IMAGES.FRIED, ings: [[0, 110], [4, 70], [3, 60], [6, 60]] },
      { catIdx: 2, code: 'BH-LAU01', name: 'Lẩu bò nhúng mắm ruốc Huế', price: 289000, stIdx: 0, prep: 20, image: IMAGES.HOTPOT, ings: [[1, 260], [7, 120], [5, 250], [6, 150]] },
      { catIdx: 3, code: 'BH-DES01', name: 'Chè bắp Cồn Hến', price: 32000, stIdx: 2, prep: 5, image: IMAGES.DESSERT, ings: [[8, 90], [9, 40]] },
      { catIdx: 3, code: 'BH-DRK01', name: 'Trà cung đình bát bảo', price: 35000, stIdx: 2, prep: 5, image: IMAGES.DRINK, ings: [[10, 12]] },
      { catIdx: 3, code: 'BH-DRK02', name: 'Cà phê muối Huế', price: 32000, stIdx: 2, prep: 5, image: IMAGES.COFFEE, ings: [[9, 60]] },
    ],
    optionGroups: [
      {
        name: 'Topping Huế thêm',
        options: [
          { name: 'Thêm chả cua Huế', price: 20000, ings: [[2, 50]] },
          { name: 'Thêm bắp bò', price: 25000, ings: [[1, 50]] },
          { name: 'Thêm bún tươi', price: 10000, ings: [[5, 110]] },
        ],
        itemIdxs: [3, 4, 6],
        maxSel: 2,
      },
      {
        name: 'Độ cay kiểu Huế',
        options: [
          { name: 'Ít cay', price: 0, ings: [] },
          { name: 'Cay vừa', price: 0, ings: [] },
          { name: 'Cay chuẩn Huế', price: 0, ings: [] },
        ],
        itemIdxs: [3, 4, 5, 8],
        maxSel: 1,
      },
      {
        name: 'Mức đá',
        options: [
          { name: 'Đá bình thường', price: 0, ings: [] },
          { name: 'Ít đá', price: 0, ings: [] },
          { name: 'Không đá', price: 0, ings: [] },
        ],
        itemIdxs: [10, 11],
        maxSel: 1,
      },
    ],
    customers: [
      { phone: '0901234567', name: 'Nguyễn Văn An', weight: 6 },
      { phone: '0912345678', name: 'Trần Thị Bình', weight: 5 },
      { phone: '0905112233', name: 'Tôn Nữ Diệu Hương', weight: 5 },
      { phone: '0905223344', name: 'Nguyễn Phước Hưng', weight: 3 },
      { phone: '0905334455', name: 'Lê Hoàng Thảo Nhi', weight: 2 },
      { phone: '0905445566', name: 'Trịnh Văn Khánh', weight: 1 },
    ],
    promotions: [
      { name: 'Ưu đãi Cố Đô - Giảm 10% tổng hóa đơn', discountType: 'Percentage', value: 10, minSpend: 200000, usageLimit: 300, catIdx: null },
      { name: 'Combo Đặc sản Huế - Giảm 25.000đ', discountType: 'FixedAmount', value: 25000, minSpend: 150000, usageLimit: 200, catIdx: 1 },
    ],
    vouchers: [
      { code: 'BEPHUE2026', value: 40000, usageLimit: 100 },
      { code: 'HUEVIP', value: 80000, usageLimit: 50 },
      { code: 'CODOTRIAN', value: 20000, usageLimit: 150 },
    ],
    announcements: [
      { title: 'Cập nhật thực đơn mùa đông Bếp Phố Huế', message: 'Giới thiệu món Lẩu bò nhúng mắm ruốc mới, các bộ phận kiểm tra định lượng công thức trước ca trưa.', date: '2026-12-02' },
      { title: 'Kiểm tra an toàn vệ sinh thực phẩm đầu tháng 12', message: 'Nhân viên kho và bếp kiểm tra hạn sử dụng các lô mắm ruốc, bột lọc và thịt tươi.', date: '2026-12-08' },
    ],
    feedbackComments: [
      'Bún bò Huế chuẩn vị cay thơm, nước dùng đậm đà rất ngon!',
      'Bánh bèo và bánh bột lọc nóng hổi, phục vụ nhanh nhẹn.',
      'Không gian view sông Hàn thoáng mát, sẽ quay lại cùng gia đình.',
      'Cà phê muối béo ngậy vừa miệng, rất đáng thử.',
      'Lẩu bò nhúng mắm ruốc lạ miệng, rau tươi sạch sẽ.',
    ],
    vatRate: 0.08,
    serviceRate: 0.0,
    serviceEnabled: false,
  },
  {
    prefix: '22',
    seed: 22001,
    qrTag: 'BIENDONG_DEMO_QR_',
    orderTag: 'BD',
    billTag: 'BD',
    providerBase: 26220000000n,
    restaurant: {
      name: 'Hải Sản Biển Đông',
      taxCode: '0312345678',
      address: 'Số 88 Nguyễn Huệ, Quận 1, TP. Hồ Chí Minh',
      hotline: '02838234567',
      logoUrl: IMAGES.REST_SEA,
      lat: 10.7743,
      lon: 106.7034,
      openAt: '10:00:00',
      closeAt: '23:00:00',
    },
    staff: [
      { role: 'admin', userName: 'bd_admin', email: 'admin@bien-dong.test', phone: '0908000001', fullName: 'Nguyễn Minh Quân (Admin)', avatar: IMAGES.AVATAR_1 },
      { role: 'manager', userName: 'bd_manager', email: 'manager@bien-dong.test', phone: '0908000002', fullName: 'Huỳnh Ngọc Bích (Quản lý)', avatar: IMAGES.AVATAR_2 },
      { role: 'waiter', userName: 'bd_waiter1', email: 'waiter1@bien-dong.test', phone: '0908000003', fullName: 'Trương Quốc Đạt (Phục vụ 1)', avatar: null },
      { role: 'waiter', userName: 'bd_waiter2', email: 'waiter2@bien-dong.test', phone: '0908000004', fullName: 'Cao Mỹ Linh (Phục vụ 2)', avatar: null },
      { role: 'cashier', userName: 'bd_cashier1', email: 'cashier1@bien-dong.test', phone: '0908000005', fullName: 'Phạm Hồng Ngọc (Thu ngân)', avatar: null },
      { role: 'kitchen', userName: 'bd_kitchen_hot', email: 'kitchen_hot@bien-dong.test', phone: '0908000006', fullName: 'Lý Văn Hải (Bếp nướng & hấp)', avatar: null, station: 0 },
      { role: 'kitchen', userName: 'bd_kitchen_cold', email: 'kitchen_cold@bien-dong.test', phone: '0908000007', fullName: 'Đinh Tuấn Anh (Quầy sashimi & gỏi)', avatar: null, station: 1 },
      { role: 'kitchen', userName: 'bd_kitchen_bar', email: 'kitchen_bar@bien-dong.test', phone: '0908000008', fullName: 'Mai Phương Thảo (Quầy bar)', avatar: null, station: 2 },
      { role: 'inventory', userName: 'bd_inventory', email: 'inventory@bien-dong.test', phone: '0908000009', fullName: 'Vương Gia Bảo (Thủ kho)', avatar: null },
    ],
    areas: [
      { code: 'MAIN', name: 'Tầng 1 - Sảnh San Hô', serviceType: 'DineIn', spaceType: 'Indoor' },
      { code: 'ROOFTOP', name: 'Sân thượng Gió Biển', serviceType: 'DineIn', spaceType: 'Outdoor' },
      { code: 'VIP', name: 'Phòng VIP Đại Dương', serviceType: 'DineIn', spaceType: 'Indoor' },
    ],
    tables: [
      { areaIdx: 0, code: 'B01', cap: 4, x: 10, y: 10 },
      { areaIdx: 0, code: 'B02', cap: 4, x: 22, y: 10 },
      { areaIdx: 0, code: 'B03', cap: 6, x: 34, y: 10 },
      { areaIdx: 0, code: 'B04', cap: 8, x: 48, y: 10 },
      { areaIdx: 1, code: 'RT01', cap: 4, x: 12, y: 32 },
      { areaIdx: 1, code: 'RT02', cap: 6, x: 28, y: 32 },
      { areaIdx: 2, code: 'GV01', cap: 12, x: 12, y: 52 },
      { areaIdx: 2, code: 'GV02', cap: 10, x: 30, y: 52 },
    ],
    liveTableCode: 'B02',
    liveCode: '678',
    stations: [
      { code: 'HOT', name: 'Bếp nướng & hấp hải sản' },
      { code: 'COLD', name: 'Quầy sashimi & gỏi biển' },
      { code: 'BAR', name: 'Quầy bar & nước ép' },
    ],
    ingredients: [
      { code: 'BD_SHRIMP', name: 'Tôm sú tươi size lớn', unit: 'g', low: 3500, unitCost: 310, lotQty: 22000 },
      { code: 'BD_SQUID', name: 'Mực lá tươi Phú Quốc', unit: 'g', low: 3000, unitCost: 270, lotQty: 18000 },
      { code: 'BD_SALMON', name: 'Cá hồi Na Uy phi lê', unit: 'g', low: 2500, unitCost: 420, lotQty: 14000 },
      { code: 'BD_SCALLOP', name: 'Sò điệp & hàu sữa', unit: 'g', low: 3000, unitCost: 240, lotQty: 16000 },
      { code: 'BD_CRAB', name: 'Cua biển Cà Mau', unit: 'g', low: 3000, unitCost: 390, lotQty: 16000 },
      { code: 'BD_RICE', name: 'Gạo tám thơm chiên giòn', unit: 'g', low: 4000, unitCost: 34, lotQty: 18000 },
      { code: 'BD_NOODLE', name: 'Mì trứng & bún hải sản', unit: 'g', low: 4000, unitCost: 28, lotQty: 18000 },
      { code: 'BD_VEG', name: 'Ngó sen, rau củ & hành mỡ', unit: 'g', low: 4000, unitCost: 42, lotQty: 18000 },
      { code: 'BD_BUTTER', name: 'Bơ lạt & sốt me đặc biệt', unit: 'g', low: 1500, unitCost: 115, lotQty: 8000 },
      { code: 'BD_PASSION', name: 'Cốt chanh dây & mật ong', unit: 'ml', low: 2000, unitCost: 65, lotQty: 10000 },
      { code: 'BD_SODA', name: 'Nước ngọt Coca / Soda lon', unit: 'lon', low: 40, unitCost: 9000, lotQty: 160 },
      { code: 'BD_ICE', name: 'Sữa kem & thạch biển xanh', unit: 'ml', low: 2000, unitCost: 45, lotQty: 10000 },
    ],
    categories: [
      { code: 'APPETIZER', name: 'Gỏi & Khai vị biển' },
      { code: 'GRILL', name: 'Hải sản nướng & hấp' },
      { code: 'HOTPOT', name: 'Lẩu & Cơm hải sản' },
      { code: 'DRINK', name: 'Nước ép & Tráng miệng' },
    ],
    items: [
      { catIdx: 0, code: 'BD-APP01', name: 'Gỏi ngó sen tôm mực', price: 115000, stIdx: 1, prep: 12, image: IMAGES.APPETIZER, ings: [[0, 90], [1, 80], [7, 90]] },
      { catIdx: 0, code: 'BD-APP02', name: 'Sò điệp nướng mỡ hành (6 con)', price: 125000, stIdx: 0, prep: 12, image: IMAGES.SEAFOOD, ings: [[3, 180], [7, 40], [8, 25]] },
      { catIdx: 0, code: 'BD-SAS01', name: 'Sashimi cá hồi Na Uy (150g)', price: 165000, stIdx: 1, prep: 10, image: IMAGES.SUSHI, ings: [[2, 150], [7, 30]] },
      { catIdx: 1, code: 'BD-GRL01', name: 'Tôm sú nướng muối ớt', price: 185000, stIdx: 0, prep: 16, image: IMAGES.SEAFOOD, ings: [[0, 260], [7, 40]] },
      { catIdx: 1, code: 'BD-GRL02', name: 'Mực lá hấp gừng hành', price: 175000, stIdx: 0, prep: 15, image: IMAGES.SEAFOOD, ings: [[1, 250], [7, 60]] },
      { catIdx: 1, code: 'BD-CRB01', name: 'Cua Cà Mau rang me', price: 320000, stIdx: 0, prep: 20, image: IMAGES.SEAFOOD, ings: [[4, 420], [8, 70], [7, 30]] },
      { catIdx: 1, code: 'BD-SAL01', name: 'Cá hồi áp chảo sốt bơ chanh', price: 215000, stIdx: 0, prep: 15, image: IMAGES.FRIED, ings: [[2, 180], [8, 45], [7, 50]] },
      { catIdx: 2, code: 'BD-LAU01', name: 'Lẩu hải sản Biển Đông', price: 389000, stIdx: 0, prep: 22, image: IMAGES.HOTPOT, ings: [[0, 200], [1, 180], [3, 140], [6, 250], [7, 150]] },
      { catIdx: 2, code: 'BD-COM01', name: 'Cơm chiên hải sản hoàng kim', price: 105000, stIdx: 0, prep: 12, image: IMAGES.RICE_BEEF, ings: [[5, 180], [0, 70], [1, 60], [7, 40]] },
      { catIdx: 2, code: 'BD-MI01', name: 'Mì xào hải sản giòn', price: 110000, stIdx: 0, prep: 12, image: IMAGES.NOODLE, ings: [[6, 170], [0, 70], [1, 60], [7, 60]] },
      { catIdx: 3, code: 'BD-DRK01', name: 'Nước ép chanh dây mật ong', price: 45000, stIdx: 2, prep: 5, image: IMAGES.DRINK, ings: [[9, 100], [11, 30]] },
      { catIdx: 3, code: 'BD-DRK02', name: 'Soda biển xanh / Coca lon', price: 28000, stIdx: 2, prep: 3, image: IMAGES.DRINK, ings: [[10, 1]] },
    ],
    optionGroups: [
      {
        name: 'Topping hải sản thêm',
        options: [
          { name: 'Thêm tôm sú nướng', price: 45000, ings: [[0, 80]] },
          { name: 'Thêm mực tươi', price: 40000, ings: [[1, 80]] },
          { name: 'Thêm chén cơm chiên', price: 20000, ings: [[5, 120]] },
        ],
        itemIdxs: [7, 8, 9],
        maxSel: 2,
      },
      {
        name: 'Chọn sốt chế biến',
        options: [
          { name: 'Sốt me chua ngọt', price: 0, ings: [] },
          { name: 'Sốt bơ tỏi thơm', price: 15000, ings: [[8, 20]] },
          { name: 'Muối ớt không cay', price: 0, ings: [] },
        ],
        itemIdxs: [3, 5, 6],
        maxSel: 1,
      },
      {
        name: 'Lượng đá',
        options: [
          { name: 'Đá bình thường', price: 0, ings: [] },
          { name: 'Ít đá', price: 0, ings: [] },
          { name: 'Không đá', price: 0, ings: [] },
        ],
        itemIdxs: [10, 11],
        maxSel: 1,
      },
    ],
    customers: [
      { phone: '0901234567', name: 'Nguyễn Văn An', weight: 6 },
      { phone: '0923456789', name: 'Lê Hoàng Cường', weight: 5 },
      { phone: '0908112233', name: 'Lâm Gia Hân', weight: 5 },
      { phone: '0908223344', name: 'Nguyễn Quốc Thịnh', weight: 3 },
      { phone: '0908334455', name: 'Phan Ngọc Ánh', weight: 2 },
      { phone: '0908445566', name: 'Trần Minh Khôi', weight: 1 },
    ],
    promotions: [
      { name: 'Đại tiệc Hải sản - Giảm 10% đơn từ 500k', discountType: 'Percentage', value: 10, minSpend: 500000, usageLimit: 300, catIdx: null },
      { name: 'Ưu đãi Gia đình - Giảm 50.000đ', discountType: 'FixedAmount', value: 50000, minSpend: 400000, usageLimit: 200, catIdx: 1 },
    ],
    vouchers: [
      { code: 'BIENDONG2026', value: 60000, usageLimit: 100 },
      { code: 'SEAFOODVIP', value: 120000, usageLimit: 50 },
      { code: 'SUMMERBEACH', value: 30000, usageLimit: 150 },
    ],
    announcements: [
      { title: 'Nhập lô cua biển Cà Mau & cá hồi Na Uy cuối tuần', message: 'Thủ kho kiểm tra nhiệt độ bảo quản và cập nhật phiếu nhập theo đúng lô FIFO.', date: '2026-12-03' },
      { title: 'Chương trình tri ân hội viên sân thượng Gió Biển', message: 'Nhân viên phục vụ giới thiệu voucher SEAFOODVIP cho nhóm khách từ 4 người trở lên.', date: '2026-12-09' },
    ],
    feedbackComments: [
      'Hải sản tươi sống ngọt thịt, cua rang me xuất sắc!',
      'Sashimi cá hồi béo tươi, bài trí đẹp mắt.',
      'Tôm sú nướng muối ớt thơm lừng, rất hợp đi nhóm bạn.',
      'View sân thượng gió mát, nhân viên hỗ trợ chu đáo.',
      'Lẩu hải sản đầy ắp topping, nước dùng thanh chua vừa vị.',
    ],
    vatRate: 0.08,
    serviceRate: 0.05,
    serviceEnabled: true,
  },
];

// Global combined DB rows to append
const db_identity = {
  User: [], AuditLog: [], Notification: [], NotificationRecipient: [],
  Announcement: [], NotificationSetting: [],
};
const db_restaurant = {
  Restaurant: [], Area: [], OpeningHour: [], Table: [],
  RestaurantStaff: [], Qr: [], Reservation: [],
  TableSession: [], SessionTable: [], GuestAccess: [], ServiceRequest: [],
};
const db_catalog = {
  Category: [], Item: [], Price: [], OptionGroup: [],
  Option: [], ItemOptionGroup: [], RecipeVersion: [],
  RecipeIngredient: [], RecipeMedia: [],
};
const db_inventory = {
  Unit: [], Ingredient: [], IngredientUnit: [],
  GoodsReceipt: [], GoodsReceiptItem: [], StockIssue: [],
  Stocktake: [], StocktakeItem: [], StockMovement: [],
};
const db_ordering = {
  KitchenStation: [], KitchenAssignment: [],
  Cart: [], CheckoutLock: [],
  Order: [], OrderItem: [], OrderItemOption: [],
  KitchenTask: [], Event: [], ServiceRecord: [],
};
const db_customer = {
  LoyaltyTier: [], LoyaltyPolicy: [], Customer: [],
  LoyaltyEntry: [], FeedbackAccess: [], Feedback: [], FeedbackItem: [],
};
const db_billing = {
  DiscountLimit: [], TaxFeePolicy: [], Promotion: [], PromotionTarget: [],
  Voucher: [], CashRegister: [], CashShift: [], ShiftReport: [],
  Bill: [], BillLine: [], BillCheckout: [], BillAdjustment: [],
  Payment: [], CashMovement: [], CashHandover: [],
  OnlinePayments: [], PaymentWebhook: [], ReceiptPrint: [],
  VoucherRedemption: [],
};

const manifestExtras = [];

for (const spec of RESTAURANTS_SPEC) {
  const p = spec.prefix;
  const rng = makeRng(spec.seed);
  const pick = arr => arr[Math.floor(rng() * arr.length)];
  const restId = makeUuid(p, '000000', '0000', 1);

  // Restaurant
  db_restaurant.Restaurant.push({
    RestaurantId: restId,
    RestaurantName: spec.restaurant.name,
    TaxCode: spec.restaurant.taxCode,
    Address: spec.restaurant.address,
    Hotline: spec.restaurant.hotline,
    LogoUrl: spec.restaurant.logoUrl,
    TimeZone: 'Asia/Ho_Chi_Minh',
    Latitude: spec.restaurant.lat,
    Longitude: spec.restaurant.lon,
    CreatedAt: '2026-01-01 00:00:00',
  });

  // Staff Users + RestaurantStaff
  const staffIds = {};
  const waiters = [];
  const kitchens = [];
  spec.staff.forEach((s, idx) => {
    const uid = makeUuid(p, '010000', '0000', idx + 1);
    db_identity.User.push({
      UserId: uid,
      RoleId: s.role,
      UserName: s.userName,
      Email: s.email,
      PhoneNumber: s.phone,
      FullName: s.fullName,
      AvatarUrl: s.avatar,
      PasswordHash: PWD_HASH,
      IsActive: true,
      CreatedAt: '2026-01-01 00:00:00',
      UpdatedAt: null,
      RestaurantId: restId,
      ProvisioningPending: false,
    });
    db_restaurant.RestaurantStaff.push({
      RestaurantId: restId,
      UserIdRef: uid,
      IsActive: true,
    });
    if (s.role === 'manager') staffIds.manager = uid;
    if (s.role === 'cashier') staffIds.cashier = uid;
    if (s.role === 'inventory') staffIds.inventory = uid;
    if (s.role === 'admin') staffIds.admin = uid;
    if (s.role === 'waiter') waiters.push(uid);
    if (s.role === 'kitchen') kitchens.push({ uid, stationIdx: s.station });
  });

  // Notification settings
  ['OrderCreated', 'LowStockAlert', 'ShiftClosed', 'ServiceRequestCall', 'CancellationRequested'].forEach(t => {
    db_identity.NotificationSetting.push({ RestaurantId: restId, Type: t, Enabled: true });
  });

  // Areas & OpeningHours
  const areaIds = spec.areas.map((a, idx) => {
    const id = makeUuid(p, '020000', '0000', idx + 1);
    db_restaurant.Area.push({
      AreaId: id,
      RestaurantId: restId,
      AreaCode: a.code,
      AreaName: a.name,
      ServiceType: a.serviceType,
      SpaceType: a.spaceType,
      IsActive: true,
      CreatedAt: '2026-01-01 00:00:00',
    });
    return id;
  });

  for (let d = 0; d <= 6; d++) {
    db_restaurant.OpeningHour.push({
      OpeningHourId: makeUuid(p, '020001', '0000', d + 1),
      RestaurantId: restId,
      DayOfWeek: d,
      OpenAt: spec.restaurant.openAt,
      CloseAt: spec.restaurant.closeAt,
    });
  }

  // Tables & QRs
  const manifestTables = [];
  const tables = spec.tables.map((t, idx) => {
    const id = makeUuid(p, '020002', '0000', idx + 1);
    db_restaurant.Table.push({
      TableId: id,
      AreaId: areaIds[t.areaIdx],
      TableCode: t.code,
      Capacity: t.cap,
      PositionX: t.x,
      PositionY: t.y,
      IsActive: true,
      CleaningStatus: 'Clean',
      CreatedAt: '2026-01-01 00:00:00',
    });
    const qrToken = sha256Hex(`${spec.qrTag}${t.code}`).toUpperCase();
    db_restaurant.Qr.push({
      QrId: makeUuid(p, '020003', '0000', idx + 1),
      TableId: id,
      TokenHash: sha256Hex(qrToken),
      CreatedAt: '2026-01-01 00:00:00',
      RevokedAt: null,
      ImageUrl: null,
    });
    manifestTables.push({ tableId: id, tableCode: t.code, token: qrToken });
    return { ...t, id };
  });

  // Kitchen Stations & Assignments
  const stationIds = spec.stations.map((s, idx) => {
    const id = makeUuid(p, '030000', '0000', idx + 1);
    db_ordering.KitchenStation.push({
      KitchenStationId: id,
      KitchenStationCode: s.code,
      KitchenStationName: s.name,
      IsActive: true,
      RestaurantId: restId,
      CreatedAt: '2026-01-01 00:00:00',
    });
    return id;
  });
  kitchens.forEach(k => {
    db_ordering.KitchenAssignment.push({
      KitchenStationId: stationIds[k.stationIdx],
      UserRef: k.uid,
      RestaurantId: restId,
      CreatedAt: '2026-01-01 00:00:00',
    });
  });

  // Units
  const unitDefs = [
    { code: 'g', name: 'Gram' },
    { code: 'kg', name: 'Kilogram' },
    { code: 'ml', name: 'Milliliter' },
    { code: 'l', name: 'Lít' },
    { code: 'lon', name: 'Lon' },
    { code: 'qua', name: 'Quả' },
  ];
  const unitIdByCode = {};
  unitDefs.forEach((u, idx) => {
    const id = makeUuid(p, '040000', '0000', idx + 1);
    unitIdByCode[u.code] = id;
    db_inventory.Unit.push({
      UnitId: id,
      Code: u.code,
      Name: u.name,
      RestaurantId: restId,
      CreatedAt: '2026-01-01 00:00:00',
    });
  });

  // Ingredients + IngredientUnit conversions
  const ingredients = spec.ingredients.map((ing, idx) => {
    const id = makeUuid(p, '040001', '0000', idx + 1);
    const obj = {
      IngredientId: id,
      IngredientCode: ing.code,
      IngredientName: ing.name,
      BaseUnit: ing.unit,
      StockQuantity: 0,
      LowStockThreshold: ing.low,
      IsActive: true,
      RestaurantId: restId,
      CreatedAt: '2026-01-01 00:00:00',
      _unitCost: ing.unitCost,
      _lotQty: ing.lotQty,
    };
    db_inventory.Ingredient.push(obj);
    if (ing.unit === 'g') {
      db_inventory.IngredientUnit.push({ IngredientId: id, UnitId: unitIdByCode['kg'], ConversionFactor: 1000, RestaurantId: restId });
    } else if (ing.unit === 'ml') {
      db_inventory.IngredientUnit.push({ IngredientId: id, UnitId: unitIdByCode['l'], ConversionFactor: 1000, RestaurantId: restId });
    }
    return obj;
  });

  // FIFO Lots: 3 GoodsReceipts spanning 2026-11-28, 2026-12-04, 2026-12-10
  const lotQueues = {}; // ingId -> array of { lotId, remaining, costPerBase }
  ingredients.forEach(ing => { lotQueues[ing.IngredientId] = []; });

  let movementSeq = 1;
  let grItemSeq = 1;
  const grDates = [
    { day: addDays(DEMO_DATE, -16), factor: 1.0, costMult: 0.98 },
    { day: addDays(DEMO_DATE, -10), factor: 1.0, costMult: 1.0 },
    { day: addDays(DEMO_DATE, -4), factor: 1.0, costMult: 1.02 },
  ];
  grDates.forEach((gd, gIdx) => {
    const grId = makeUuid(p, '040002', '0000', gIdx + 1);
    const ts = vnToUtc(gd.day, '06:30:00');
    db_inventory.GoodsReceipt.push({
      GoodsReceiptId: grId,
      ReceiptCode: `GR-${spec.orderTag}-${gd.day.replace(/-/g, '')}-0${gIdx + 1}`,
      Status: 'Confirmed',
      CreatedByRef: staffIds.inventory,
      CreatedAt: ts,
      ConfirmAt: addMinutesUtc(ts, 15),
      Note: `Phiếu nhập kho định kỳ đợt ${gIdx + 1} - ${spec.restaurant.name}`,
      RestaurantId: restId,
    });
    ingredients.forEach(ing => {
      const lotId = makeUuid(p, '040003', '0000', grItemSeq++);
      const qty = ing._lotQty * gd.factor;
      let inputUnitId = unitIdByCode[ing.BaseUnit];
      let conv = 1;
      if (ing.BaseUnit === 'g') {
        inputUnitId = unitIdByCode['kg'];
        conv = 1000;
      } else if (ing.BaseUnit === 'ml') {
        inputUnitId = unitIdByCode['l'];
        conv = 1000;
      }
      const inputQty = round6(qty / conv);
      const costPerBase = round2(ing._unitCost * gd.costMult);
      const purchaseAmount = round2(qty * costPerBase);
      db_inventory.GoodsReceiptItem.push({
        GoodsReceiptItemId: lotId,
        GoodsReceiptId: grId,
        IngredientId: ing.IngredientId,
        ReceivedQuantity: qty,
        ExpiryDate: addDays(gd.day, ing.BaseUnit === 'lon' ? 180 : 14),
        InputUnitId: inputUnitId,
        InputQuantity: inputQty,
        ConversionFactorSnapshot: conv,
        PurchaseAmount: purchaseAmount,
        RestaurantId: restId,
      });
      db_inventory.StockMovement.push({
        StockMovementId: makeUuid(p, '040004', '0000', movementSeq++),
        IngredientId: ing.IngredientId,
        GoodsReceiptItemId: lotId,
        StocktakeItemId: null,
        MovementType: 'Receipt',
        QuantityChange: qty,
        CookingEventRef: null,
        KitchenTaskRef: null,
        CookingCostSnapshot: null,
        OrderItemRef: null,
        PerformedByRef: staffIds.inventory,
        Reason: `Nhập kho GR-${spec.orderTag}-${gd.day.replace(/-/g, '')}-0${gIdx + 1}`,
        CreatedAt: addMinutesUtc(ts, 15),
        StockIssueId: null,
        RestaurantId: restId,
      });
      ing.StockQuantity = round6(ing.StockQuantity + qty);
      lotQueues[ing.IngredientId].push({ lotId, remaining: qty, costPerBase: purchaseAmount / qty });
    });
  });

  function consumeFifo(ingId, qtyNeeded, cookingMeta) {
    const queue = lotQueues[ingId];
    let left = round6(qtyNeeded);
    let totalCost = 0;
    for (const lot of queue) {
      if (left <= 0) break;
      if (lot.remaining <= 0) continue;
      const take = round6(Math.min(lot.remaining, left));
      lot.remaining = round6(lot.remaining - take);
      left = round6(left - take);
      const cost = round8(take * lot.costPerBase);
      totalCost += cost;
      db_inventory.StockMovement.push({
        StockMovementId: makeUuid(p, '040004', '0000', movementSeq++),
        IngredientId: ingId,
        GoodsReceiptItemId: lot.lotId,
        StocktakeItemId: null,
        MovementType: 'Cooking',
        QuantityChange: -take,
        CookingEventRef: cookingMeta.eventId,
        KitchenTaskRef: cookingMeta.taskId,
        CookingCostSnapshot: cost,
        OrderItemRef: cookingMeta.orderItemId,
        PerformedByRef: cookingMeta.chefId,
        Reason: cookingMeta.reason,
        CreatedAt: cookingMeta.at,
        StockIssueId: cookingMeta.stockIssueId,
        RestaurantId: restId,
      });
      const ingObj = ingredients.find(x => x.IngredientId === ingId);
      ingObj.StockQuantity = round6(ingObj.StockQuantity - take);
    }
    if (left > 0.0001) {
      throw new Error(`Insufficient FIFO stock for ${ingId} in ${spec.restaurant.name} (short ${left})`);
    }
    return totalCost;
  }

  // Catalog: Categories, Items, Prices, OptionGroups, Options, Recipes
  const catIds = spec.categories.map((c, idx) => {
    const id = makeUuid(p, '050000', '0000', idx + 1);
    db_catalog.Category.push({
      CategoryId: id,
      CategoryCode: c.code,
      CategoryName: c.name,
      IsActive: true,
      RestaurantId: restId,
      CreatedAt: '2026-01-01 00:00:00',
    });
    return id;
  });

  let recipeIngSeq = 1;
  let recipeVerSeq = 1;
  const items = spec.items.map((it, idx) => {
    const id = makeUuid(p, '050001', '0000', idx + 1);
    db_catalog.Item.push({
      ItemId: id,
      CategoryId: catIds[it.catIdx],
      ItemCode: it.code,
      ItemName: it.name,
      Description: `Đặc sản ${spec.restaurant.name} - ${it.name}`,
      ImageUrl: it.image,
      Availability: 'Available',
      KitchenStationRef: stationIds[it.stIdx],
      PreparationTimeMinutes: it.prep,
      RestaurantRef: restId,
      CreatedAt: '2026-01-01 00:00:00',
    });
    db_catalog.Price.push({
      PriceId: makeUuid(p, '050002', '0000', idx + 1),
      ItemId: id,
      Channel: 'AllChannels',
      Amount: it.price,
      EffectiveFrom: '2026-01-01 00:00:00',
      EffectiveTo: null,
      DailyStart: null,
      DailyEnd: null,
      RestaurantId: restId,
    });
    const rvId = makeUuid(p, '050003', '0000', recipeVerSeq++);
    db_catalog.RecipeVersion.push({
      RecipeVersionId: rvId,
      ItemId: id,
      OptionId: null,
      Version: 1,
      EffectiveFrom: '2026-01-01 00:00:00',
      EffectiveTo: null,
      Instructions: `Chế biến ${it.name} theo tiêu chuẩn bếp ${spec.restaurant.name}.`,
      RestaurantId: restId,
    });
    it.ings.forEach(([ingIdx, qty]) => {
      const ing = ingredients[ingIdx];
      db_catalog.RecipeIngredient.push({
        RecipeIngredientId: makeUuid(p, '050004', '0000', recipeIngSeq++),
        RecipeVersionId: rvId,
        IngredientRef: ing.IngredientId,
        UnitRef: unitIdByCode[ing.BaseUnit],
        Quantity: qty,
        BaseQuantitySnapshot: qty,
        ConversionFactorSnapshot: 1,
        RestaurantId: restId,
      });
    });
    db_catalog.RecipeMedia.push({
      RecipeMediaId: makeUuid(p, '050005', '0000', idx + 1),
      RecipeVersionId: rvId,
      MediaType: 'image',
      Url: it.image,
      DisplayOrder: 1,
      RestaurantId: restId,
    });
    return {
      ...it,
      id,
      rvId,
      stationId: stationIds[it.stIdx],
      chefId: (kitchens.find(k => k.stationIdx === it.stIdx) || kitchens[0]).uid,
      options: [],
    };
  });

  let optSeq = 1;
  spec.optionGroups.forEach((og, ogIdx) => {
    const ogId = makeUuid(p, '050006', '0000', ogIdx + 1);
    db_catalog.OptionGroup.push({
      OptionGroupId: ogId,
      OptionGroupName: og.name,
      RestaurantId: restId,
      CreatedAt: '2026-01-01 00:00:00',
    });
    const createdOpts = og.options.map(o => {
      const oId = makeUuid(p, '050007', '0000', optSeq++);
      db_catalog.Option.push({
        OptionId: oId,
        OptionGroupId: ogId,
        OptionName: o.name,
        ExtraPrice: o.price,
        Availability: 'Available',
        RestaurantId: restId,
        CreatedAt: '2026-01-01 00:00:00',
      });
      if (o.ings.length > 0) {
        const rvId = makeUuid(p, '050003', '0000', recipeVerSeq++);
        db_catalog.RecipeVersion.push({
          RecipeVersionId: rvId,
          ItemId: null,
          OptionId: oId,
          Version: 1,
          EffectiveFrom: '2026-01-01 00:00:00',
          EffectiveTo: null,
          Instructions: `Chuẩn bị tùy chọn ${o.name}.`,
          RestaurantId: restId,
        });
        o.ings.forEach(([ingIdx, qty]) => {
          const ing = ingredients[ingIdx];
          db_catalog.RecipeIngredient.push({
            RecipeIngredientId: makeUuid(p, '050004', '0000', recipeIngSeq++),
            RecipeVersionId: rvId,
            IngredientRef: ing.IngredientId,
            UnitRef: unitIdByCode[ing.BaseUnit],
            Quantity: qty,
            BaseQuantitySnapshot: qty,
            ConversionFactorSnapshot: 1,
            RestaurantId: restId,
          });
        });
      }
      return { id: oId, name: o.name, price: o.price, ings: o.ings };
    });
    og.itemIdxs.forEach(itemIdx => {
      db_catalog.ItemOptionGroup.push({
        ItemId: items[itemIdx].id,
        OptionGroupId: ogId,
        MinSelection: 0,
        MaxSelection: og.maxSel,
        RestaurantId: restId,
      });
      items[itemIdx].options.push(...createdOpts);
    });
  });

  // CustomerDb: Tiers, Policy, Customers
  const tierBronzeId = makeUuid(p, '060000', '0000', 1);
  const tierSilverId = makeUuid(p, '060000', '0000', 2);
  const tierGoldId = makeUuid(p, '060000', '0000', 3);
  const tierDiamondId = makeUuid(p, '060000', '0000', 4);
  const tiers = [
    { id: tierDiamondId, code: 'DIAMOND', name: 'Thành viên Kim Cương', requiredSpend: 10000000, discountPercent: 15 },
    { id: tierGoldId, code: 'GOLD', name: 'Thành viên Vàng', requiredSpend: 5000000, discountPercent: 10 },
    { id: tierSilverId, code: 'SILVER', name: 'Thành viên Bạc', requiredSpend: 2000000, discountPercent: 5 },
    { id: tierBronzeId, code: 'BRONZE', name: 'Thành viên Đồng', requiredSpend: 0, discountPercent: 0 },
  ];
  tiers.slice().reverse().forEach(t => {
    db_customer.LoyaltyTier.push({
      LoyaltyTierId: t.id,
      LoyaltyTierCode: t.code,
      LoyaltyTierName: t.name,
      RequiredSpend: t.requiredSpend,
      DiscountPercent: t.discountPercent,
      RestaurantId: restId,
    });
  });
  const policyId = makeUuid(p, '060001', '0000', 1);
  db_customer.LoyaltyPolicy.push({
    PolicyId: policyId,
    Version: 1,
    SpendPerPoint: 1000,
    MoneyPerRedeemedPoint: 100,
    EffectiveFrom: '2026-01-01 00:00:00',
    RestaurantId: restId,
  });
  const customers = spec.customers.map((c, idx) => {
    const obj = {
      CustomerId: makeUuid(p, '060002', '0000', idx + 1),
      NormalizedPhone: c.phone,
      CustomerName: c.name,
      LoyaltyTierId: tierBronzeId,
      RestaurantId: restId,
      CreatedAt: '2026-01-01 00:00:00',
      _weight: c.weight,
      _spend: 0,
      _points: 0,
      _userRef: GLOBAL_USER_BY_PHONE[c.phone] || null,
    };
    db_customer.Customer.push(obj);
    return obj;
  });
  const custPool = [];
  customers.forEach(c => { for (let i = 0; i < c._weight; i++) custPool.push(c); });

  // Billing Config
  db_billing.DiscountLimit.push(
    { DiscountLimitId: makeUuid(p, '070000', '0000', 1), RoleRef: null, UserRef: staffIds.manager, LimitType: 'Percentage', MaximumValue: 20, EffectiveFrom: '2026-01-01 00:00:00', RestaurantId: restId },
    { DiscountLimitId: makeUuid(p, '070000', '0000', 2), RoleRef: null, UserRef: staffIds.cashier, LimitType: 'Percentage', MaximumValue: 10, EffectiveFrom: '2026-01-01 00:00:00', RestaurantId: restId },
  );
  db_billing.TaxFeePolicy.push({
    TaxFeePolicyId: makeUuid(p, '070001', '0000', 1),
    Version: 1,
    VatRate: spec.vatRate,
    ServiceRate: spec.serviceRate,
    ServiceEnabled: spec.serviceEnabled,
    EffectiveFrom: '2026-01-01 00:00:00',
    RestaurantId: restId,
  });
  const promotions = spec.promotions.map((pr, idx) => {
    const id = makeUuid(p, '070002', '0000', idx + 1);
    db_billing.Promotion.push({
      PromotionId: id,
      PromotionName: pr.name,
      DiscountType: pr.discountType,
      Type: 'Order',
      DiscountValue: pr.value,
      UsageLimit: pr.usageLimit,
      MinimumSpend: pr.minSpend,
      StartAt: '2026-10-01 00:00:00',
      EndAt: '2026-12-31 16:59:59',
      IsActive: true,
      RestaurantId: restId,
    });
    db_billing.PromotionTarget.push({
      PromotionTargetId: makeUuid(p, '070003', '0000', idx + 1),
      PromotionId: id,
      ItemRef: null,
      CategoryRef: pr.catIdx === null ? null : catIds[pr.catIdx],
      Role: 'AppliesTo',
      RequiredQuantity: 1,
      RestaurantId: restId,
    });
    return { ...pr, id };
  });
  const vouchers = spec.vouchers.map((v, idx) => {
    const id = makeUuid(p, '070004', '0000', idx + 1);
    db_billing.Voucher.push({
      VoucherId: id,
      NormalizedVoucherCode: v.code,
      DiscountType: 'FixedAmount',
      DiscountValue: v.value,
      MaximumDiscount: v.value,
      UsageLimit: v.usageLimit,
      StartAt: '2026-10-01 00:00:00',
      EndAt: '2026-12-31 16:59:59',
      IsActive: true,
      RestaurantId: restId,
    });
    return { ...v, id };
  });
  const cashRegisterId = makeUuid(p, '070005', '0000', 1);
  db_billing.CashRegister.push({
    CashRegisterId: cashRegisterId,
    RestaurantId: restId,
    Code: 'DEFAULT',
    CreatedAt: '2026-01-01 00:00:00',
  });

  // Historical days: 14 days before DEMO_DATE
  let shiftSeq = 1;
  let shiftReportSeq = 1;
  let sessionSeq = 1;
  let orderSeq = 1;
  let orderItemSeq = 1;
  let orderOptSeq = 1;
  let ktSeq = 1;
  let evSeq = 1;
  let srSeq = 1;
  let billSeq = 1;
  let blSeq = 1;
  let paySeq = 1;
  let cmSeq = 1;
  let adjSeq = 1;
  let stockIssueSeq = 1;
  let loyaltySeq = 1;
  let fbSeq = 1;
  let fbiSeq = 1;
  let auditSeq = 1;
  let notifSeq = 1;
  let resSeq = 1;
  let onlineCodeCounter = 1n;

  for (let dayOffset = -14; dayOffset <= -1; dayOffset++) {
    const dayStr = addDays(DEMO_DATE, dayOffset);
    const dayTag = dayStr.replace(/-/g, '');
    const openingCash = 1000000;
    const shiftId = makeUuid(p, '070006', '0000', shiftSeq++);
    const shiftOpenAt = vnToUtc(dayStr, '09:00:00');
    const shiftCloseAt = vnToUtc(dayStr, '22:30:00');
    db_billing.CashShift.push({
      CashShiftId: shiftId,
      CashRegisterId: cashRegisterId,
      CashierUserRef: staffIds.cashier,
      OpeningCash: openingCash,
      OpenedAt: shiftOpenAt,
      ClosedAt: shiftCloseAt,
      Status: 'Closed',
      RestaurantId: restId,
    });
    db_identity.AuditLog.push({
      AuditLogId: makeUuid(p, '010001', '0000', auditSeq++),
      UserId: staffIds.cashier,
      Action: 'OPEN_SHIFT',
      EntityName: 'CashShift',
      EntityId: shiftId,
      OldValue: null,
      NewValue: JSON.stringify({ openingCash }),
      IpAddress: '192.168.10.21',
      CreatedAt: shiftOpenAt,
    });

    let shiftCashSales = 0;
    // 4 dine-in orders per day => 56 historical dine-in orders per restaurant
    for (let sIdx = 0; sIdx < 4; sIdx++) {
      const table = tables[(sIdx + Math.abs(dayOffset)) % tables.length];
      const waiter = waiters[sIdx % waiters.length];
      const cust = rng() < 0.78 ? pick(custPool) : null;
      const openHour = 11 + sIdx * 2 + (sIdx >= 2 ? 2 : 0);
      const openedAt = vnToUtc(dayStr, `${pad(openHour)}:10:00`);
      const closedAt = addMinutesUtc(openedAt, 50);
      const sessionId = makeUuid(p, '020005', '0000', sessionSeq++);
      const joinCode = cust ? cust.NormalizedPhone.slice(-3) : '123';

      let resId = null;
      if (sIdx === 1 && Math.abs(dayOffset) % 3 === 0) {
        resId = makeUuid(p, '020004', '0000', resSeq++);
        const startAt = addMinutesUtc(openedAt, -10);
        db_restaurant.Reservation.push({
          ReservationId: resId,
          RestaurantId: restId,
          RequestedAreaId: null,
          ContactName: cust ? cust.CustomerName : 'Khách đặt bàn trước',
          Phone: cust ? cust.NormalizedPhone : '0909887766',
          PartySize: Math.min(table.cap, 4),
          StartAt: startAt,
          EndAt: addMinutesUtc(startAt, 120),
          HoldUntil: addMinutesUtc(startAt, 15),
          Status: 'CheckedIn',
          ApprovedByRef: staffIds.manager,
          ConfirmedAt: addMinutesUtc(startAt, -180),
          CancelledAt: null,
          CancelledByRef: null,
          CustomerUserRef: cust ? cust._userRef : null,
        });
      }

      db_restaurant.TableSession.push({
        TableSessionId: sessionId,
        ReservationId: resId,
        PartySize: Math.min(table.cap, 2 + (sIdx % 3) * 2),
        Status: 'Closed',
        OpenedAt: openedAt,
        ClosedAt: closedAt,
        OpenedByRef: waiter,
        JoinCodeHash: joinCodeHash(joinCode, sessionId),
        JoinCodeSetAt: openedAt,
        LoyaltyCustomerRef: cust ? cust.CustomerId : null,
        PrebillPrintedAt: closedAt,
      });
      db_restaurant.SessionTable.push({
        SessionTableId: makeUuid(p, '020006', '0000', sessionSeq - 1),
        TableSessionId: sessionId,
        TableId: table.id,
        AssignedAt: openedAt,
        ReleasedAt: closedAt,
        ChangedByRef: waiter,
        MoveReason: null,
      });
      db_restaurant.GuestAccess.push({
        GuestAccessId: makeUuid(p, '020007', '0000', sessionSeq - 1),
        TableSessionId: sessionId,
        TokenHash: sha256Hex(`DEMO_GUEST_${sessionId}`),
        CreatedAt: openedAt,
        ExpiredAt: addMinutesUtc(closedAt, 60),
        RevokedAt: closedAt,
      });
      db_restaurant.ServiceRequest.push({
        ServiceRequestId: makeUuid(p, '020008', '0000', sessionSeq - 1),
        TableSessionId: sessionId,
        Type: 'Payment',
        Status: 'Completed',
        RequestedAt: addMinutesUtc(openedAt, 20),
        AcknowledgedAt: addMinutesUtc(openedAt, 21),
        CompletedAt: addMinutesUtc(openedAt, 24),
        HandledByRef: waiter,
      });
      db_ordering.Cart.push({
        CartId: makeUuid(p, '030001', '0000', sessionSeq - 1),
        TableSessionRef: sessionId,
        GuestAccessRef: makeUuid(p, '020007', '0000', sessionSeq - 1),
        ExpiredAt: addMinutesUtc(closedAt, 60),
        CustomerUserRef: null,
        RestaurantRef: restId,
      });

      const ordId = makeUuid(p, '030002', '0000', orderSeq++);
      const ordNumber = `ORD-${spec.orderTag}-${dayTag}-${pad(sIdx + 1)}`;
      db_ordering.Order.push({
        OrderId: ordId,
        OrderNumber: ordNumber,
        TableSessionRef: sessionId,
        CustomerRef: cust ? cust.CustomerId : null,
        Channel: 'DineIn',
        CreatedByRef: waiter,
        IdempotencyKey: `DINEIN_${ordId}`,
        RequestHash: sha256Hex(`REQ_${ordId}`),
        CreatedAt: openedAt,
        Status: 'Served',
        ConfirmedAt: openedAt,
        ConfirmedByRef: waiter,
        RestaurantRef: restId,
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
        RefundReference: null,
      });

      const stockIssueId = makeUuid(p, '040005', '0000', stockIssueSeq++);
      const cookAt = addMinutesUtc(openedAt, 5);
      db_inventory.StockIssue.push({
        StockIssueId: stockIssueId,
        CreatedByRef: kitchens[0].uid,
        CreatedAt: cookAt,
        Reason: `Chế biến đơn tại bàn ${ordNumber}`,
        RequestHash: sha256Hex(`ISSUE_${ordId}`),
        RestaurantId: restId,
      });

      // Pick 2-3 distinct items
      const chosenIdxs = new Set();
      const targetCount = 2 + (sIdx % 2);
      while (chosenIdxs.size < targetCount) {
        chosenIdxs.add(Math.floor(rng() * items.length));
      }

      const billId = makeUuid(p, '070008', '0000', billSeq++);
      const billLines = [];
      const orderItemsCreated = [];

      for (const itemIdx of chosenIdxs) {
        const it = items[itemIdx];
        const qty = it.catIdx === 2 ? 1 : (rng() < 0.35 ? 2 : 1);
        const oiId = makeUuid(p, '030003', '0000', orderItemSeq++);
        db_ordering.OrderItem.push({
          OrderItemId: oiId,
          OrderId: ordId,
          ItemRef: it.id,
          RecipeVersionRef: it.rvId,
          OriginalTableRef: table.id,
          ComboGroupId: null,
          NameSnapshot: it.name,
          UnitPriceSnapshot: it.price,
          Quantity: qty,
          CancelledQuantity: 0,
          Note: null,
          Status: 'Served',
          RestaurantId: restId,
        });
        orderItemsCreated.push({ oiId, it, qty });

        const chosenOpts = [];
        if (it.options.length > 0 && rng() < 0.45) {
          const opt = pick(it.options);
          chosenOpts.push(opt);
          db_ordering.OrderItemOption.push({
            Id: makeUuid(p, '030004', '0000', orderOptSeq++),
            OrderItemId: oiId,
            OptionRef: opt.id,
            NameSnapshot: opt.name,
            ExtraPriceSnapshot: opt.price,
            Quantity: 1,
            RestaurantId: restId,
          });
        }

        const ktId = makeUuid(p, '030005', '0000', ktSeq++);
        const evQueued = makeUuid(p, '030006', '0000', evSeq++);
        const evCook = makeUuid(p, '030006', '0000', evSeq++);
        const evReady = makeUuid(p, '030006', '0000', evSeq++);
        const readyAt = addMinutesUtc(cookAt, it.prep);
        const servedAt = addMinutesUtc(readyAt, 3);

        let rawCost = 0;
        for (const [ingIdx, perPortion] of it.ings) {
          rawCost += consumeFifo(ingredients[ingIdx].IngredientId, perPortion * qty, {
            eventId: evCook,
            taskId: ktId,
            orderItemId: oiId,
            chefId: it.chefId,
            reason: `Chế biến ${it.name} x${qty}`,
            at: cookAt,
            stockIssueId,
          });
        }
        for (const opt of chosenOpts) {
          for (const [ingIdx, perPortion] of opt.ings) {
            rawCost += consumeFifo(ingredients[ingIdx].IngredientId, perPortion * qty, {
              eventId: evCook,
              taskId: ktId,
              orderItemId: oiId,
              chefId: it.chefId,
              reason: `Chế biến tùy chọn ${opt.name} x${qty}`,
              at: cookAt,
              stockIssueId,
            });
          }
        }
        const cookingCost = round2(rawCost);

        db_ordering.KitchenTask.push({
          KitchenTaskId: ktId,
          KitchenStationId: it.stationId,
          OrderItemId: oiId,
          BatchNumber: 1,
          Quantity: qty,
          Status: 'Served',
          Priority: 1,
          EstimatedMinutes: it.prep,
          QueuedAt: openedAt,
          CookingAt: cookAt,
          CookingCostSnapshot: cookingCost,
          ReadyAt: readyAt,
          RestaurantId: restId,
        });
        db_ordering.Event.push(
          { EventId: evQueued, KitchenTaskId: ktId, FromStatus: null, ToStatus: 'Queued', ActorUserRef: waiter, OccurredAt: openedAt, RestaurantId: restId },
          { EventId: evCook, KitchenTaskId: ktId, FromStatus: 'Queued', ToStatus: 'Cooking', ActorUserRef: it.chefId, OccurredAt: cookAt, RestaurantId: restId },
          { EventId: evReady, KitchenTaskId: ktId, FromStatus: 'Cooking', ToStatus: 'Ready', ActorUserRef: it.chefId, OccurredAt: readyAt, RestaurantId: restId },
        );
        db_ordering.ServiceRecord.push({
          ServiceRecordId: makeUuid(p, '030007', '0000', srSeq++),
          OrderItemId: oiId,
          QuantityServed: qty,
          WaiterUserRef: waiter,
          ServedAt: servedAt,
          IdempotencyKey: `SRV_${oiId}`,
          RestaurantId: restId,
        });

        const optExtra = chosenOpts.reduce((s, o) => s + o.price, 0);
        const unitPriceFinal = round2(it.price + optExtra);
        const snapshot = {
          SourceFingerprint: sha256Hex(`${ordId}:${oiId}:${unitPriceFinal}`),
          OrderId: ordId,
          ItemId: it.id,
          Name: it.name,
          Status: 'Served',
          BaseUnitPrice: it.price,
          Options: chosenOpts.map(o => ({ OptionId: o.id, Name: o.name, Quantity: 1, ExtraPrice: o.price })),
        };
        billLines.push({
          BillLineId: makeUuid(p, '070009', '0000', blSeq++),
          BillId: billId,
          OrderItemRef: oiId,
          TableSessionRef: sessionId,
          OriginalTableRef: table.id,
          ComboGroupRef: null,
          ItemSnapshot: JSON.stringify(snapshot),
          Quantity: qty,
          UnitPriceSnapshot: unitPriceFinal,
          DiscountAllocated: 0,
          VatAllocated: 0,
          ServiceAllocated: 0,
          CogsSnapshot: cookingCost,
          RestaurantId: restId,
        });
      }

      const subTotal = round2(billLines.reduce((s, l) => s + l.Quantity * l.UnitPriceSnapshot, 0));
      let discountAmount = 0;
      if (sIdx === 0 && subTotal >= promotions[0].minSpend) {
        discountAmount = round2((subTotal * promotions[0].value) / 100);
        db_billing.BillAdjustment.push({
          BillAdjustmentId: makeUuid(p, '07000a', '0000', adjSeq++),
          BillId: billId,
          VoucherId: null,
          PromotionId: promotions[0].id,
          Type: 'Promotion',
          Amount: discountAmount,
          RuleSnapshot: JSON.stringify({ PromotionId: promotions[0].id, DiscountType: 'Percentage', DiscountValue: promotions[0].value }),
          ActorUserRef: staffIds.cashier,
          Reason: promotions[0].name,
          RestaurantId: restId,
        });
      } else if (dayOffset % 4 === 0 && sIdx === 2 && subTotal > vouchers[0].value + 50000) {
        discountAmount = vouchers[0].value;
        db_billing.BillAdjustment.push({
          BillAdjustmentId: makeUuid(p, '07000a', '0000', adjSeq++),
          BillId: billId,
          VoucherId: vouchers[0].id,
          PromotionId: null,
          Type: 'Voucher',
          Amount: discountAmount,
          RuleSnapshot: JSON.stringify({ VoucherCode: vouchers[0].code, DiscountValue: vouchers[0].value }),
          ActorUserRef: staffIds.cashier,
          Reason: `Áp dụng voucher ${vouchers[0].code}`,
          RestaurantId: restId,
        });
        db_billing.VoucherRedemption.push({
          VoucherRedemptionId: makeUuid(p, '07000b', '0000', adjSeq - 1),
          VoucherId: vouchers[0].id,
          BillId: billId,
          Status: 'Committed',
          ReservedUntil: addMinutesUtc(closedAt, -10),
          CommittedAt: closedAt,
          RestaurantId: restId,
        });
      }

      const taxableBase = Math.max(0, round2(subTotal - discountAmount));
      const vatAmount = round2(taxableBase * spec.vatRate);
      const serviceAmount = spec.serviceEnabled ? round2(taxableBase * spec.serviceRate) : 0;
      const totalAmount = Math.round(subTotal - discountAmount + vatAmount + serviceAmount);

      allocateAcrossLines(billLines, subTotal, discountAmount, (l, v) => { l.DiscountAllocated = v; });
      allocateAcrossLines(billLines, subTotal, vatAmount, (l, v) => { l.VatAllocated = v; });
      allocateAcrossLines(billLines, subTotal, serviceAmount, (l, v) => { l.ServiceAllocated = v; });

      db_billing.Bill.push({
        BillId: billId,
        RestaurantId: restId,
        BillNumber: `BILL-${spec.billTag}-${dayTag}-${pad(sIdx + 1)}`,
        CustomerRef: cust ? cust.CustomerId : null,
        Status: 'Paid',
        SubTotal: subTotal,
        DiscountAmount: discountAmount,
        VatRateSnapshot: spec.vatRate,
        ServiceRateSnapshot: spec.serviceRate,
        VatAmount: vatAmount,
        ServiceAmount: serviceAmount,
        TotalAmount: totalAmount,
        Currency: 'VND',
        PrebillPrintedAt: closedAt,
        PaidAt: closedAt,
        CreatedAt: addMinutesUtc(closedAt, -5),
      });
      billLines.forEach(bl => db_billing.BillLine.push(bl));

      const checkoutId = makeUuid(p, '07000c', '0000', billSeq - 1);
      const srcHash = sha256Hex(`CHK_${billId}`);
      db_ordering.CheckoutLock.push({
        CheckoutId: checkoutId,
        BillIdRef: billId,
        TableSessionRef: sessionId,
        SourceHash: srcHash,
        Status: 'Released',
        CreatedAt: addMinutesUtc(closedAt, -5),
        ReleasedAt: closedAt,
        RestaurantId: restId,
      });
      db_billing.BillCheckout.push({
        CheckoutId: checkoutId,
        BillId: billId,
        TableSessionRef: sessionId,
        SourceHash: srcHash,
        Status: 'Paid',
        CreatedAt: addMinutesUtc(closedAt, -5),
        ReleasedAt: closedAt,
        RestaurantId: restId,
        CashRegisterId: cashRegisterId,
        SubmittedAt: closedAt,
        PreparedByRef: staffIds.cashier,
        PreparedAt: addMinutesUtc(closedAt, -5),
        PresentedAt: addMinutesUtc(closedAt, -3),
      });

      const payId = makeUuid(p, '07000d', '0000', paySeq++);
      const isCash = sIdx % 2 === 0;
      if (isCash) {
        const cashReceived = Math.ceil(totalAmount / 50000) * 50000;
        const changeAmount = cashReceived - totalAmount;
        db_billing.Payment.push({
          PaymentId: payId,
          BillId: billId,
          CashShiftId: shiftId,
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
          PaidAt: closedAt,
          VerificationSource: 'Cashier',
          ConfirmedByRef: staffIds.cashier,
          EvidenceUrl: null,
          RestaurantId: restId,
        });
        db_billing.CashHandover.push({
          PaymentId: payId,
          WaiterUserRef: waiter,
          CashierUserRef: staffIds.cashier,
          CollectedAt: closedAt,
          ConfirmedAt: closedAt,
          ConfirmedAmount: cashReceived,
          Status: 'Confirmed',
          RestaurantId: restId,
        });
        db_billing.CashMovement.push({
          CashMovementId: makeUuid(p, '07000e', '0000', cmSeq++),
          CashShiftId: shiftId,
          PaymentId: payId,
          Type: 'Sale',
          SignedAmount: totalAmount,
          Reason: `Thu tiền mặt BILL-${spec.billTag}-${dayTag}-${pad(sIdx + 1)}`,
          PostedAt: closedAt,
          IdempotencyKey: `CM:${payId}`,
          RestaurantId: restId,
        });
        shiftCashSales += totalAmount;
      } else {
        const orderCode = (spec.providerBase + 1000n + BigInt(paySeq)).toString();
        db_billing.Payment.push({
          PaymentId: payId,
          BillId: billId,
          CashShiftId: shiftId,
          MethodCode: 'BankTransfer',
          Status: 'Paid',
          Amount: totalAmount,
          CashReceived: null,
          ChangeAmount: null,
          ProviderPaymentLinkId: `LINK_${orderCode}`,
          ProviderCheckoutUrl: `https://payments.example.invalid/demo/${payId}`,
          ProviderQrCode: null,
          ProviderOrderCode: orderCode,
          ProviderTransactionId: `TX-${orderCode}`,
          IdempotencyKey: `PayOS:${orderCode}`,
          ExpiredAt: addMinutesUtc(closedAt, 15),
          PaidAt: closedAt,
          VerificationSource: 'PayOSQuery',
          ConfirmedByRef: null,
          EvidenceUrl: null,
          RestaurantId: restId,
        });
        db_billing.PaymentWebhook.push({
          PaymentWebhookId: makeUuid(p, '07000f', '0000', paySeq - 1),
          PaymentId: payId,
          Provider: 'PayOS',
          DedupeKey: `WH_${orderCode}`,
          PayloadHash: sha256Hex(`WH_${orderCode}`),
          SignatureValid: true,
          ReceivedAt: closedAt,
          ProcessedAt: closedAt,
          ProcessingStatus: 'Processed',
          RestaurantId: restId,
        });
      }

      db_billing.ReceiptPrint.push({
        ReceiptPrintId: makeUuid(p, '070010', '0000', paySeq - 1),
        BillId: billId,
        Type: 'Receipt',
        CopyNumber: 1,
        PrintedByRef: staffIds.cashier,
        PrintedAt: closedAt,
        RestaurantId: restId,
      });

      // Loyalty
      if (cust) {
        const earned = Math.floor(totalAmount / 1000);
        db_customer.LoyaltyEntry.push({
          LoyaltyEntryId: makeUuid(p, '060003', '0000', loyaltySeq++),
          CustomerId: cust.CustomerId,
          BillRef: billId,
          RefundRef: null,
          PolicyId: policyId,
          Type: 'Earn',
          SignedPoint: earned,
          EligibleSpend: totalAmount,
          SourceEventId: `BILL-${billId.replace(/-/g, '')}`,
          PostedAt: closedAt,
          RestaurantId: restId,
        });
        cust._spend += totalAmount;
        cust._points += earned;

        if (cust._points >= 500 && rng() < 0.2) {
          db_customer.LoyaltyEntry.push({
            LoyaltyEntryId: makeUuid(p, '060003', '0000', loyaltySeq++),
            CustomerId: cust.CustomerId,
            BillRef: billId,
            RefundRef: null,
            PolicyId: policyId,
            Type: 'Redeem',
            SignedPoint: -100,
            EligibleSpend: 0,
            SourceEventId: `REDEEM-${billId.replace(/-/g, '')}`,
            PostedAt: closedAt,
            RestaurantId: restId,
          });
          cust._points -= 100;
        }
      }

      // Feedback (~50% of dine-in orders)
      if (sIdx % 2 === 0) {
        const accId = makeUuid(p, '060004', '0000', fbSeq);
        const fbId = makeUuid(p, '060005', '0000', fbSeq++);
        db_customer.FeedbackAccess.push({
          FeedbackAccessId: accId,
          OrderRef: ordId,
          TokenHash: sha256Hex(`FB_${ordId}`),
          ExpiredAt: addMinutesUtc(closedAt, 1440),
          UsedAt: addMinutesUtc(closedAt, 45),
          RestaurantId: restId,
        });
        db_customer.Feedback.push({
          FeedbackId: fbId,
          AccessId: accId,
          OrderRef: ordId,
          CustomerId: cust ? cust.CustomerId : null,
          Star: rng() < 0.25 ? 4 : 5,
          Comment: pick(spec.feedbackComments),
          SubmittedAt: addMinutesUtc(closedAt, 45),
          RestaurantId: restId,
        });
        const firstOi = orderItemsCreated[0];
        db_customer.FeedbackItem.push({
          FeedbackItemId: makeUuid(p, '060006', '0000', fbiSeq++),
          FeedbackId: fbId,
          OrderItemRef: firstOi.oiId,
          Star: 5,
          Comment: `${firstOi.it.name} rất ngon!`,
          RestaurantId: restId,
        });
      }
    }

    // Add 1 Takeaway order every 2 days (7 takeaway orders per restaurant)
    if (Math.abs(dayOffset) % 2 === 0) {
      const cust = customers[Math.abs(dayOffset) % 2];
      const custUserId = cust._userRef || GLOBAL_USER_BY_PHONE['0901234567'];
      const ordId = makeUuid(p, '030002', '0000', orderSeq++);
      const ordNumber = `TA-${spec.orderTag}-${dayTag}-01`;
      const createdAt = vnToUtc(dayStr, '17:30:00');
      const paidAt = addMinutesUtc(createdAt, 4);
      const readyAt = addMinutesUtc(paidAt, 18);
      const completedAt = addMinutesUtc(readyAt, 12);
      const pickupCode = `${spec.orderTag}${pad(Math.abs(dayOffset))}9`;
      const chosenItems = [items[0], items[3]];
      let quoteTotal = 0;

      const stockIssueId = makeUuid(p, '040005', '0000', stockIssueSeq++);
      db_inventory.StockIssue.push({
        StockIssueId: stockIssueId,
        CreatedByRef: kitchens[0].uid,
        CreatedAt: paidAt,
        Reason: `Chế biến đơn mang đi ${ordNumber}`,
        RequestHash: sha256Hex(`ISSUE_${ordId}`),
        RestaurantId: restId,
      });

      const orderCodeNum = spec.providerBase + onlineCodeCounter++;
      db_ordering.Order.push({
        OrderId: ordId,
        OrderNumber: ordNumber,
        TableSessionRef: null,
        CustomerRef: cust.CustomerId,
        Channel: 'Takeaway',
        CreatedByRef: custUserId,
        IdempotencyKey: `TAKEAWAY_${ordId}`,
        RequestHash: sha256Hex(`TA_REQ_${ordId}`),
        CreatedAt: createdAt,
        Status: 'Completed',
        ConfirmedAt: paidAt,
        ConfirmedByRef: staffIds.cashier,
        RestaurantRef: restId,
        CustomerUserRef: custUserId,
        PickupName: cust.CustomerName,
        PickupPhone: cust.NormalizedPhone,
        PickupAt: readyAt,
        PickupCode: pickupCode,
        PaymentStatus: 'Paid',
        CheckoutUrl: `https://payments.example.invalid/demo/${ordId}`,
        CancellationRequested: false,
        RejectionRequested: false,
        CancellationReason: null,
        ReadyForPickupAt: readyAt,
        CompletedAt: completedAt,
        RefundedAt: null,
        RefundBankName: null,
        RefundAccountNumber: null,
        RefundAccountHolder: null,
        RefundReference: null,
      });

      for (const it of chosenItems) {
        const oiId = makeUuid(p, '030003', '0000', orderItemSeq++);
        db_ordering.OrderItem.push({
          OrderItemId: oiId,
          OrderId: ordId,
          ItemRef: it.id,
          RecipeVersionRef: it.rvId,
          OriginalTableRef: null,
          ComboGroupId: null,
          NameSnapshot: it.name,
          UnitPriceSnapshot: it.price,
          Quantity: 1,
          CancelledQuantity: 0,
          Note: 'Đóng gói mang đi',
          Status: 'Served',
          RestaurantId: restId,
        });
        quoteTotal += it.price;
        const ktId = makeUuid(p, '030005', '0000', ktSeq++);
        const evCook = makeUuid(p, '030006', '0000', evSeq++);
        let rawCost = 0;
        for (const [ingIdx, perPortion] of it.ings) {
          rawCost += consumeFifo(ingredients[ingIdx].IngredientId, perPortion, {
            eventId: evCook,
            taskId: ktId,
            orderItemId: oiId,
            chefId: it.chefId,
            reason: `Mang đi ${it.name} x1`,
            at: paidAt,
            stockIssueId,
          });
        }
        db_ordering.KitchenTask.push({
          KitchenTaskId: ktId,
          KitchenStationId: it.stationId,
          OrderItemId: oiId,
          BatchNumber: 1,
          Quantity: 1,
          Status: 'Served',
          Priority: 1,
          EstimatedMinutes: it.prep,
          QueuedAt: paidAt,
          CookingAt: paidAt,
          CookingCostSnapshot: round2(rawCost),
          ReadyAt: readyAt,
          RestaurantId: restId,
        });
        db_ordering.Event.push(
          { EventId: makeUuid(p, '030006', '0000', evSeq++), KitchenTaskId: ktId, FromStatus: null, ToStatus: 'Queued', ActorUserRef: staffIds.cashier, OccurredAt: paidAt, RestaurantId: restId },
          { EventId: evCook, KitchenTaskId: ktId, FromStatus: 'Queued', ToStatus: 'Cooking', ActorUserRef: it.chefId, OccurredAt: paidAt, RestaurantId: restId },
          { EventId: makeUuid(p, '030006', '0000', evSeq++), KitchenTaskId: ktId, FromStatus: 'Cooking', ToStatus: 'Ready', ActorUserRef: it.chefId, OccurredAt: readyAt, RestaurantId: restId },
        );
      }

      db_billing.OnlinePayments.push({
        OrderId: ordId,
        RestaurantId: restId,
        CustomerUserId: custUserId,
        ProviderOrderCode: Number(orderCodeNum),
        Amount: quoteTotal,
        Status: 'Paid',
        LinkId: `LINK_TA_${orderCodeNum}`,
        CheckoutUrl: `https://payments.example.invalid/demo/${ordId}`,
        ExpiresAt: addMinutesUtc(createdAt, 15),
        PaidAt: paidAt,
        TransactionReference: `TX-ONLINE-${orderCodeNum}`,
        RefundReason: null,
        RefundReference: null,
        RefundEvidence: null,
        RefundVerifiedBy: null,
        RefundedAt: null,
        ReportSnapshot: JSON.stringify({
          Version: 1,
          OrderId: ordId,
          RestaurantId: restId,
          SubTotal: quoteTotal,
          DiscountAmount: 0,
          VatAmount: 0,
          ServiceAmount: 0,
          TotalAmount: quoteTotal,
        }),
      });
    }

    const expectedCash = openingCash + shiftCashSales;
    db_billing.ShiftReport.push({
      ShiftReportId: makeUuid(p, '070007', '0000', shiftReportSeq++),
      CashShiftId: shiftId,
      ExpectedCash: expectedCash,
      ActualCash: expectedCash,
      CashHandleOver: shiftCashSales,
      DifferenceReason: null,
      ClosedAt: shiftCloseAt,
      RestaurantId: restId,
    });
    db_identity.AuditLog.push({
      AuditLogId: makeUuid(p, '010001', '0000', auditSeq++),
      UserId: staffIds.cashier,
      Action: 'CLOSE_SHIFT',
      EntityName: 'CashShift',
      EntityId: shiftId,
      OldValue: JSON.stringify({ status: 'Active' }),
      NewValue: JSON.stringify({ status: 'Closed', expectedCash }),
      IpAddress: '192.168.10.21',
      CreatedAt: shiftCloseAt,
    });
    const nId = makeUuid(p, '010002', '0000', notifSeq++);
    db_identity.Notification.push({
      NotificationId: nId,
      RestaurantId: restId,
      EventKey: `EVT_${spec.orderTag}_DAILY_${dayStr}`,
      Type: 'DailySummary',
      Title: `Báo cáo ca ${spec.restaurant.name} ngày ${dayStr}`,
      Message: `Đã chốt sổ quỹ và hoàn tất ca vận hành ngày ${dayStr}.`,
      EntityType: 'CashShift',
      EntityId: shiftId,
      CreatedAt: shiftCloseAt,
      Suppressed: false,
    });
    db_identity.NotificationRecipient.push({
      NotificationId: nId,
      UserId: staffIds.manager,
      IsCustomer: false,
      ReadAt: dayOffset === -1 ? null : shiftCloseAt,
    });
  }

  // Reconcile Customer LoyaltyTierId based on final EligibleSpend
  for (const cust of customers) {
    const tier = tiers.find(t => cust._spend >= t.requiredSpend) || tiers[tiers.length - 1];
    cust.LoyaltyTierId = tier.id;
  }

  // 1 confirmed Stocktake on DEMO_DATE - 3 (exact system == actual so zero adjustment needed)
  const stId = makeUuid(p, '040006', '0000', 1);
  const stAt = vnToUtc(addDays(DEMO_DATE, -3), '23:00:00');
  db_inventory.Stocktake.push({
    StocktakeId: stId,
    StocktakeCode: `STK-${spec.orderTag}-${addDays(DEMO_DATE, -3).replace(/-/g, '')}-01`,
    Status: 'Confirmed',
    CreatedByRef: staffIds.inventory,
    ApprovedByRef: staffIds.manager,
    CreatedAt: stAt,
    ConfirmedAt: stAt,
    RestaurantId: restId,
  });
  ingredients.forEach((ing, idx) => {
    db_inventory.StocktakeItem.push({
      StocktakeItemId: makeUuid(p, '040007', '0000', idx + 1),
      StocktakeId: stId,
      IngredientId: ing.IngredientId,
      SystemQuantity: ing.StockQuantity,
      ActualQuantity: ing.StockQuantity,
      SnapshotVersion: '0x0000000000000001',
      DiscrepancyReason: null,
      RestaurantId: restId,
    });
  });

  // 1 Active CashShift on DEMO_DATE
  db_billing.CashShift.push({
    CashShiftId: makeUuid(p, '070006', '0000', 9001),
    CashRegisterId: cashRegisterId,
    CashierUserRef: staffIds.cashier,
    OpeningCash: 1000000,
    OpenedAt: vnToUtc(DEMO_DATE, '00:00:00'),
    ClosedAt: null,
    Status: 'Active',
    RestaurantId: restId,
  });

  // 1 Live Open TableSession on DEMO_DATE
  const liveTable = tables.find(t => t.code === spec.liveTableCode);
  const liveSessionId = makeUuid(p, '020005', '0000', 9001);
  const liveOpenedAt = vnToUtc(DEMO_DATE, '10:30:00');
  db_restaurant.TableSession.push({
    TableSessionId: liveSessionId,
    ReservationId: null,
    PartySize: 4,
    Status: 'Open',
    OpenedAt: liveOpenedAt,
    ClosedAt: null,
    OpenedByRef: waiters[0],
    JoinCodeHash: joinCodeHash(spec.liveCode, liveSessionId),
    JoinCodeSetAt: liveOpenedAt,
    LoyaltyCustomerRef: customers[0].CustomerId,
    PrebillPrintedAt: null,
  });
  db_restaurant.SessionTable.push({
    SessionTableId: makeUuid(p, '020006', '0000', 9001),
    TableSessionId: liveSessionId,
    TableId: liveTable.id,
    AssignedAt: liveOpenedAt,
    ReleasedAt: null,
    ChangedByRef: waiters[0],
    MoveReason: null,
  });
  db_restaurant.GuestAccess.push({
    GuestAccessId: makeUuid(p, '020007', '0000', 9001),
    TableSessionId: liveSessionId,
    TokenHash: sha256Hex(`DEMO_LIVE_GUEST_${liveSessionId}`),
    CreatedAt: liveOpenedAt,
    ExpiredAt: addMinutesUtc(liveOpenedAt, 240),
    RevokedAt: null,
  });
  db_ordering.Cart.push({
    CartId: makeUuid(p, '030001', '0000', 9001),
    TableSessionRef: liveSessionId,
    GuestAccessRef: makeUuid(p, '020007', '0000', 9001),
    ExpiredAt: addMinutesUtc(liveOpenedAt, 240),
    CustomerUserRef: null,
    RestaurantRef: restId,
  });
  db_restaurant.ServiceRequest.push({
    ServiceRequestId: makeUuid(p, '020008', '0000', 9001),
    TableSessionId: liveSessionId,
    Type: 'WaterIce',
    Status: 'Requested',
    RequestedAt: addMinutesUtc(liveOpenedAt, 10),
    AcknowledgedAt: null,
    CompletedAt: null,
    HandledByRef: null,
  });

  // 3 Future / Same-day Reservations (Confirmed, Pending, Cancelled)
  [
    { status: 'Confirmed', hour: '18:30:00', party: 6, custIdx: 1, approved: true },
    { status: 'Pending', hour: '19:30:00', party: 4, custIdx: 2, approved: false },
    { status: 'Cancelled', hour: '12:00:00', party: 4, custIdx: 3, cancelled: true },
  ].forEach((r, idx) => {
    const startAt = vnToUtc(DEMO_DATE, r.hour);
    const cust = customers[r.custIdx];
    db_restaurant.Reservation.push({
      ReservationId: makeUuid(p, '020004', '0000', 9001 + idx),
      RestaurantId: restId,
      RequestedAreaId: null,
      ContactName: cust.CustomerName,
      Phone: cust.NormalizedPhone,
      PartySize: r.party,
      StartAt: startAt,
      EndAt: addMinutesUtc(startAt, 120),
      HoldUntil: addMinutesUtc(startAt, 15),
      Status: r.status,
      ApprovedByRef: r.approved ? staffIds.manager : null,
      ConfirmedAt: r.approved ? addMinutesUtc(startAt, -180) : null,
      CancelledAt: r.cancelled ? addMinutesUtc(startAt, -60) : null,
      CancelledByRef: r.cancelled ? staffIds.manager : null,
      CustomerUserRef: cust._userRef,
    });
  });

  // Announcements
  spec.announcements.forEach((ann, idx) => {
    const ts = vnToUtc(ann.date, '08:30:00');
    db_identity.Announcement.push({
      AnnouncementId: makeUuid(p, '010003', '0000', idx + 1),
      RestaurantId: restId,
      CreatedBy: staffIds.manager,
      Title: ann.title,
      Message: ann.message,
      AllStaff: true,
      RecipientRoles: 'waiter,cashier,kitchen,inventory',
      Version: makeUuid(p, '010004', '0000', idx + 1),
      CreatedAt: ts,
      SentAt: ts,
      NotificationId: null,
    });
  });

  // Strip internal underscore fields from rows before emitting SQL
  for (const ing of ingredients) {
    delete ing._unitCost;
    delete ing._lotQty;
  }
  for (const c of customers) {
    delete c._weight;
    delete c._spend;
    delete c._points;
    delete c._userRef;
  }

  manifestExtras.push({
    restaurantId: restId,
    restaurantName: spec.restaurant.name,
    address: spec.restaurant.address,
    liveSessionId,
    liveTable: spec.liveTableCode,
    liveCode: spec.liveCode,
    accounts: spec.staff.map(s => ({ email: s.email, userName: s.userName, role: s.role })),
    tables: manifestTables,
    vouchers: spec.vouchers.map(v => v.code),
  });
}

// Append/replace extra section in each of the 7 seed SQL files without touching Sen Viet rows
const dbMap = {
  IdentityDb: db_identity,
  RestaurantDb: db_restaurant,
  InventoryDb: db_inventory,
  CatalogDb: db_catalog,
  CustomerDb: db_customer,
  OrderingDb: db_ordering,
  BillingDb: db_billing,
};

for (const [dbName, tables] of Object.entries(dbMap)) {
  const filePath = path.join(SEED_DIR, `${dbName}.sql`);
  let existing = fs.readFileSync(filePath, 'utf-8');
  const startIdx = existing.indexOf(MARKER_START);
  if (startIdx !== -1) {
    const endIdx = existing.indexOf(MARKER_END, startIdx);
    existing = (endIdx !== -1 ? existing.slice(0, startIdx) + existing.slice(endIdx + MARKER_END.length) : existing.slice(0, startIdx)).trimEnd() + '\n';
  } else {
    existing = existing.trimEnd() + '\n';
  }

  let extraSql = `\n${MARKER_START}\n`;
  extraSql += `-- Generated by scratch/generate_extra_restaurants.js --date=${DEMO_DATE}\n\n`;
  let totalAdded = 0;
  for (const [table, rows] of Object.entries(tables)) {
    if (rows.length === 0) continue;
    totalAdded += rows.length;
    const cols = [...new Set(rows.flatMap(r => Object.keys(r)))];
    extraSql += `-- Extra Table: dbo.[${table}] (+${rows.length} rows)\n`;
    extraSql += buildInserts(table, cols, rows);
  }
  extraSql += `${MARKER_END}\n`;

  fs.writeFileSync(filePath, existing + extraSql, 'utf-8');
  console.log(`Updated ${dbName}.sql: appended ${totalAdded} rows for Bếp Phố Huế & Hải Sản Biển Đông.`);
}

// Save manifest extra info summary (do not break Sen Viet top-level keys)
const manifestPath = path.join(SEED_DIR, 'demo-manifest.json');
const manifest = JSON.parse(fs.readFileSync(manifestPath, 'utf-8'));
manifest.extraRestaurants = manifestExtras;
fs.writeFileSync(manifestPath, JSON.stringify(manifest, null, 2) + '\n', 'utf-8');
console.log('Updated demo-manifest.json with extraRestaurants metadata.');
