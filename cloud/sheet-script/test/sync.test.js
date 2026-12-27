// Chạy: node cloud/sheet-script/test/sync.test.js — chạy tệp dist/QLHH.gs (đúng tệp dán vào Apps Script) với Apps Script GIẢ.
// Kiểm: bỏ cột cá nhân, chỉ gửi kiện đổi, 429 thì dừng và lần sau gửi tiếp, không lộ khóa trong nhật ký, lô <= 100.
"use strict";
const fs = require("fs");
const path = require("path");
const vm = require("vm");
const crypto = require("crypto");
const assert = require("assert");

require("child_process").execFileSync(process.execPath, [path.join(__dirname, "..", "build.js")], { stdio: "ignore" });
let code = fs.readFileSync(path.join(__dirname, "..", "dist", "QLHH.gs"), "utf8");
// QLHH_APPEND=<tệp>: dán thêm tệp vào CUỐI (kiểm bản vá dán xuống cuối trên bản cũ)
if (process.env.QLHH_APPEND) code += "\n" + fs.readFileSync(process.env.QLHH_APPEND, "utf8");
const KEY = "khoa-bi-mat-123";

function fakeSheet(name, values) {
  const s = {
    name, values, hidden: false,
    getName: () => s.name,
    getDataRange: () => ({ getDisplayValues: () => s.values.map((r) => r.map(String)) }),
    getLastRow: () => s.values.length,
    getLastColumn: () => s.values.reduce((m, r) => Math.max(m, r.length), 0),
    getRange: (r, c, nr, nc) => ({
      getValues: () => s.values.slice(r - 1, r - 1 + nr).map((row) => row.slice(c - 1, c - 1 + nc)),
      getDisplayValues: () => s.values.slice(r - 1, r - 1 + nr).map((row) => Array.from({ length: nc }, (_, i) => String(row[c - 1 + i] ?? ""))),
      setValues: (v) => { for (let i = 0; i < v.length; i++) s.values[r - 1 + i] = v[i].slice(); },
    }),
    clearContents: () => { s.values = []; },
    hideSheet: () => { s.hidden = true; },
  };
  return s;
}

function env(tabValues, props = {}) {
  const sheets = Object.entries(tabValues).map(([n, v]) => fakeSheet(n, v));
  const logs = [], posts = [];
  let respond = () => ({ code: 200, body: { added: 0, updated: 0, ambiguous: [], skippedDeleted: 0 } });
  const ctx = {
    console: { log: (m) => logs.push(String(m)) },
    PropertiesService: { getScriptProperties: () => ({ getProperty: (k) => ({ QLHH_CLOUD_URL: "https://x.example/v1/", QLHH_IMPORT_KEY: KEY, ...props })[k] || null }) },
    SpreadsheetApp: { getActiveSpreadsheet: () => ({
      getSheets: () => sheets, getSheetByName: (n) => sheets.find((s) => s.name === n) || null,
      insertSheet: (n) => { const s = fakeSheet(n, []); sheets.push(s); return s; },
    }) },
    LockService: { getScriptLock: () => ({ tryLock: () => true, releaseLock: () => {} }) },
    UrlFetchApp: { fetch: (url, o) => {
      const body = JSON.parse(o.payload);
      posts.push({ url, headers: o.headers, body });
      const r = respond(body);
      return { getResponseCode: () => r.code, getContentText: () => JSON.stringify(r.body) };
    } },
    Utilities: {
      DigestAlgorithm: { SHA_256: "sha256" }, Charset: { UTF_8: "utf8" },
      computeDigest: (_a, s) => [...crypto.createHash("sha256").update(s, "utf8").digest()],
      base64Encode: (b) => Buffer.from(b).toString("base64"),
      formatDate: (_d, _tz, f) => ({ "yyyy-MM-dd HH:mm:ss": "2026-11-23 12:00:00", H: "12", m: "0" })[f],
    },
  };
  vm.createContext(ctx);
  vm.runInContext(code, ctx);
  return { ctx, sheets, logs, posts, setRespond: (f) => { respond = f; } };
}

const header = ["Mã", "Mã đơn", "Loại", "Mã vận đơn", "Trạng thái về", "Về shop lúc", "Hàng", "SL", "Tiền", "Lý do", "Ngày", "Cập nhật", "Tên người nhận", "Số điện thoại", "Địa chỉ nhận hàng"];
const row = (n) => ["RR" + n, "SP" + n, "Trả hàng + hoàn tiền", "SPXVN" + (100000000 + n), "Đang về", "21/11/2026 10:00", "Áo thun · Đen, M × 1", "1", "100000", "Sai mô tả",
  "20/11/2026", "22/11/2026", "Nguyễn Văn Giả " + n, "0900000" + String(n).padStart(3, "0"), n + " Đường Giả"];

const logsHaveKey = (logs) => logs.some((l) => l.includes(KEY));
let pass = 0;
function t(name, fn) { fn(); pass++; console.log("  ok  " + name); }

t("gửi mọi kiện lần đầu, đúng địa chỉ + khóa ở header, không có dữ liệu cá nhân", () => {
  const e = env({ "Hàng hoàn": [header, ...Array.from({ length: 120 }, (_, i) => row(i))] });
  e.ctx.qlhhSyncToCloud(false);
  assert.strictEqual(e.posts.length, 3);
  assert.ok(e.posts.every((p) => p.url === "https://x.example/v1/import/sheet" && p.headers["X-Import-Key"] === KEY && p.body.parcels.length <= 100));
  assert.strictEqual(e.posts.reduce((s, p) => s + p.body.parcels.length, 0), 120);
  const all = JSON.stringify(e.posts.map((p) => p.body));
  assert.ok(!/Nguyễn Văn Giả|0900000|Đường Giả/.test(all), "lọt dữ liệu cá nhân");
  assert.ok(e.posts[0].body.parcels.every((p) => p.buyerNote === ""));
  assert.ok(!e.logs.join("\n").includes(KEY), "khóa lộ trong nhật ký");
  const st = e.sheets.find((s) => s.name === "_qlhh_state");
  assert.ok(st && st.hidden && st.values.length === 121);
});

t("trừ kho: chỉ gửi cột cần thiết của tab Đơn hàng, chỉ dòng đã đổi; cloud báo lỗi thì lần sau gửi lại", () => {
  const head = ["Mã đơn", "Trạng thái", "SL", "Mã SP", "Mã phân loại", "Ngày đặt", "Tên người nhận"];
  const e = env({ "Đơn hàng": [head, ["SP1", "Đang giao", "2", "11", "22", "2026-11-23 10:00", "Nguyễn Văn Giả"], ["SP1", "Đang giao", "1", "11", "22", "2026-11-23 10:00", "x"], ["SP2", "Chờ lấy hàng", "1", "11", "", "23/11/2026", "x"]] }, { QLHH_STOCK: "true" });
  const off = env({ "Đơn hàng": [head, ["SP1", "Đang giao", "1", "11", "22", "2026-11-23 10:00", "x"]] });
  off.ctx.qlhhSyncStock();
  assert.strictEqual(off.posts.length, 0, "chưa bật thì không gửi đơn bán");
  e.setRespond(() => ({ code: 422, body: {} }));
  e.ctx.qlhhSyncStock();
  e.setRespond(() => ({ code: 200, body: { deducted: 3, unknownStatus: [] } }));
  e.posts.length = 0;
  e.ctx.qlhhSyncStock();
  assert.strictEqual(e.posts[0].url, "https://x.example/v1/stock/sales");
  assert.deepStrictEqual(JSON.parse(JSON.stringify(e.posts[0].body.lines)), [
    { orderId: "SP1", variantId: "11:22", qty: 3, status: "Đang giao", createdAt: Date.UTC(2026, 10, 23, 3, 0) },
    { orderId: "SP2", variantId: "11:0", qty: 1, status: "Chờ lấy hàng", createdAt: Date.UTC(2026, 10, 22, 17, 0) },
  ]);
  assert.ok(!JSON.stringify(e.posts).includes("Giả"), "lọt dữ liệu cá nhân");
  e.posts.length = 0;
  e.ctx.qlhhSyncStock();
  assert.strictEqual(e.posts.length, 0);
});

t("lần sau chỉ gửi kiện đổi; đối soát đêm gửi lại tất cả", () => {
  const e = env({ "Hàng hoàn": [header, row(1), row(2), row(3)] });
  e.ctx.qlhhSyncToCloud(false);
  e.posts.length = 0;
  e.ctx.qlhhSyncToCloud(false);
  assert.strictEqual(e.posts.length, 0, "không đổi thì không gửi");
  e.sheets[0].values[2][4] = "Đã về shop";
  e.ctx.qlhhSyncToCloud(false);
  assert.strictEqual(e.posts.length, 1);
  assert.deepStrictEqual(e.posts[0].body.parcels.map((p) => p.orderId), ["SP2"]);
  e.posts.length = 0;
  e.ctx.qlhhNightlyFull();
  assert.strictEqual(e.posts[0].body.parcels.length, 3);
});

t("đổi cột cá nhân không làm gửi lại", () => {
  const e = env({ "Hàng hoàn": [header, row(1)] });
  e.ctx.qlhhSyncToCloud(false);
  e.posts.length = 0;
  e.sheets[0].values[1][13] = "0911111111";
  e.ctx.qlhhSyncToCloud(false);
  assert.strictEqual(e.posts.length, 0);
});

t("429 giữa chừng: dừng, không đánh dấu phần chưa gửi, lần sau gửi tiếp", () => {
  const e = env({ "Hàng hoàn": [header, ...Array.from({ length: 120 }, (_, i) => row(i))] });
  let n = 0;
  e.setRespond(() => (++n === 2 ? { code: 429, body: { error: { code: "quota_exceeded", message: "Hết hạn mức" } } } : { code: 200, body: { added: 1, updated: 0, ambiguous: [] } }));
  const note = e.ctx.qlhhSyncToCloud(false);
  assert.strictEqual(e.posts.length, 2);
  assert.ok(/gửi 50\/120/.test(note), note);
  assert.ok(e.logs.some((l) => l.includes("429")) && !e.logs.join("\n").includes(KEY));
  e.posts.length = 0;
  e.ctx.qlhhSyncToCloud(false);
  assert.strictEqual(e.posts.reduce((s, p) => s + p.body.parcels.length, 0), 70);
});

t("tài khoản CHỈ XEM (dự án riêng, QLHH_SHEET_ID là link): không ghi gì vào Sheet gốc, trạng thái ở bảng tính riêng", () => {
  const e = env({});
  const source = [fakeSheet("Hàng hoàn", [header, row(1), row(2)])];
  source.forEach((s) => { s.getRange = () => { throw new Error("Sheet gốc chỉ có quyền xem"); }; s.clearContents = s.getRange; });
  const props = { QLHH_CLOUD_URL: "https://x.example", QLHH_IMPORT_KEY: KEY,
    QLHH_SHEET_ID: "https://docs.google.com/spreadsheets/d/1AbCdEfGhIjKlMnOpQrStUvWxYz0123456789/edit#gid=0" };
  const books = {}; let created = 0, openedSource = 0;
  const book = (id, sheets) => ({ getId: () => id, getSheets: () => sheets, getSheetByName: (n) => sheets.find((s) => s.name === n) || null,
    insertSheet: (n) => { const s = fakeSheet(n, []); sheets.push(s); return s; } });
  e.ctx.PropertiesService.getScriptProperties = () => ({ getProperty: (k) => props[k] || null, setProperty: (k, v) => { props[k] = v; } });
  e.ctx.SpreadsheetApp.openById = (id) => {
    if (id === "1AbCdEfGhIjKlMnOpQrStUvWxYz0123456789") { openedSource++; return Object.assign(book(id, source), { insertSheet: () => { throw new Error("không được tạo tab trong Sheet gốc"); } }); }
    if (books[id]) return books[id];
    throw new Error("không có");
  };
  e.ctx.SpreadsheetApp.create = () => { created++; const b = book("state-" + created, [fakeSheet("Trang tính1", [])]); books[b.getId()] = b; return b; };
  e.ctx.qlhhSyncToCloud(false);
  assert.strictEqual(e.posts[0].body.parcels.length, 2);
  assert.strictEqual(created, 1);
  assert.strictEqual(props.QLHH_STATE_BOOK_ID, "state-1");
  e.posts.length = 0;
  e.ctx.qlhhSyncToCloud(false);
  assert.strictEqual(e.posts.length, 0, "lần 2 không đổi thì không gửi");
  assert.strictEqual(created, 1, "không tạo thêm bảng trạng thái");
  assert.strictEqual(openedSource, 2);
});

t("QLHH_TABS kiểu máy tính (chấm phẩy, Huỷ/Hủy): chỉ đọc đúng tab đã chọn", () => {
  const e = env({ "Hàng hoàn": [header, row(1)], "Hủy · Chi tiết": [header, row(2)], "Ghi chú riêng": [header, row(3)] });
  const props = { QLHH_CLOUD_URL: "https://x.example", QLHH_IMPORT_KEY: KEY, QLHH_TABS: "Hàng hoàn; Trả hàng; Huỷ · chi tiết" };
  e.ctx.PropertiesService.getScriptProperties = () => ({ getProperty: (k) => props[k] || null });
  e.ctx.qlhhSyncToCloud(false);
  assert.deepStrictEqual(e.posts[0].body.parcels.map((p) => p.orderId).sort(), ["SP1", "SP2"]);
});

t("đọc tab như máy tính: dòng tiêu đề không ở dòng 1, cột trùng tên không ghi đè, cột thừa bên phải bỏ", () => {
  const hdr = ["Mã", "Mã đơn", "Loại", "Mã vận đơn", "Trạng thái về", "Hàng", "SL", "Mã đơn", "", ""];
  const e = env({ "Hàng hoàn": [["BÁO CÁO HÀNG HOÀN", "", "", "", "", "", "", "", "", ""], ["", "", "", "", "", "", "", "", "", ""], hdr,
    ["RR1", "SP1", "Trả hàng + hoàn tiền", "SPXVN000000101", "Đang về", "Áo thun · Đen, M × 1", "1", "", "", ""],
    ["RR2", "SP2", "Trả hàng + hoàn tiền", "SPXVN000000102", "Đang về", "Quần · Be, L × 1", "1", "", "", ""]] });
  const tab = e.ctx.qlhhReadTab_(e.sheets[0]);
  assert.deepStrictEqual(Object.keys(tab[0]), ["Mã", "Mã đơn", "Loại", "Mã vận đơn", "Trạng thái về", "Hàng", "SL", "Mã đơn_1"]);
  assert.strictEqual(tab[0]["Mã đơn"], "SP1");
  e.ctx.qlhhSyncToCloud(false);
  assert.deepStrictEqual(e.posts[0].body.parcels.map((p) => p.orderId), ["SP1", "SP2"]);
});

t("tab không phải bảng đơn (không có cột mã + cột hàng/SL/trạng thái): bỏ qua, không lỗi", () => {
  const e = env({ "Ghi chú": [["Ngày", "Việc"], ["20/11", "gọi khách"]], "Hàng hoàn": [header, row(1)] });
  e.ctx.qlhhSyncToCloud(false);
  assert.strictEqual(e.posts[0].body.parcels.length, 1);
});

t("thiếu khóa: báo lỗi rõ, không gọi mạng", () => {
  const e = env({ "Hàng hoàn": [header, row(1)] });
  e.ctx.PropertiesService.getScriptProperties = () => ({ getProperty: () => null });
  assert.throws(() => e.ctx.qlhhSyncToCloud(false), /QLHH_IMPORT_KEY/);
  assert.strictEqual(e.posts.length, 0);
});

// Tab ẩn "Vận đơn huỷ" thật có dòng tên tab + dòng mô tả TRƯỚC tiêu đề, và chỉ có 2 cột mã (không có cột hàng/SL/trạng thái):
// bộ đọc bảng chung bỏ qua nó, nên trước đây đơn "Huỷ sau chuẩn bị" không bao giờ được điền mã (lỗi 26/11/2026).
const cancelHeader = ["Ngày", "Mã", "Mã đơn", "Loại", "Ai huỷ", "Lý do", "Khách ghi", "Sản phẩm", "SL", "Tiền", "Hành trình", "Trạng thái", "Cập nhật", "Mã SP"];
const cancelRow = (n, loai) => ["20/11/2026 10:00", "HUYGIA" + n, "HUYGIA" + n, loai, "Khách", "Đổi ý", "", "Áo thun giả", "1", "100.000 ₫",
  "Tạo vận đơn → Huỷ vận đơn", "Đã huỷ", "20/11/2026 11:00", "1"];
const trackTab = (pairs) => [["Vận đơn huỷ", "Mã vận đơn của đơn huỷ / bom để app đối chiếu. Tab kỹ thuật, đang ẩn."], ["Mã đơn", "Mã vận đơn"], ...pairs];

t("tab ẩn 'Vận đơn huỷ' (có dòng tên + mô tả, chỉ 2 cột mã): điền mã cho đơn huỷ chưa có mã", () => {
  const e = env({
    "Huỷ · chi tiết": [["Huỷ · chi tiết", "", "Mỗi dòng là 1 đơn huỷ"], cancelHeader, cancelRow(1, "Huỷ sau chuẩn bị"), cancelRow(2, "Huỷ sau chuẩn bị")],
    "Vận đơn huỷ": trackTab([["HUYGIA1", "SPXVN0000000071"]]),
  });
  e.ctx.qlhhSyncToCloud(false);
  const sent = e.posts.flatMap((p) => p.body.parcels);
  assert.strictEqual(sent.length, 2, "tab tra mã không được thành đơn");
  const p1 = sent.find((p) => p.orderId === "HUYGIA1"), p2 = sent.find((p) => p.orderId === "HUYGIA2");
  assert.ok([p1.track, p1.forwardTrack, ...(p1.trackingCodes || [])].includes("SPXVN0000000071"), "đơn có trong tab tra mã phải có mã: " + JSON.stringify(p1));
  assert.ok(![p2.track, p2.forwardTrack].some(Boolean), "đơn không có trong tab tra mã: để trống, không đoán");
});

t("đọc tab tra mã: chỉ nhận dòng tiêu đề có CẢ 'Mã đơn' và 'Mã vận đơn'", () => {
  const e = env({});
  const rows = e.ctx.qlhhTrackTable_(trackTab([["A1", "T1"], ["", "T2"], ["B2", ""]]));
  assert.strictEqual(JSON.stringify(rows.map((r) => [r["Mã đơn"], r["Mã vận đơn"]])), JSON.stringify([["A1", "T1"], ["", "T2"], ["B2", ""]]));
  assert.strictEqual(e.ctx.qlhhTrackTable_([["Mã đơn", "Ghi chú"], ["A1", "x"]]).length, 0);
});

const returnsHead = ["Ngày yêu cầu", "Mã trả hàng", "Mã đơn", "Trạng thái", "Lý do", "Khách ghi", "SKU", "Tên sản phẩm", "SL", "Hoàn tiền", "Mã SP", "Mã phân loại", "Mã vận đơn"];
const returnRow = (n, vid) => ["20/11/2026", "RT" + n, "SP" + n, "Đang xử lý", "Sai mô tả", "", "", "Áo Polo / STRIPES", "1", "100000", "555", vid, "SPXVN" + (200000000 + n)];
const productTab = [["Sản phẩm & tồn", "", "", "ghi chú"], ["SKU", "Tên sản phẩm", "Phân loại", "Tồn", "Mã SP", "Mã phân loại"],
  ["", "Áo Polo / STRIPES", "Xám đậm,M", "3", "555", "111111111111"], ["", "Áo Polo / STRIPES", "Nâu,XL", "2", "555", "222222222222"]];
const postedItems = (e) => JSON.parse(JSON.stringify(e.posts.flatMap((p) => p.body.parcels))).map((p) => p.items.map((i) => [i.color, i.size]));

t("tab Trả hàng chỉ có mã phân loại: điền màu/size từ tab Sản phẩm & tồn; mã lạ để trống, không đoán", () => {
  const e = env({ "Trả hàng": [returnsHead, returnRow(1, "111111111111"), returnRow(2, "222222222222"), returnRow(3, "999999999999")], "Sản phẩm & tồn": productTab },
    { QLHH_TABS: "Trả hàng" });
  e.ctx.qlhhSyncToCloud(false);
  const byOrder = {};
  e.posts.flatMap((p) => p.body.parcels).forEach((p) => { byOrder[p.orderId] = p.items[0]; });
  assert.deepStrictEqual([byOrder.SP1.color, byOrder.SP1.size], ["Xám đậm", "M"]);
  assert.deepStrictEqual([byOrder.SP2.color, byOrder.SP2.size], ["Nâu", "XL"]);
  assert.deepStrictEqual([byOrder.SP3.color, byOrder.SP3.size], ["", ""], "mã không có trong bảng tra: để trống");
  assert.ok(!e.posts.some((p) => p.body.parcels.some((x) => x.orderId === "Sản phẩm & tồn")), "tab tra cứu không được gửi như đơn");
});

t("tab tra phân loại lỗi hoặc không có: đồng bộ vẫn chạy, dữ liệu khác vẫn gửi", () => {
  const none = env({ "Trả hàng": [returnsHead, returnRow(1, "111111111111")] }, { QLHH_TABS: "Trả hàng" });
  none.ctx.qlhhSyncToCloud(false);
  assert.strictEqual(none.posts.reduce((s, p) => s + p.body.parcels.length, 0), 1);
  const broken = env({ "Trả hàng": [returnsHead, returnRow(1, "111111111111")], "Sản phẩm & tồn": productTab }, { QLHH_TABS: "Trả hàng" });
  broken.sheets.find((s) => s.name === "Sản phẩm & tồn").getRange = () => { throw new Error("hỏng"); };
  broken.ctx.qlhhSyncToCloud(false);
  assert.strictEqual(broken.posts.reduce((s, p) => s + p.body.parcels.length, 0), 1);
  assert.ok(broken.logs.some((l) => l.includes("bỏ qua tab tra phân loại")));
});

t("không tra khi dòng đã có phân loại (tab Hàng hoàn giữ nguyên)", () => {
  const e = env({ "Hàng hoàn": [header, row(1)], "Sản phẩm & tồn": productTab }, { QLHH_TABS: "Hàng hoàn" });
  e.ctx.qlhhSyncToCloud(false);
  assert.deepStrictEqual(postedItems(e), [[["Đen", "M"]]]);
});

const orderHead = ["Ngày đặt", "Mã đơn", "Trạng thái", "SKU", "Tên sản phẩm", "Phân loại", "SL", "Giá gốc", "Giá bán", "Thành tiền", "Tổng đơn", "Lý do huỷ", "Cập nhật", "Mã SP", "Mã phân loại"];
const orderRow = (id, st, why, name, vari, vid) => ["13/12/2026 06:54", id, st, "SKU", name, vari, "1", "", "", "", "", why, "17/12/2026 13:05", "555", vid];
const orderTab = (...rows) => [["Đơn hàng", "", "ghi chú"], orderHead, ...rows];

t("đơn Đã huỷ + Failed Delivery ở tab Đơn hàng: thành đơn giao không thành công (đơn hoàn), đơn hủy thường không vào", () => {
  const e = env({ "Hàng hoàn": [header, row(1)], "Đơn hàng": orderTab(
    orderRow("FD001", "Đã huỷ", "Failed Delivery", "Áo Polo FAKE", "Xanh Than,M", "1"),
    orderRow("FD001", "Đã huỷ", "Failed Delivery", "Áo Polo FAKE", "Xanh Than,L", "2"),
    orderRow("HUY001", "Đã huỷ", "Need to change delivery address", "Áo Polo FAKE", "Đen,M", "3"),
    orderRow("OK001", "Hoàn thành", "", "Áo Polo FAKE", "Đen,M", "4")) }, { QLHH_TABS: "Hàng hoàn" });
  e.ctx.qlhhSyncToCloud(false);
  const ps = e.posts.flatMap((p) => p.body.parcels);
  const fd = ps.find((p) => p.orderId === "FD001");
  assert.ok(fd, "đơn Failed Delivery phải được gửi");
  assert.strictEqual(fd.orderType, "Giao không thành công");
  assert.deepStrictEqual(fd.items.map((i) => [i.color, i.size]).sort(), [["Xanh Than", "L"], ["Xanh Than", "M"]]);
  assert.ok(!ps.some((p) => p.orderId === "HUY001" || p.orderId === "OK001"), "đơn hủy thường / hoàn thành không được vào");
  assert.ok(ps.some((p) => p.orderId === "SP1"), "dữ liệu tab khác vẫn gửi");
});

const cancelHeadB = ["Ngày", "Mã", "Mã đơn", "Loại", "Ai huỷ", "Lý do", "Khách ghi", "Sản phẩm", "SL", "Tiền", "Hành trình", "Trạng thái", "Cập nhật", "Mã SP"];
const cancelRowB = (id, prod, qty) => ["13/12/2026 06:54", id, id, "Huỷ sau chuẩn bị", "Khách", "Đổi ý", "", prod, String(qty), "100000", "", "Đã huỷ", "13/12/2026 07:00", "555"];

t("đơn hủy chỉ có tên sản phẩm: điền màu/size từ tab Đơn hàng (đủ các dòng); đơn không có trong tab Đơn hàng thì để trống", () => {
  const e = env({ "Huỷ": [cancelHeadB, cancelRowB("HUY1", "Áo Polo FAKE (+1)", 2), cancelRowB("HUY2", "Áo Polo KHAC", 1)], "Đơn hàng": orderTab(
    orderRow("HUY1", "Đã huỷ", "Need", "Áo Polo FAKE", "Xanh Than,M", "1"),
    orderRow("HUY1", "Đã huỷ", "Need", "Áo Quần FAKE", "Đen,L", "2")) }, { QLHH_TABS: "Huỷ" });
  e.ctx.qlhhSyncToCloud(false);
  const by = {}; e.posts.flatMap((p) => p.body.parcels).forEach((p) => { by[p.orderId] = p; });
  assert.deepStrictEqual(by.HUY1.items.map((i) => [i.product, i.color, i.size]).sort(), [["Áo Polo FAKE", "Xanh Than", "M"], ["Áo Quần FAKE", "Đen", "L"]]);
  assert.deepStrictEqual(by.HUY2.items.map((i) => [i.color, i.size]), [["", ""]], "không có trong tab Đơn hàng: không đoán");
  assert.ok(!e.posts.some((p) => p.body.parcels.some((x) => x.orderId === "HUY1" && x.orderType !== "Đơn hủy")), "vẫn là đơn hủy");
});

t("đơn hủy cũ nằm sâu hơn 12.000 dòng của tab Đơn hàng vẫn có màu/size", () => {
  const filler = Array.from({ length: 13000 }, (_, i) => orderRow("OK" + i, "Hoàn thành", "", "Áo FAKE", "Đen,M", "9"));
  const e = env({ "Huỷ": [cancelHeadB, cancelRowB("HUYSAU", "Áo Polo FAKE", 1)], "Đơn hàng": orderTab(...filler, orderRow("HUYSAU", "Đã huỷ", "Need", "Áo Polo FAKE", "Xanh Than,M", "1")) }, { QLHH_TABS: "Huỷ" });
  e.ctx.qlhhSyncToCloud(false);
  const p = e.posts.flatMap((x) => x.body.parcels).find((x) => x.orderId === "HUYSAU");
  assert.deepStrictEqual(p.items.map((i) => [i.color, i.size]), [["Xanh Than", "M"]]);
});

t("tắt bằng QLHH_FAILED_DELIVERY=false, và tab Đơn hàng lỗi không làm hỏng đồng bộ", () => {
  const tabs = { "Hàng hoàn": [header, row(1)], "Đơn hàng": orderTab(orderRow("FD001", "Đã huỷ", "Failed Delivery", "Áo FAKE", "Đen,M", "1")) };
  const off = env(tabs, { QLHH_TABS: "Hàng hoàn", QLHH_FAILED_DELIVERY: "false" });
  off.ctx.qlhhSyncToCloud(false);
  assert.ok(!off.posts.flatMap((p) => p.body.parcels).some((p) => p.orderId === "FD001"));
  const bad = env(tabs, { QLHH_TABS: "Hàng hoàn" });
  bad.sheets.find((s) => s.name === "Đơn hàng").getRange = () => { throw new Error("hỏng"); };
  bad.ctx.qlhhSyncToCloud(false);
  assert.ok(bad.posts.flatMap((p) => p.body.parcels).some((p) => p.orderId === "SP1"));
  assert.ok(bad.logs.some((l) => l.includes("bỏ qua đơn giao thất bại")));
});

t("đơn Đã về shop cũ chưa có giờ về: lấy cột Cập nhật làm giờ về; Đang về thì không; giờ thật được ưu tiên; hạn khiếu nại không đổi", () => {
  const a = row(1); a[4] = "Đã về shop"; a[5] = ""; a[11] = "22/11/2026 23:32";
  const b = row(2); b[4] = "Đang về"; b[5] = ""; b[11] = "22/11/2026 23:32";
  const c = row(3); c[4] = "Đã về shop"; c[5] = "23/12/2026 15:32"; c[11] = "24/12/2026 09:00";
  const e = env({ "Hàng hoàn": [header, a, b, c] });
  e.ctx.qlhhSyncToCloud(false);
  const by = {}; e.posts.forEach((p) => p.body.parcels.forEach((x) => { by[x.orderId] = x; }));
  assert.strictEqual(by.SP1.rawDetails.returnSuccessTime, "22/11/2026 23:32");
  assert.ok(!by.SP2.rawDetails || !by.SP2.rawDetails.returnSuccessTime, "đang về thì chưa có giờ về");
  assert.strictEqual(by.SP3.rawDetails.returnSuccessTime, "23/12/2026 15:32");
  assert.strictEqual(by.SP1.deadline, "", "không tự bịa hạn khiếu nại từ cột Cập nhật");
});

t("điền màu/size đơn huỷ: gửi dòng hàng của đơn Đã huỷ lên /import/fill, chỉ gửi lại khi đổi, đơn chưa có trên cloud thử lại mỗi ngày, không gửi dữ liệu cá nhân", () => {
  const tabs = { "Hàng hoàn": [header, row(1)], "Đơn hàng": orderTab(
    orderRow("HUYA", "Đã huỷ", "Đổi ý", "Áo Polo FAKE Unisex", "Màu mơ,L", "1"),
    orderRow("HUYA", "Đã huỷ", "Đổi ý", "Áo Polo FAKE Unisex", "Nâu,XL - Premium Cao Cấp", "2"),
    orderRow("HUYB", "Đã huỷ", "Đổi ý", "Áo Khoác FAKE", "Đen,M", "3"),
    orderRow("OKAY", "Hoàn thành", "", "Áo Polo FAKE", "Đen,M", "4")) };
  const e = env(tabs, { QLHH_TABS: "Hàng hoàn" });
  e.setRespond((b) => ({ code: 200, body: { filled: 1, notFound: 1, skipped: 0, missing: ["HUYB"], added: 0, updated: 0, ambiguous: [], skippedDeleted: 0 } }));
  const note = e.ctx.qlhhFillCancelVariants();
  const fills = e.posts.filter((p) => p.url.endsWith("/v1/import/fill"));
  assert.strictEqual(fills.length, 1, note);
  assert.strictEqual(fills[0].headers["X-Import-Key"], KEY);
  const orders = fills[0].body.orders;
  assert.deepStrictEqual(orders.map((o) => o.orderId).sort(), ["HUYA", "HUYB"], "đơn Hoàn thành không gửi");
  const a = orders.find((o) => o.orderId === "HUYA");
  assert.deepStrictEqual(a.items.map((i) => [i.color, i.size, i.qty]), [["Màu mơ", "L", 1], ["Nâu", "XL", 1]]);
  const raw = JSON.stringify(fills[0].body);
  assert.ok(!/Người|Địa chỉ|Điện thoại/i.test(raw), "không có dữ liệu cá nhân");
  assert.ok(!logsHaveKey(e.logs), "không lộ khóa trong nhật ký");
  // lần sau: không có gì đổi thì không gửi; đơn chưa có trên cloud (HUYB) chưa được đánh dấu xong nhưng cũng không gửi lại trong cùng ngày
  e.ctx.qlhhFillCancelVariants();
  assert.strictEqual(e.posts.filter((p) => p.url.endsWith("/v1/import/fill")).length, 1);
  // lỗi 429 thì dừng, không đánh dấu, lần sau gửi lại
  const e2 = env(tabs, { QLHH_TABS: "Hàng hoàn" });
  e2.setRespond(() => ({ code: 429, body: { error: { message: "het han muc" } } }));
  e2.ctx.qlhhFillCancelVariants();
  e2.setRespond(() => ({ code: 200, body: { filled: 2, notFound: 0, skipped: 0, missing: [] } }));
  e2.ctx.qlhhFillCancelVariants();
  assert.strictEqual(e2.posts.filter((p) => p.url.endsWith("/v1/import/fill")).length, 2);
});

t("qlhhTimerSync cũng điền màu/size đơn huỷ; tab Đơn hàng hỏng không làm hỏng đồng bộ", () => {
  const e = env({ "Hàng hoàn": [header, row(1)], "Đơn hàng": orderTab(orderRow("HUYA", "Đã huỷ", "Đổi ý", "Áo FAKE", "Đen,M", "1")) }, { QLHH_TABS: "Hàng hoàn" });
  e.ctx.qlhhTimerSync();
  assert.ok(e.posts.some((p) => p.url.endsWith("/v1/import/fill")));
  assert.ok(e.posts.some((p) => p.url.endsWith("/v1/import/sheet")));
  const bad = env({ "Hàng hoàn": [header, row(1)], "Đơn hàng": orderTab(orderRow("HUYA", "Đã huỷ", "Đổi ý", "Áo FAKE", "Đen,M", "1")) }, { QLHH_TABS: "Hàng hoàn" });
  bad.sheets.find((x) => x.name === "Đơn hàng").getRange = () => { throw new Error("hỏng"); };
  bad.ctx.qlhhTimerSync();
  assert.ok(bad.posts.some((p) => p.url.endsWith("/v1/import/sheet")));
});

t("đơn Shopee Xử Lý: chỉ gửi đơn ghi Có, đơn đã xong không gửi lại, đơn chưa có trên cloud giữ lại thử sau, cloud cũ thì chưa đánh dấu", () => {
  const tabs = { "Hàng hoàn": [header, row(1)], "_shopee_xu_ly": [["Mã đơn", "Shopee xử lý", "Đơn vị vận chuyển"], ["FBSA", "Có", "Nhanh - Shopee Xử Lý"], ["FBSB", "Có", ""], ["NORM", "Không", "Nhanh-SPX Express"]] };
  const e = env(tabs, { QLHH_TABS: "Hàng hoàn" });
  const fills = () => e.posts.filter((p) => p.url.endsWith("/v1/import/fill"));
  e.setRespond(() => ({ code: 200, body: { filled: 0, notFound: 0, skipped: 0, missing: [] } }));   // cloud bản cũ
  e.ctx.qlhhSendShopeeFulfilled();
  e.setRespond(() => ({ code: 200, body: { fbsClosed: 1, fbsMissing: ["FBSB"] } }));
  const note = e.ctx.qlhhSendShopeeFulfilled();
  assert.strictEqual(fills().length, 2, note);
  assert.deepStrictEqual(fills()[1].body, { orders: [], fbs: [{ orderId: "FBSA", carrier: "Nhanh - Shopee Xử Lý" }, { orderId: "FBSB", carrier: "" }] });
  e.ctx.qlhhSendShopeeFulfilled();
  assert.strictEqual(fills().length, 2, "cùng giờ thì không gửi lại");
  assert.ok(!logsHaveKey(e.logs));
  e.posts.length = 0;
  e.ctx.qlhhSyncToCloud(true);
  assert.ok(!e.posts.some((p) => JSON.stringify(p.body).includes("FBSA")), "tab ẩn không bị đọc như tab đơn");
});

console.log(`Đồng bộ Apps Script (giả lập): ${pass}/23 đạt`);
