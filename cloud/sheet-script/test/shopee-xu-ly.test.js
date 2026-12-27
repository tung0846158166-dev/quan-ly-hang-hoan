// Đoạn "Shopee Xử Lý" dán vào script Sheet chính: chạy với Shopee + Sheet GIẢ. node cloud/sheet-script/test/shopee-xu-ly.test.js
"use strict";
const assert = require("assert"), fs = require("fs"), path = require("path"), vm = require("vm");
const code = fs.readFileSync(path.join(__dirname, "..", "ban-va-shopee-xu-ly-sheet-chinh.gs"), "utf8");
const mk = (data) => ({ data, hidden: false, hideSheet() { this.hidden = true; }, getLastRow() { return this.data.length; },
  getRange(r, c, n, m) { const s = this; const o = { setNumberFormat: () => o, getValues: () => Array.from({ length: n }, (_, i) => Array.from({ length: m }, (_, j) => (s.data[r - 1 + i] || [])[c - 1 + j] ?? "")),
    setValues: (v) => { v.forEach((x, i) => { s.data[r - 1 + i] = x.slice(); }); return o; } }; return o; } });
const sheets = { "Huỷ": mk([["mô tả"], ["Ngày", "Mã đơn"], ["", "261201AAAAAA"], ["", "261202BBBBBB"], ["", "261202BBBBBB"], ["", ""]]), "Trả": mk([["mô tả"], ["Mã đơn"], ["261203CCCCCC"]]) };
const calls = [], triggers = [];
let fail = false, busy = false, held = 0;
const ctx = { console, Date, String, Math, BANG: { HUY: { ten: "Huỷ", cot: [["Ngày"], ["Mã đơn"]] }, TRA: { ten: "Trả", cot: [["Mã đơn"]] } }, kiemTraSanSang_() {}, Logger: { log() {} },
  SpreadsheetApp: { getActive: () => ({ getSheetByName: (n) => sheets[n] || null, insertSheet: (n) => (sheets[n] = mk([])) }) },
  ScriptApp: { getProjectTriggers: () => triggers, deleteTrigger: (t) => triggers.splice(triggers.indexOf(t), 1), newTrigger: (f) => ({ timeBased: () => ({ everyMinutes: () => ({ create: () => triggers.push({ getHandlerFunction: () => f }) }) }) }) },
  LockService: { getScriptLock: () => ({ tryLock: () => { if (busy) return false; held++; return true; }, releaseLock: () => { held--; } }) },
  goiApi_: (p, o) => { assert.strictEqual(held, 1, "phải giữ khoá khi gọi Shopee"); calls.push(o.query); if (fail) throw new Error("bận"); return { order_list: o.query.order_sn_list.split(",").map((sn) => (
    sn.endsWith("A") ? { order_sn: sn, fulfillment_flag: "fulfilled_by_shopee", shipping_carrier: "Nhanh" } : sn.endsWith("B") ? { order_sn: sn, fulfillment_flag: "fulfilled_by_local_seller", shipping_carrier: "Nhanh" }
      : { order_sn: sn, shipping_carrier: "Nhanh - Shopee Xử Lý".normalize("NFD") })) }; } };
vm.createContext(ctx); vm.runInContext(code, ctx);
busy = true; ctx.sxlBat();
assert.strictEqual(calls.length, 0, "đồng bộ đang chạy thì nhường");
busy = false; fail = true; ctx.sxlBat();
assert.strictEqual(held, 0, "lỗi vẫn nhả khoá");
assert.strictEqual(sheets._shopee_xu_ly.data.length, 1, "Shopee lỗi thì chưa ghi gì, lần sau hỏi lại");
fail = false; ctx.sxlBat();
assert.strictEqual(triggers.length, 1, "bật hai lần vẫn một lịch");
assert.deepStrictEqual(sheets._shopee_xu_ly.data.slice(1).map((r) => [r[0], r[1]]), [["261203CCCCCC", "Có"], ["261202BBBBBB", "Không"], ["261201AAAAAA", "Có"]]);
assert.ok(sheets._shopee_xu_ly.hidden);
assert.ok(!/recipient|buyer/i.test(JSON.stringify(calls)), "không hỏi thông tin người mua");
const n = calls.length; ctx.sxlCapNhat();
assert.strictEqual(calls.length, n, "đơn đã hỏi không hỏi lại");
console.log("Shopee xử lý (Sheet chính, giả lập): đạt");
