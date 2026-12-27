// ===================================================================================================
// BẢN VÁ 4 (27/12/2026) — ĐƠN DO SHOPEE GIAO THÌ KHÔNG PHẢI NHẬN. DÁN XUỐNG CUỐI TỆP "QLHH" của SHEET PHỤ (không xóa gì), sau bản vá 1, 2, 3.
// Đọc tab ẩn "_shopee_xu_ly" (do script Sheet chính ghi) rồi gửi mã đơn lên cloud. Không gửi dữ liệu cá nhân. KHÔNG cần tạo lại lịch.
// ===================================================================================================

// ---- Đơn "Shopee Xử Lý" (27/12/2026): script Sheet chính ghi mã đơn vào tab ẩn "_shopee_xu_ly"; gửi các đơn "Có" lên cloud để chuyển sang "Không cần nhận".
var QLHH_FBS_STATE = "_qlhh_fbs";

function qlhhSendShopeeFulfilled() {
  var cfg = qlhhProps_();
  if (!cfg.url || !cfg.key) return "chưa cấu hình";
  var src = qlhhSources_(cfg);
  var tab = src.source.getSheets().filter(function (s) { return s.getName() === "_shopee_xu_ly"; })[0];
  if (!tab || tab.getLastRow() < 2) return "chưa có tab _shopee_xu_ly";
  var list = tab.getRange(2, 1, tab.getLastRow() - 1, 3).getValues()
    .filter(function (r) { return String(r[0]).trim() && String(r[1]).trim() === "Có"; })
    .map(function (r) { return { orderId: String(r[0]).trim(), carrier: String(r[2] || "").trim() }; });
  var sh = src.stateBook.getSheetByName(QLHH_FBS_STATE);
  if (!sh) { sh = src.stateBook.insertSheet(QLHH_FBS_STATE); sh.hideSheet(); sh.getRange(1, 1, 1, 2).setValues([["key", "hash"]]); }
  var state = qlhhLoadState_(sh), hour = "nf" + Math.floor(qlhhNowLocal_().ms / 3600000);
  var todo = list.filter(function (o) { var st = state[o.orderId]; return st !== "ok" && st !== hour; });   // đơn chưa có trên cloud: thử lại mỗi giờ
  var sent = 0, closed = 0;
  for (var i = 0; i < todo.length; i += 100) {
    var batch = todo.slice(i, i + 100);
    var res = UrlFetchApp.fetch(cfg.url + "/v1/import/fill", {
      method: "post", contentType: "application/json; charset=utf-8", muteHttpExceptions: true,
      headers: { "X-Import-Key": cfg.key }, payload: JSON.stringify({ orders: [], fbs: batch }),
    });
    if (res.getResponseCode() !== 200) { console.log("QLHH Shopee xử lý: cloud báo lỗi " + res.getResponseCode()); break; }
    var r = JSON.parse(res.getContentText()), gone = {};
    if (!r.fbsMissing) { console.log("QLHH Shopee xử lý: cloud chưa cập nhật, thử lại sau."); break; }
    r.fbsMissing.forEach(function (id) { gone[id] = true; });
    batch.forEach(function (o) { state[o.orderId] = gone[o.orderId] ? hour : "ok"; });
    sent += batch.length; closed += r.fbsClosed || 0;
  }
  if (sent) qlhhSaveState_(sh, state);
  var note = "QLHH Shopee xử lý: " + list.length + " đơn, gửi " + sent + ", chuyển Không cần nhận " + closed + ".";
  console.log(note);
  return note;
}

/** Trigger mỗi 5 phút. Ban đêm (0h-7h giờ VN) chỉ chạy mỗi 30 phút để đỡ tốn hạn mức. */
function qlhhTimerSync() {
  var h = Number(Utilities.formatDate(new Date(), "Asia/Ho_Chi_Minh", "H"));
  var m = Number(Utilities.formatDate(new Date(), "Asia/Ho_Chi_Minh", "m"));
  if (h < 7 && m % 30 >= 5) return;
  qlhhSyncToCloud(false);
  // phần kho lỗi thì không được làm hỏng việc đồng bộ hàng hoàn ở trên
  try { qlhhSyncStock(); } catch (e) { console.log("QLHH kho: " + e.message); }
  // điền màu/size cho đơn huỷ (lỗi ở đây cũng không được làm hỏng đồng bộ)
  try { qlhhFillCancelVariants(); } catch (e) { console.log("QLHH huỷ: " + e.message); }
  // đơn Shopee Xử Lý: kho mình không phải nhận
  try { qlhhSendShopeeFulfilled(); } catch (e) { console.log("QLHH Shopee xử lý: " + e.message); }
}
