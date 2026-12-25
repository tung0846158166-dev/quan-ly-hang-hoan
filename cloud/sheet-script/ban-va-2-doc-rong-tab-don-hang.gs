
// ===================================================================================================
// BẢN VÁ 2 (26/12/2026) — ĐỌC SÂU HƠN TAB "ĐƠN HÀNG" ĐỂ ĐƠN HỦY CŨ CŨNG CÓ MÀU / SIZE.
// DÁN NGUYÊN ĐOẠN NÀY XUỐNG CUỐI TỆP "QLHH", dưới bản vá 1 (không xóa gì cả).
// Trước đây chỉ đọc 12.000 dòng mới nhất của tab tra cứu (tới khoảng 13/12); nay đọc tới 60.000 dòng, chỉ 16 cột đầu.
// Việc đọc rộng chỉ dùng để tra màu/size; phần nhận đơn giao thất bại vẫn đọc như cũ.
// ===================================================================================================

var QLHH_LINES_MAX_ROWS = 60000;
var QLHH_LINES_COLS = 16;
var QLHH_WIDE_CACHE = {};

function qlhhWideValues_(sh) {
  var k = sh.getName();
  if (!Object.prototype.hasOwnProperty.call(QLHH_WIDE_CACHE, k)) {
    var rows = Math.min(sh.getLastRow(), QLHH_LINES_MAX_ROWS), cols = Math.min(sh.getLastColumn(), QLHH_LINES_COLS);
    QLHH_WIDE_CACHE[k] = rows < 2 || cols < 1 ? [] : sh.getRange(1, 1, rows, cols).getDisplayValues();
  }
  return QLHH_WIDE_CACHE[k];
}

/** Ghi đè bản cũ (khai báo sau thắng): đọc sâu hơn cho tab tra cứu. Lỗi ở đây KHÔNG làm hỏng đồng bộ. */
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
