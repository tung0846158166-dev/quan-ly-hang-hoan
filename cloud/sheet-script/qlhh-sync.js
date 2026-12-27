/**
 * QLHH - đồng bộ Google Sheet lên cloud (chạy trong Apps Script, cùng dự án với Sheet).
 * Đọc các tab ngay trong bảng tính (không gọi mạng để đọc), gộp + chuyển dòng bằng QLHH (qlhh-core), chỉ gửi kiện ĐÃ ĐỔI lên cloud.
 * Thuộc tính cần đặt (Cài đặt dự án > Thuộc tính tập lệnh): QLHH_CLOUD_URL, QLHH_IMPORT_KEY. Tùy chọn: QLHH_TABS (tên tab, cách nhau dấu phẩy),
 * QLHH_MAX_DAYS, QLHH_SKIP_TYPES, QLHH_ONLY_RETURNS ("false" để nạp cả đơn giao thành công).
 * KHÔNG bao giờ ghi khóa ra nhật ký. Không gửi cột cá nhân (tên/SĐT/địa chỉ người nhận) và không gửi ghi chú người mua.
 */

var QLHH_STATE_SHEET = "_qlhh_state";   // tab ẩn lưu dấu vân tay các kiện đã gửi (PropertiesService giới hạn 500 KB)
var QLHH_BATCH = 50;

// cột cá nhân bỏ ngay khi đọc (= SpreadsheetReader.PersonalNormalized của máy tính, thêm vài tên SĐT cho chắc)
var QLHH_PERSONAL = ["tennguoimua", "nguoimua", "tennguoidungnguoimua", "tendangnhapnguoimua", "buyerusername", "buyername", "diachinhanhang",
  "diachilayhanghoantra", "tennguoinhan", "deliveryaddress", "returnaddress", "recipientname", "buyerphone", "recipient", "phone", "province",
  "district", "commune", "detailaddress", "additionaladdressinformation", "buyermessage", "sodienthoai", "sdt", "dienthoai"];

function qlhhProps_() {
  var p = PropertiesService.getScriptProperties();
  return {
    url: (p.getProperty("QLHH_CLOUD_URL") || "").replace(/\/+$/, "").replace(/\/v1$/, ""),
    key: p.getProperty("QLHH_IMPORT_KEY") || "",
    tabs: p.getProperty("QLHH_TABS") || "",
    maxDays: p.getProperty("QLHH_MAX_DAYS") || "",
    skipTypes: p.getProperty("QLHH_SKIP_TYPES"),
    stock: p.getProperty("QLHH_STOCK") === "true",
    onlyReturns: (p.getProperty("QLHH_ONLY_RETURNS") || "true") !== "false",
    sheetId: qlhhSheetId_(p.getProperty("QLHH_SHEET_ID") || ""),
  };
}

/** Nhận cả mã Sheet lẫn cả đường link ".../spreadsheets/d/<mã>/edit...". */
function qlhhSheetId_(s) {
  s = String(s).trim();
  var m = s.match(/\/d\/([a-zA-Z0-9_-]{20,})/);
  return m ? m[1] : s;
}

/**
 * Sheet nguồn + nơi lưu trạng thái.
 * - Có QLHH_SHEET_ID (dự án Apps Script RIÊNG, tài khoản chỉ cần quyền XEM Sheet): đọc Sheet theo mã,
 *   trạng thái lưu ở một bảng tính riêng "QLHH - trạng thái đồng bộ" trong Drive của tài khoản chạy (tự tạo lần đầu). Không ghi gì vào Sheet gốc.
 * - Không có: mã gắn ngay trong Sheet (cần quyền sửa), trạng thái ở tab ẩn của chính Sheet đó.
 */
function qlhhSources_(cfg) {
  if (!cfg.sheetId) { var ss = SpreadsheetApp.getActiveSpreadsheet(); return { source: ss, stateBook: ss }; }
  var props = PropertiesService.getScriptProperties();
  var source = SpreadsheetApp.openById(cfg.sheetId);
  var stateId = props.getProperty("QLHH_STATE_BOOK_ID");
  var book = null;
  if (stateId) { try { book = SpreadsheetApp.openById(stateId); } catch (e) { book = null; } }
  if (!book) { book = SpreadsheetApp.create("QLHH - trạng thái đồng bộ (đừng xóa)"); props.setProperty("QLHH_STATE_BOOK_ID", book.getId()); }
  return { source: source, stateBook: book };
}

// ---- Đọc tab GIỐNG HỆT máy tính (SpreadsheetReader.ReadCsv + BestTable + DropPersonalColumns trong C#):
// tự tìm dòng tiêu đề (bỏ qua dòng tiêu đề/hướng dẫn phía trên), cột trùng tên đánh _1/_2, cột tên trống thành __col{i}.
var QLHH_ID_HEADERS = ["orderid", "madonhang", "iddonhang", "madon", "trackingid", "trackingnumber", "mavandon", "mavandontrahang", "mvdtrahang",
  "returnlogisticstrackingid", "returntrackingid", "returnorderid", "returnid", "masokhieunai", "makhieunai"];
var QLHH_CAT_HEADERS = [
  ["productname", "product", "tensanpham", "tensanphamtrensan", "tenhanghoa", "itemname", "sellersku", "masku", "skuname", "tenphanloai", "variation", "hang", "sanpham"],
  ["quantity", "qty", "soluong", "returnquantity", "soluonghoan", "skuquantityofreturn", "sl"],
  ["orderstatus", "returnstatus", "trangthaidonhang", "trangthaitrahang", "trangthaitrahanghoantien", "trangthaihoan", "trangthaive", "trangthai"]];

/** = SpreadsheetReader.NormalizeHeader: bỏ dấu, đ->d, chữ thường, chỉ giữ a-z0-9. */
function qlhhNormHeader_(v) {
  var s = String(v == null ? "" : v).normalize("NFD").replace(/[̀-ͯ]/g, "").replace(/đ/g, "d").replace(/Đ/g, "D").toLowerCase();
  return s.replace(/[^a-z0-9]/g, "");
}

function qlhhHeaderNames_(cells) {
  var seen = {}, names = [];
  for (var i = 0; i < cells.length; i++) {
    var name = String(cells[i] == null ? "" : cells[i]).trim();
    if (name.length === 0) name = "__col" + i;
    if (!Object.prototype.hasOwnProperty.call(seen, name)) seen[name] = 0;
    else name = name + "_" + (++seen[name]);
    names.push(name);
  }
  return names;
}

/** Bỏ ô trống ở cuối mỗi dòng như Sheets API (Values.get) mà máy tính đang nhận qua CSV. */
function qlhhTrimRow_(r) {
  var n = r.length;
  while (n > 0 && String(r[n - 1] == null ? "" : r[n - 1]) === "") n--;
  return r.slice(0, n).map(function (v) { return String(v == null ? "" : v); });
}

/** Ma trận ô -> dòng {tên cột: chữ}; không thấy bảng đơn thì trả mảng rỗng (máy tính cũng bỏ tab đó). */
function qlhhTable_(values) {
  var matrix = values.map(qlhhTrimRow_);
  var best = null, bestScore = -1;
  for (var h = 0; h < matrix.length; h++) {
    var keys = matrix[h].map(qlhhNormHeader_);
    var idc = keys.filter(function (k) { return QLHH_ID_HEADERS.indexOf(k) >= 0; }).length;
    var cats = QLHH_CAT_HEADERS.filter(function (set) { return keys.some(function (k) { return set.indexOf(k) >= 0; }); }).length;
    if (idc === 0 || cats === 0) continue;
    var names = qlhhHeaderNames_(matrix[h]), rows = [];
    for (var r = h + 1; r < matrix.length; r++) {
      var d = {}, any = false;
      for (var c = 0; c < names.length; c++) {
        var v = c < matrix[r].length ? matrix[r][c] : "";
        d[names[c]] = v;
        if (v.trim() !== "") any = true;
      }
      if (any) rows.push(d);
    }
    var score = cats * 10 + idc;
    if (rows.length > 0 && score > bestScore) { best = rows; bestScore = score; }
  }
  if (!best) return [];
  var personal = QLHH_PERSONAL.concat(["Tên khách hàng", "Số điện thoại", "Địa chỉ", "Tỉnh", "Huyện", "Ghi chú vận chuyển", "Người tạo đơn"].map(qlhhNormHeader_));
  return best.map(function (row) {
    var o = {};
    Object.keys(row).forEach(function (k) { if (personal.indexOf(qlhhNormHeader_(k)) < 0) o[k] = row[k]; });
    return o;
  });
}

/**
 * Tab ẩn "Vận đơn huỷ" chỉ có 2 cột mã (Mã đơn, Mã vận đơn) và có dòng tên + mô tả phía trên: bộ đọc bảng chung (cần thêm cột
 * hàng/SL/trạng thái) bỏ qua nó. Đọc riêng: dòng tiêu đề đầu tiên có CẢ "Mã đơn" và "Mã vận đơn". Không thấy thì trả [].
 */
function qlhhTrackTable_(values) {
  var matrix = values.map(qlhhTrimRow_);
  for (var h = 0; h < matrix.length; h++) {
    var keys = matrix[h].map(qlhhNormHeader_);
    if (keys.indexOf("madon") < 0 || keys.indexOf("mavandon") < 0) continue;
    var names = qlhhHeaderNames_(matrix[h]), rows = [];
    for (var r = h + 1; r < matrix.length; r++) {
      var d = {}, any = false;
      for (var c = 0; c < names.length; c++) {
        var v = c < matrix[r].length ? matrix[r][c] : "";
        d[names[c]] = v;
        if (v.trim() !== "") any = true;
      }
      if (any) rows.push(d);
    }
    return rows;
  }
  return [];
}

/** Đọc một tab như máy tính đọc (xem qlhhTable_); tab tra mã "Vận đơn huỷ" đọc bằng qlhhTrackTable_. */
function qlhhReadTab_(sheet) {
  var values = sheet.getDataRange().getDisplayValues();
  return QLHH.key(sheet.getName()) === QLHH.key(QLHH.TRACK_TAB_NAME) ? qlhhTrackTable_(values) : qlhhTable_(values);
}

/** Tab tra phân loại: Shopee tab Trả hàng chỉ ghi mã phân loại, tên (màu, size) lấy ở đây. */
var QLHH_VARIANT_TABS = ["Sản phẩm & tồn", "Đơn hàng"];
var QLHH_VARIANT_MAX_ROWS = 12000;
var QLHH_TAB_COLS = 20;
var QLHH_LINES_MAX_ROWS = 60000;   // tab tra cứu dùng để điền màu/size đơn hủy: đọc sâu hơn (26/12/2026: 12.000 dòng chỉ tới ~13/12)
var QLHH_LINES_COLS = 16;
var QLHH_WIDE_CACHE = {};
var QLHH_VALUES_CACHE = {};   // mỗi lần chạy chỉ đọc một lần mỗi tab tra cứu (tab Đơn hàng dùng cho cả tra phân loại lẫn đơn giao thất bại)

function qlhhTabValues_(sh) {
  var k = sh.getName();
  if (!Object.prototype.hasOwnProperty.call(QLHH_VALUES_CACHE, k)) {
    var rows = Math.min(sh.getLastRow(), QLHH_VARIANT_MAX_ROWS), cols = Math.min(sh.getLastColumn(), QLHH_TAB_COLS);
    QLHH_VALUES_CACHE[k] = rows < 2 || cols < 1 ? [] : sh.getRange(1, 1, rows, cols).getDisplayValues();
  }
  return QLHH_VALUES_CACHE[k];
}

function qlhhWideValues_(sh) {
  var k = sh.getName();
  if (!Object.prototype.hasOwnProperty.call(QLHH_WIDE_CACHE, k)) {
    var rows = Math.min(sh.getLastRow(), QLHH_LINES_MAX_ROWS), cols = Math.min(sh.getLastColumn(), QLHH_LINES_COLS);
    QLHH_WIDE_CACHE[k] = rows < 2 || cols < 1 ? [] : sh.getRange(1, 1, rows, cols).getDisplayValues();
  }
  return QLHH_WIDE_CACHE[k];
}

/** Chỉ giữ các cột về hàng (mã phân loại, phân loại, mã đơn, tên sản phẩm, SL), không đọc cột cá nhân. Dòng tiêu đề: có cả "Mã phân loại" và "Phân loại". */
function qlhhVariantTable_(values) {
  for (var h = 0; h < Math.min(values.length, 6); h++) {
    var keys = values[h].map(qlhhNormHeader_), a = keys.indexOf("maphanloai"), b = keys.indexOf("phanloai");
    if (a < 0 || b < 0) continue;
    var iOid = keys.indexOf("madon"), iProd = keys.indexOf("tensanpham"), iQty = keys.indexOf("sl");
    var cell = function (r, i) { return i < 0 || values[r][i] == null ? "" : String(values[r][i]).trim(); };
    var rows = [];
    for (var r = h + 1; r < values.length; r++) {
      var vid = cell(r, a), name = cell(r, b);
      if (!vid || !name) continue;
      var out = { "Mã phân loại": vid, "Phân loại": name };
      if (iOid >= 0 && iProd >= 0) { out["Mã đơn"] = cell(r, iOid); out["Tên sản phẩm"] = cell(r, iProd); if (iQty >= 0) out["SL"] = cell(r, iQty); }
      rows.push(out);
    }
    return rows;
  }
  return [];
}

/** Đọc các tab tra phân loại chưa nằm trong danh sách tab đọc. Lỗi ở đây KHÔNG được làm hỏng lần đồng bộ: bỏ qua và ghi nhật ký. */
function qlhhLookupTabs_(ss, pickedNames) {
  var out = [];
  QLHH_VARIANT_TABS.forEach(function (name) {
    try {
      var sh = ss.getSheetByName(name);
      if (!sh || pickedNames.indexOf(sh.getName()) >= 0) return;
      var values = qlhhWideValues_(sh);
      if (values.length < 2) return;
      out.push(qlhhVariantTable_(values));
    } catch (e) { console.log("QLHH: bỏ qua tab tra phân loại [" + name + "]: " + e.message); }
  });
  return out;
}

/**
 * Đơn GIAO THẤT BẠI (Shopee ghi trạng thái "Đã huỷ", cột "Lý do huỷ" = "Failed Delivery"): hàng quay về shop nên là đơn hoàn.
 * Lấy thẳng từ tab "Đơn hàng" (luôn mới) thay vì chờ tab Huỷ/Bom. Chỉ đọc các cột cần, không đọc dữ liệu người mua.
 * Tắt bằng thuộc tính QLHH_FAILED_DELIVERY = false. Lỗi ở đây KHÔNG làm hỏng đồng bộ.
 */
var QLHH_FAILED_TAB = "Đơn hàng";

function qlhhFailedDeliveryRows_(values) {
  for (var h = 0; h < Math.min(values.length, 6); h++) {
    var keys = values[h].map(qlhhNormHeader_);
    var ix = function (k) { return keys.indexOf(k); };
    var iId = ix("madon"), iSt = ix("trangthai"), iWhy = ix("lydohuy");
    if (iId < 0 || iSt < 0 || iWhy < 0) continue;
    var iDate = ix("ngaydat"), iName = ix("tensanpham"), iVar = ix("phanloai"), iQty = ix("sl"), iVid = ix("maphanloai"), iUpd = ix("capnhat");
    var cell = function (r, i) { return i < 0 || values[r][i] == null ? "" : String(values[r][i]).trim(); };
    var rows = [];
    for (var r = h + 1; r < values.length; r++) {
      if (!/failed.?delivery/i.test(cell(r, iWhy)) || qlhhNormHeader_(cell(r, iSt)).indexOf("huy") < 0 || !cell(r, iId)) continue;
      var upd = cell(r, iUpd);
      rows.push({ "Ngày": upd || cell(r, iDate), "Mã đơn": cell(r, iId), "Loại": "Bom (giao thất bại)", "Ai huỷ": "Shopee", "Cập nhật": upd,
        "Tên sản phẩm": cell(r, iName), "Phân loại": cell(r, iVar), "SL": cell(r, iQty), "Mã phân loại": cell(r, iVid) });
    }
    return rows;
  }
  return [];
}

function qlhhFailedDeliveryTabs_(ss, pickedNames) {
  try {
    if (PropertiesService.getScriptProperties().getProperty("QLHH_FAILED_DELIVERY") === "false") return [];
    var sh = ss.getSheetByName(QLHH_FAILED_TAB);
    if (!sh || pickedNames.indexOf(sh.getName()) >= 0) return [];
    var values = qlhhTabValues_(sh);
    if (values.length < 2) return [];
    var out = qlhhFailedDeliveryRows_(values);
    return out.length ? [out] : [];
  } catch (e) { console.log("QLHH: bỏ qua đơn giao thất bại từ tab Đơn hàng: " + e.message); return []; }
}

function qlhhSheets_(ss, cfg) {
  var all = ss.getSheets();
  // tên tab cách nhau dấu phẩy hoặc chấm phẩy (như ô "Tab" trên máy tính); so không phân biệt dấu/hoa thường/khoảng trắng
  var wanted = cfg.tabs ? cfg.tabs.split(/[,;]/).map(function (s) { return QLHH.key(s); }).filter(function (s) { return s; }) : null;
  return all.filter(function (sh) {
    var n = sh.getName();
    if (n === QLHH_STATE_SHEET || n === QLHH_STOCK_STATE) return false;
    if (QLHH.key(n) === QLHH.key(QLHH.TRACK_TAB_NAME)) return true;   // tab ẩn "Vận đơn huỷ" luôn đọc nếu có
    return wanted ? wanted.indexOf(QLHH.key(n)) >= 0 : n.charAt(0) !== "_";
  });
}

/** "Giờ Việt Nam" dạng mili-giây với thành phần ngày giờ coi như UTC (quy ước của QLHH). */
function qlhhNowLocal_() {
  var s = Utilities.formatDate(new Date(), "Asia/Ho_Chi_Minh", "yyyy-MM-dd HH:mm:ss").split(/[- :]/).map(Number);
  return { ms: QLHH.makeDate(s[0], s[1], s[2], s[3], s[4], s[5]), year: s[0] };
}

function qlhhHash_(obj) {
  var bytes = Utilities.computeDigest(Utilities.DigestAlgorithm.SHA_256, JSON.stringify(obj), Utilities.Charset.UTF_8);
  return Utilities.base64Encode(bytes).slice(0, 22);
}

function qlhhParcelKey_(p) {
  return [p.orderId, p.returnOrderId, p.track, p.returnTrack].join("|");
}

function qlhhStateSheet_(ss) {
  var sh = ss.getSheetByName(QLHH_STATE_SHEET);
  if (!sh) { sh = ss.insertSheet(QLHH_STATE_SHEET); sh.hideSheet(); sh.getRange(1, 1, 1, 2).setValues([["key", "hash"]]); }
  return sh;
}

function qlhhLoadState_(sh) {
  var map = {};
  var n = sh.getLastRow();
  if (n < 2) return map;
  sh.getRange(2, 1, n - 1, 2).getValues().forEach(function (r) { if (r[0]) map[String(r[0])] = String(r[1]); });
  return map;
}

function qlhhSaveState_(sh, map) {
  var keys = Object.keys(map);
  sh.clearContents();
  var rows = [["key", "hash"]].concat(keys.map(function (k) { return [k, map[k]]; }));
  sh.getRange(1, 1, rows.length, 2).setValues(rows);
}

/** Gửi một lô; trả về kết quả JSON hoặc ném lỗi (đã ghi lý do, KHÔNG có khóa). */
function qlhhPost_(cfg, parcels, signature) {
  var res = UrlFetchApp.fetch(cfg.url + "/v1/import/sheet", {
    method: "post", contentType: "application/json; charset=utf-8", muteHttpExceptions: true,
    headers: { "X-Import-Key": cfg.key }, payload: JSON.stringify({ signature: signature, parcels: parcels }),
  });
  var code = res.getResponseCode();
  var text = res.getContentText();
  if (code === 200) return JSON.parse(text);
  var msg = "";
  try { msg = (JSON.parse(text).error || {}).message || ""; } catch (e) { msg = ""; }
  var err = new Error("Cloud báo lỗi " + code + (msg ? ": " + msg : ""));
  err.code = code;
  throw err;
}

/**
 * Hàm chạy theo lịch (trigger). full = true: gửi lại TẤT CẢ kiện (đối soát), cloud tự bỏ qua kiện không đổi.
 * Trả về chuỗi tóm tắt (cũng ghi vào nhật ký Apps Script).
 */
function qlhhSyncToCloud(full) {
  var lock = LockService.getScriptLock();
  if (!lock.tryLock(5000)) { console.log("QLHH: lần chạy trước chưa xong, bỏ qua."); return "busy"; }
  try {
    QLHH_VALUES_CACHE = {};
    var cfg = qlhhProps_();
    if (!cfg.url || !cfg.key) throw new Error("Chưa đặt QLHH_CLOUD_URL hoặc QLHH_IMPORT_KEY trong Thuộc tính tập lệnh.");
    var src = qlhhSources_(cfg);
    var picked = qlhhSheets_(src.source, cfg);
    var tabs = picked.map(qlhhReadTab_);
    tabs = tabs.concat(qlhhFailedDeliveryTabs_(src.source, picked.map(function (s) { return s.getName(); })));
    var lookups = qlhhLookupTabs_(src.source, picked.map(function (s) { return s.getName(); }));
    var now = qlhhNowLocal_();
    var out = QLHH.sheetToParcels(tabs, { skipTypes: cfg.skipTypes, maxDays: cfg.maxDays, onlyReturns: cfg.onlyReturns, now: now.ms, year: now.year, lookups: lookups, arrivedFallback: true });

    var stateSheet = qlhhStateSheet_(src.stateBook);
    var state = full === true ? {} : qlhhLoadState_(stateSheet);
    var changed = [], hashes = {};
    out.parcels.forEach(function (p) {
      p.buyerNote = "";                       // không bao giờ gửi ghi chú người mua
      if (p.rawDetails) { delete p.rawDetails.buyerReturnNote; delete p.rawDetails.buyerOrderNote; delete p.rawDetails.buyerUsername; delete p.rawDetails.deliveryAddress; delete p.rawDetails.returnAddress; }
      var k = qlhhParcelKey_(p), h = qlhhHash_(p);
      hashes[k] = h;
      if (state[k] !== h) changed.push({ k: k, h: h, p: p });
    });

    var sent = 0, added = 0, updated = 0, ambiguous = 0, skippedDeleted = 0;
    var signature = qlhhHash_(Object.keys(hashes).sort().map(function (k) { return hashes[k]; }));
    for (var i = 0; i < changed.length; i += QLHH_BATCH) {
      var batch = changed.slice(i, i + QLHH_BATCH);
      var r;
      try { r = qlhhPost_(cfg, batch.map(function (x) { return x.p; }), signature); }
      catch (e) {
        // 401 (sai khóa), 429 (hết hạn mức ngày): dừng, lần sau gửi tiếp phần còn lại. Không thử lại dồn dập.
        console.log("QLHH: dừng sau " + sent + " kiện. " + e.message);
        break;
      }
      batch.forEach(function (x) { state[x.k] = x.h; });
      sent += batch.length; added += r.added; updated += r.updated; ambiguous += (r.ambiguous || []).length; skippedDeleted += r.skippedDeleted || 0;
    }
    // bỏ dấu của kiện không còn trên Sheet
    Object.keys(state).forEach(function (k) { if (!Object.prototype.hasOwnProperty.call(hashes, k)) delete state[k]; });
    qlhhSaveState_(stateSheet, state);

    var note = "QLHH: " + out.parcels.length + " kiện trên Sheet, gửi " + sent + "/" + changed.length + " kiện đổi (thêm " + added + ", cập nhật " + updated +
      (ambiguous ? ", " + ambiguous + " nhập nhằng cần kiểm tra trên app" : "") + (out.build.variantsFilled ? ", điền phân loại cho " + out.build.variantsFilled + " dòng từ mã phân loại" : "") + (skippedDeleted ? ", " + skippedDeleted + " đã xóa nên bỏ qua" : "") + ").";
    console.log(note);
    return note;
  } finally {
    lock.releaseLock();
  }
}

// ---- Trừ kho: gửi các dòng tab "Đơn hàng" lên sổ kho. Chỉ lấy mã đơn, trạng thái, số lượng, mã sản phẩm / phân loại, ngày đặt.
var QLHH_STOCK_STATE = "_qlhh_stock";
var QLHH_STOCK_BATCH = 500;

/** "2026-11-23 10:05", "23/11/2026" hoặc "10:05 23/11/2026" (giờ Việt Nam) -> mili-giây thật; không đọc được thì null. */
function qlhhOrderTime_(v) {
  var s = String(v || "").trim(), d = s.match(/(\d{4})-(\d{1,2})-(\d{1,2})/), y, mo, day;
  if (d) { y = +d[1]; mo = +d[2]; day = +d[3]; }
  else { d = s.match(/(\d{1,2})[\/-](\d{1,2})[\/-](\d{4})/); if (!d) return null; day = +d[1]; mo = +d[2]; y = +d[3]; }
  var t = s.match(/(\d{1,2}):(\d{2})/);
  return Date.UTC(y, mo - 1, day, t ? +t[1] : 0, t ? +t[2] : 0) - 7 * 3600000;
}

function qlhhSaleLines_(values) {
  var matrix = values.map(qlhhTrimRow_), lines = {};
  for (var h = 0; h < matrix.length; h++) {
    var keys = matrix[h].map(qlhhNormHeader_);
    var at = {};
    ["madon", "trangthai", "sl", "masp", "maphanloai", "ngaydat"].forEach(function (k) { at[k] = keys.indexOf(k); });
    if (at.madon < 0 || at.trangthai < 0 || at.sl < 0 || at.masp < 0) continue;
    for (var r = h + 1; r < matrix.length; r++) {
      var get = function (k) { return at[k] >= 0 && at[k] < matrix[r].length ? String(matrix[r][at[k]]).trim() : ""; };
      var order = get("madon"), item = get("masp"), qty = Number(get("sl").replace(/[.,](?=\d{3}\b)/g, ""));
      if (!order || !item || !(qty > 0) || Math.floor(qty) !== qty) continue;
      var variant = item + ":" + (get("maphanloai") || "0"), k = order + "|" + variant;
      if (lines[k]) lines[k].qty += qty;
      else lines[k] = { orderId: order, variantId: variant, qty: qty, status: get("trangthai"), createdAt: qlhhOrderTime_(get("ngaydat")) };
    }
    break;
  }
  return lines;
}

/** Gửi các dòng đơn đã đổi. Cloud chưa có bảng mã kho thì báo lỗi và không lưu dấu, lần sau gửi lại. */
function qlhhSyncStock() {
  var cfg = qlhhProps_();
  if (!cfg.url || !cfg.key) return "chưa cấu hình";
  if (!cfg.stock) return "trừ kho đang tắt";   // bật bằng thuộc tính tập lệnh QLHH_STOCK = true
  var src = qlhhSources_(cfg);
  var tab = src.source.getSheets().filter(function (s) { return qlhhNormHeader_(s.getName()) === "donhang"; })[0];
  if (!tab) return "không có tab Đơn hàng";
  var sheet = src.stateBook.getSheetByName(QLHH_STOCK_STATE);
  if (!sheet) { sheet = src.stateBook.insertSheet(QLHH_STOCK_STATE); sheet.hideSheet(); }
  var state = qlhhLoadState_(sheet), lines = qlhhSaleLines_(tab.getDataRange().getDisplayValues());
  var changed = Object.keys(lines).map(function (k) { return { k: k, h: qlhhHash_(lines[k]), line: lines[k] }; })
    .filter(function (x) { return state[x.k] !== x.h; });
  var sent = 0, deducted = 0, unknown = [];
  for (var i = 0; i < changed.length; i += QLHH_STOCK_BATCH) {
    var batch = changed.slice(i, i + QLHH_STOCK_BATCH);
    var res = UrlFetchApp.fetch(cfg.url + "/v1/stock/sales", {
      method: "post", contentType: "application/json; charset=utf-8", muteHttpExceptions: true,
      headers: { "X-Import-Key": cfg.key }, payload: JSON.stringify({ lines: batch.map(function (x) { return x.line; }) }),
    });
    if (res.getResponseCode() !== 200) { console.log("QLHH kho: dừng, cloud báo lỗi " + res.getResponseCode()); break; }
    var r = JSON.parse(res.getContentText());
    deducted += r.deducted || 0;
    (r.unknownStatus || []).forEach(function (s) { if (unknown.indexOf(s) < 0) unknown.push(s); });
    batch.forEach(function (x) { state[x.k] = x.h; });
    sent += batch.length;
  }
  Object.keys(state).forEach(function (k) { if (!Object.prototype.hasOwnProperty.call(lines, k)) delete state[k]; });
  qlhhSaveState_(sheet, state);
  var note = "QLHH kho: gửi " + sent + "/" + changed.length + " dòng đơn đổi, trừ " + deducted + " cái" +
    (unknown.length ? "; trạng thái lạ (không trừ): " + unknown.join(", ") : "") + ".";
  console.log(note);
  return note;
}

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

/** Trigger mỗi đêm: đối soát đầy đủ (gửi lại mọi kiện; cloud chỉ ghi kiện thật sự đổi). */
function qlhhNightlyFull() { qlhhSyncToCloud(true); }

/** Chạy MỘT lần bằng tay để tạo lịch tự động (xóa lịch QLHH cũ nếu có). */
function qlhhInstallTriggers() {
  ScriptApp.getProjectTriggers().forEach(function (t) {
    var f = t.getHandlerFunction();
    if (f === "qlhhTimerSync" || f === "qlhhNightlyFull") ScriptApp.deleteTrigger(t);
  });
  ScriptApp.newTrigger("qlhhTimerSync").timeBased().everyMinutes(5).create();
  ScriptApp.newTrigger("qlhhNightlyFull").timeBased().atHour(2).everyDays(1).inTimezone("Asia/Ho_Chi_Minh").create();
  return "Đã tạo lịch: mỗi 5 phút + đối soát lúc 2 giờ sáng.";
}

/**
 * Chẩn đoán (KHÔNG gửi gì lên cloud, KHÔNG ghi nội dung đơn ra nhật ký): tên tab, số dòng, dòng tiêu đề,
 * tab nào được đọc, và bao nhiêu kiện có mã đơn / mã yêu cầu / mã vận đơn.
 */
function qlhhDiagnose() {
  QLHH_VALUES_CACHE = {};
  var cfg = qlhhProps_();
  var src = qlhhSources_(cfg);
  var picked = qlhhSheets_(src.source, cfg).map(function (s) { return s.getName(); });
  src.source.getSheets().forEach(function (sh) {
    var lastCol = sh.getLastColumn(), lastRow = sh.getLastRow();
    var header = lastCol > 0 && lastRow > 0 ? sh.getRange(1, 1, 1, lastCol).getDisplayValues()[0] : [];
    console.log("TAB [" + sh.getName() + "]" + (sh.isSheetHidden() ? " (ẩn)" : "") + (picked.indexOf(sh.getName()) >= 0 ? " ĐƯỢC ĐỌC" : " bỏ qua") +
      " | " + lastRow + " dòng | tiêu đề: " + header.map(function (h) { return "«" + h + "»"; }).join(" "));
  });
  var pickedSheets = qlhhSheets_(src.source, cfg);
  var tabs = pickedSheets.map(qlhhReadTab_);
  tabs = tabs.concat(qlhhFailedDeliveryTabs_(src.source, pickedSheets.map(function (s) { return s.getName(); })));
  var lookups = qlhhLookupTabs_(src.source, pickedSheets.map(function (s) { return s.getName(); }));
  var now = qlhhNowLocal_();
  var out = QLHH.sheetToParcels(tabs, { skipTypes: cfg.skipTypes, maxDays: cfg.maxDays, onlyReturns: cfg.onlyReturns, now: now.ms, year: now.year, lookups: lookups, arrivedFallback: true });
  var ps = out.parcels;
  var c = function (f) { return ps.filter(function (p) { return p[f]; }).length; };
  console.log("KẾT QUẢ: " + ps.length + " kiện | có mã đơn " + c("orderId") + " | có mã yêu cầu " + c("returnOrderId") + " | có mã vận đơn " + c("track") +
    " | dòng sau gộp " + out.build.rows.length + " | điền phân loại từ mã " + out.build.variantsFilled + " | bỏ do quá cũ " + out.build.tooOld + " | bỏ theo loại " + out.build.skippedCancelTypes);
}

/** Chạy thử bằng tay (xem kết quả ở Nhật ký thực thi). */
function qlhhTestNow() { return qlhhSyncToCloud(false); }
