
// ===================================================================================================
// BẢN VÁ 3 (26/12/2026) — ĐIỀN MÀU / SIZE CHO ĐƠN HỦY ĐÃ CÓ TRÊN CLOUD. DÁN NGUYÊN ĐOẠN NÀY XUỐNG CUỐI TỆP "QLHH" (không xóa gì cả),
// SAU BẢN VÁ 1 VÀ BẢN VÁ 2 (đã dán). Cần cloud đã cập nhật (có đường /v1/import/fill).
// Đơn "Huỷ sau chuẩn bị" chỉ có tên sản phẩm; màu/size lấy từ tab "Đơn hàng" và gửi lên cloud; cloud CHỈ điền cho đơn hủy đã có mà chưa có
// phân loại (không tạo đơn, không đổi trạng thái / ngày nhận / ảnh). Hàm hẹn giờ cũ được thay bằng bản có gọi thêm phần này (khai báo sau thắng),
// nên KHÔNG cần tạo lại lịch. Không đọc cột cá nhân. Khi sau này dán cả tệp QLHH mới (đã có sẵn phần này) thì đoạn vá này tự biến mất cùng bản cũ.
// ===================================================================================================

// ---- Điền màu/size cho ĐƠN HỦY ĐÃ CÓ trên cloud (26/12/2026) ----
// Đơn "Huỷ sau chuẩn bị" nạp từ Excel/PC chỉ có tên sản phẩm đầu tiên; màu/size nằm ở tab "Đơn hàng" (mỗi dòng một phân loại).
// Gửi các dòng hàng của đơn "Đã huỷ" lên /v1/import/fill: cloud CHỈ điền cho đơn hủy đã có mà chưa có phân loại (không tạo đơn, không đổi trạng thái).
var QLHH_FILL_STATE = "_qlhh_fill";
var QLHH_FILL_BATCH = 100;

/** Các dòng hàng của đơn "Đã huỷ" trong tab Đơn hàng. Chỉ đọc cột về hàng (mã đơn, trạng thái, tên sản phẩm, phân loại, SL), không đọc cột cá nhân. */
function qlhhCancelledLines_(values) {
  for (var h = 0; h < Math.min(values.length, 6); h++) {
    var keys = values[h].map(qlhhNormHeader_);
    var iOid = keys.indexOf("madon"), iSt = keys.indexOf("trangthai"), iName = keys.indexOf("tensanpham"), iVar = keys.indexOf("phanloai"), iQty = keys.indexOf("sl");
    if (iOid < 0 || iSt < 0 || iName < 0 || iVar < 0) continue;
    var cell = function (r, i) { return i < 0 || values[r][i] == null ? "" : String(values[r][i]).trim(); };
    var out = [];
    for (var r = h + 1; r < values.length; r++) {
      var oid = cell(r, iOid), vari = cell(r, iVar);
      if (!oid || !vari || qlhhNormHeader_(cell(r, iSt)).indexOf("huy") < 0) continue;
      out.push({ "Mã đơn": oid, "Loại": "Huỷ sau chuẩn bị", "Ai huỷ": "Khách", "Tên sản phẩm": cell(r, iName), "Phân loại": vari, "SL": cell(r, iQty) || "1" });
    }
    return out;
  }
  return [];
}

function qlhhPostFill_(cfg, orders) {
  var res = UrlFetchApp.fetch(cfg.url + "/v1/import/fill", {
    method: "post", contentType: "application/json; charset=utf-8", muteHttpExceptions: true,
    headers: { "X-Import-Key": cfg.key }, payload: JSON.stringify({ orders: orders }),
  });
  var code = res.getResponseCode();
  if (code === 200) return JSON.parse(res.getContentText());
  var err = new Error("Cloud báo lỗi " + code);
  err.code = code;
  throw err;
}

function qlhhFillCancelVariants() {
  var cfg = qlhhProps_();
  if (!cfg.url || !cfg.key) return "chưa cấu hình";
  var src = qlhhSources_(cfg);
  var tab = src.source.getSheets().filter(function (s) { return qlhhNormHeader_(s.getName()) === "donhang"; })[0];
  if (!tab) return "không có tab Đơn hàng";
  var rows = qlhhCancelledLines_(qlhhWideValues_(tab));
  if (!rows.length) return "không có đơn huỷ trong tab Đơn hàng";
  var now = qlhhNowLocal_();
  var out = QLHH.sheetToParcels([rows], { skipTypes: "", maxDays: "", onlyReturns: false, now: now.ms, year: now.year });
  var orders = [];
  out.parcels.forEach(function (p) {
    var items = p.items.map(function (i) { return { product: i.product, color: i.color, size: i.size, qty: i.qty }; });
    if (p.orderId && items.some(function (i) { return i.color || i.size; })) orders.push({ orderId: p.orderId, items: items });
  });
  var sh = src.stateBook.getSheetByName(QLHH_FILL_STATE);
  if (!sh) { sh = src.stateBook.insertSheet(QLHH_FILL_STATE); sh.hideSheet(); sh.getRange(1, 1, 1, 2).setValues([["key", "hash"]]); }
  var state = qlhhLoadState_(sh), day = String(Math.floor(now.ms / 86400000));
  var changed = orders.filter(function (o) {
    var h = qlhhHash_(o.items), st = state[o.orderId];
    return st !== h && st !== h + "|nf" + day;   // đơn chưa có trên cloud thì thử lại mỗi ngày một lần
  });
  var sent = 0, filled = 0, missing = 0;
  for (var i = 0; i < changed.length; i += QLHH_FILL_BATCH) {
    var batch = changed.slice(i, i + QLHH_FILL_BATCH), r;
    try { r = qlhhPostFill_(cfg, batch); }
    catch (e) { console.log("QLHH: dừng điền phân loại đơn huỷ sau " + sent + " đơn. " + e.message); break; }
    var gone = {};
    (r.missing || []).forEach(function (id) { gone[String(id).toUpperCase()] = true; });
    batch.forEach(function (o) { var h = qlhhHash_(o.items); state[o.orderId] = gone[o.orderId.toUpperCase()] ? h + "|nf" + day : h; });
    sent += batch.length; filled += r.filled || 0; missing += r.notFound || 0;
  }
  var keep = {};
  orders.forEach(function (o) { keep[o.orderId] = true; });
  Object.keys(state).forEach(function (k) { if (!keep[k]) delete state[k]; });
  qlhhSaveState_(sh, state);
  var note = "QLHH huỷ: " + orders.length + " đơn huỷ có phân loại, gửi " + sent + "/" + changed.length + " đơn đổi, điền " + filled + " đơn, " + missing + " đơn chưa có trên cloud.";
  console.log(note);
  return note;
}

/** Trigger mỗi 5 phút (bản có thêm điền màu/size đơn huỷ). */
function qlhhTimerSync() {
  var h = Number(Utilities.formatDate(new Date(), "Asia/Ho_Chi_Minh", "H"));
  var m = Number(Utilities.formatDate(new Date(), "Asia/Ho_Chi_Minh", "m"));
  if (h < 7 && m % 30 >= 5) return;
  qlhhSyncToCloud(false);
  // phần kho lỗi thì không được làm hỏng việc đồng bộ hàng hoàn ở trên
  try { qlhhSyncStock(); } catch (e) { console.log("QLHH kho: " + e.message); }
  // điền màu/size cho đơn huỷ (lỗi ở đây cũng không được làm hỏng đồng bộ)
  try { qlhhFillCancelVariants(); } catch (e) { console.log("QLHH huỷ: " + e.message); }
}
