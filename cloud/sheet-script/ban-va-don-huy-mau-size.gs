
// ===================================================================================================
// BẢN VÁ 26/12/2026 — ĐƠN HỦY CÓ MÀU / SIZE. DÁN NGUYÊN ĐOẠN NÀY XUỐNG CUỐI TỆP "QLHH" (không xóa gì cả).
// Tab Huỷ chỉ có "sản phẩm đầu tiên (+n)"; màu/size lấy từ tab "Đơn hàng" (mỗi dòng 1 phân loại).
// Không có trong tab "Đơn hàng" thì để trống, không đoán. Chỉ đọc các cột về hàng, không đọc cột cá nhân.
// Khi sau này dán cả tệp QLHH mới (đã có sẵn phần này) thì đoạn vá này tự biến mất cùng bản cũ.
// ===================================================================================================

/** Ghi đè bản cũ (khai báo sau thắng): ngoài mã phân loại + phân loại, giữ thêm mã đơn, tên sản phẩm, SL. */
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

/** Các dòng hàng theo mã đơn từ tab có Mã đơn + Tên sản phẩm + Phân loại. */
function qlhhOrderLines_(tabs, lookups) {
  var lines = {}, seen = {}, any = false;
  (lookups || []).concat(tabs).forEach(function (rows) {
    rows.forEach(function (r) {
      var oid = "", name = "", vari = "", vid = "", qs = "";
      Object.keys(r).forEach(function (k) {
        var kk = QLHH.key(k), v = r[k] == null ? "" : String(r[k]).trim();
        if (kk === "madon") oid = v; else if (kk === "tensanpham") name = v; else if (kk === "phanloai") vari = v; else if (kk === "maphanloai") vid = v; else if (kk === "sl") qs = v;
      });
      if (!oid || !name || !vari) return;
      var o = oid.toUpperCase(), sig = o + "\u0001" + name + "\u0001" + vari + "\u0001" + vid;
      if (seen[sig]) return;
      seen[sig] = true;
      var mq = /^\s*-?\d+/.exec(qs), q = mq ? parseInt(mq[0], 10) : 0;
      if (!Object.prototype.hasOwnProperty.call(lines, o)) lines[o] = [];
      lines[o].push({ name: name, variation: vari, vid: vid, qty: q > 0 && q <= 2147483647 ? q : 1 });
      any = true;
    });
  });
  return any ? lines : null;
}

/** Mỗi dòng tab Huỷ chưa có phân loại -> nhiều dòng (mỗi phân loại một dòng) lấy từ tab Đơn hàng. */
function qlhhExpandCancelRows_(tabs, lookups) {
  var lines = qlhhOrderLines_(tabs, lookups);
  if (!lines) return tabs;
  return tabs.map(function (rows) {
    if (!rows.length || QLHH.tabKind(rows) !== "huy") return rows;
    var out = [];
    rows.forEach(function (r) {
      var oid = "", hasVar = false, kName = null, kQty = null;
      Object.keys(r).forEach(function (k) {
        var kk = QLHH.key(k), v = r[k] == null ? "" : String(r[k]).trim();
        if (kk === "madon") oid = v; else if ((kk === "phanloai" || kk === "maphanloai") && v) hasVar = true;
        else if (kk === "tensanpham" || (kk === "sanpham" && kName === null)) kName = k; else if (kk === "sl") kQty = k;
      });
      var ls = oid && !hasVar && Object.prototype.hasOwnProperty.call(lines, oid.toUpperCase()) ? lines[oid.toUpperCase()] : null;
      if (!ls) { out.push(r); return; }
      ls.forEach(function (l) {
        var c = {};
        Object.keys(r).forEach(function (k) { c[k] = r[k]; });
        c[kName || "Tên sản phẩm"] = l.name; c["Phân loại"] = l.variation; c["Mã phân loại"] = l.vid; c[kQty || "SL"] = String(l.qty);
        out.push(c);
      });
    });
    return out;
  });
}

(function () {
  var orig = QLHH.sheetToParcels;
  QLHH.sheetToParcels = function (tabs, opts) {
    try { tabs = qlhhExpandCancelRows_(tabs, opts && opts.lookups); } catch (e) { console.log("QLHH: bỏ qua bổ sung màu/size đơn hủy: " + e.message); }
    return orig.call(QLHH, tabs, opts);
  };
})();
