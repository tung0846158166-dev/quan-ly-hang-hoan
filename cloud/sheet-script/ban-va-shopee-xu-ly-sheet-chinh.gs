// ===================================================================================================
// ĐƠN "SHOPEE XỬ LÝ" (27/12/2026) — DÁN XUỐNG CUỐI script của SHEET CHÍNH (script lấy dữ liệu từ Shopee). Không xóa, không thay gì cả.
// Đơn do kho Shopee giữ và giao thì hàng hoàn về kho Shopee, kho mình không phải nhận. Các tab hiện có không ghi điều đó, nên đoạn này hỏi
// Shopee cho từng đơn huỷ / trả hàng rồi ghi kết quả vào tab ẩn "_shopee_xu_ly" (chỉ mã đơn + đơn vị vận chuyển, KHÔNG có thông tin người mua).
// Dán xong: chọn hàm sxlBat → Chạy MỘT lần. Từ đó mỗi 30 phút tự chạy, mỗi đơn chỉ hỏi Shopee một lần.
// ===================================================================================================
var SXL_TAB = "_shopee_xu_ly";
var SXL_GIAY = 240;   // dừng trước giới hạn 6 phút của Apps Script, lần sau làm tiếp

function sxlBat() {
  ScriptApp.getProjectTriggers().forEach(function (t) { if (t.getHandlerFunction() === "sxlCapNhat") ScriptApp.deleteTrigger(t); });
  ScriptApp.newTrigger("sxlCapNhat").timeBased().everyMinutes(30).create();
  return sxlCapNhat();
}

/** Mã đơn trong các tab Huỷ · chi tiết, Trả hàng, Hàng hoàn, Vận đơn huỷ (đơn mới lên trước). Chỉ đọc cột "Mã đơn". */
function sxlMaDon_(ss) {
  var co = {}, ds = [];
  ["HUY", "TRA", "HH", "VD"].forEach(function (ma) {
    if (!BANG[ma]) return;
    var cot = BANG[ma].cot.map(function (c) { return c[0]; }).indexOf("Mã đơn");
    var sh = ss.getSheetByName(BANG[ma].ten);
    if (cot < 0 || !sh || sh.getLastRow() < 3) return;
    sh.getRange(3, cot + 1, sh.getLastRow() - 2, 1).getValues().forEach(function (r) {
      var sn = String(r[0] || "").trim();
      if (/^[0-9A-Z]{10,20}$/i.test(sn) && !co[sn]) { co[sn] = 1; ds.push(sn); }
    });
  });
  return ds.sort().reverse();   // mã đơn Shopee bắt đầu bằng năm-tháng-ngày
}

function sxlLaShopee_(o) {
  var hang = [o.shipping_carrier || ""].concat((o.package_list || []).map(function (p) { return p.shipping_carrier || ""; })).join(" ");
  return o.fulfillment_flag === "fulfilled_by_shopee" || /shopee xử lý/i.test(hang.normalize("NFC"));
}

function sxlCapNhat() {
  kiemTraSanSang_();
  var ss = SpreadsheetApp.getActive(), batDau = Date.now();
  var sh = ss.getSheetByName(SXL_TAB);
  if (!sh) {
    sh = ss.insertSheet(SXL_TAB); sh.hideSheet();
    sh.getRange(1, 1, 1, 3).setNumberFormat("@").setValues([["Mã đơn", "Shopee xử lý", "Đơn vị vận chuyển"]]);
  }
  var daHoi = {};
  if (sh.getLastRow() > 1) sh.getRange(2, 1, sh.getLastRow() - 1, 1).getValues().forEach(function (r) { daHoi[String(r[0])] = 1; });
  var can = sxlMaDon_(ss).filter(function (sn) { return !daHoi[sn]; });
  var hoi = 0, shopee = 0, loi = "";
  for (var i = 0; i < can.length && (Date.now() - batDau) / 1000 < SXL_GIAY; i += 50) {
    var r, khoa = LockService.getScriptLock();
    // dùng chung khoá với đồng bộ mỗi giờ (hai bên không cùng lúc làm mới mã truy cập Shopee); chỉ giữ trong một lượt hỏi rồi nhả ngay
    if (!khoa.tryLock(5000)) { loi = "đồng bộ đang chạy, để lần sau"; break; }
    try {
      r = goiApi_("/api/v2/order/get_order_detail", { query: { order_sn_list: can.slice(i, i + 50).join(","), response_optional_fields: "shipping_carrier,fulfillment_flag,package_list" } });
    } catch (e) { loi = e.message; break; } finally { khoa.releaseLock(); }
    var rows = (r.order_list || []).map(function (o) {
      var la = sxlLaShopee_(o);
      if (la) shopee++;
      return [String(o.order_sn), la ? "Có" : "Không", String(o.shipping_carrier || "")];
    });
    if (rows.length) sh.getRange(sh.getLastRow() + 1, 1, rows.length, 3).setNumberFormat("@").setValues(rows);
    hoi += rows.length;
  }
  var note = "Shopee xử lý: hỏi " + hoi + " đơn, " + shopee + " đơn do Shopee xử lý, còn " + Math.max(0, can.length - hoi) + " đơn để lần sau." + (loi ? " Lỗi: " + loi : "");
  Logger.log(note);
  return note;
}
