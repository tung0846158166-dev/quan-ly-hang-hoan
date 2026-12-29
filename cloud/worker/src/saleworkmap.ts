/**
 * Bảng "Đang chờ hoàn" của Salework -> kiện nhập, chạy trên cloud (28/12/2026).
 * Bản TypeScript của v2 Core/Import: PlatformImportPrep (một file) + TikTokMapper.Map, đối chiếu bằng cloud/golden/salework-vectors.json do C# sinh.
 * Chỉ giữ những ô mà máy tính thật sự gửi lên cloud (CloudImportSink.ToIncoming).
 */
import QLHH from "../../sheet-script/qlhh-core.js";
import type { CancelledOrder, SaleworkOrder } from "./salework";

export type SheetRow = Record<string, string>;
export interface MappedItem { product: string; color: string; size: string; qty: number; returnedQty: number; sellerSku: string | null; skuId: string | null }
export interface MappedParcel {
  shipDate: string; returnDate: string; recvDate: string; platform: string; orderType: string; isPartialReturn: boolean; platformStatus: string;
  returnedAt: string; preOrder: string; orderId: string; returnOrderId: string; forwardTrack: string; returnTrack: string; trackingCodes: string[];
  track: string; altTrack: string; carrier: string; price: number; priceHasValue: boolean; priceNeedsReview: boolean | null;
  importSelectedPriceMode: string; status: string; note: string; items: MappedItem[]; deadline: string; importPriceBasis: string; rawDetails: null;
}
export interface MapResult { parcels: MappedParcel[]; skipped: number; failedDelivery: number }

const { removeTones, key: keyOf, cleanTrackingCode, normalizeScientificOrderId, parseQuantity, parseMoney, extractDate } = QLHH;
const clean = (v: string) => cleanTrackingCode(normalizeScientificOrderId(v));
const uniq = (a: string[]) => [...new Set(a.filter((c) => c.length > 0))];

// ------------------------------------------------------------------ đơn Salework -> dòng y như file "Xuất excel"
/** Giờ Việt Nam "HH:mm:ss DD/MM/YYYY" như trang Salework ghi vào file. */
function vnStamp(iso: string): string {
  const ms = Date.parse(iso);
  if (!iso || !Number.isFinite(ms)) return "";
  const s = new Date(ms + 7 * 3_600_000).toISOString();
  return `${s.slice(11, 19)} ${s.slice(8, 10)}/${s.slice(5, 7)}/${s.slice(0, 4)}`;
}
const n2s = (n: number | null | undefined) => (n === null || n === undefined ? "" : String(n));

/** Mỗi đơn chiếm max(số món Salework, số món trên sàn) dòng; các ô của đơn chỉ nằm ở dòng đầu. Bỏ hẳn các cột người mua. */
export function toSheetRows(orders: readonly SaleworkOrder[]): SheetRow[] {
  const rows: SheetRow[] = [];
  for (const o of orders) {
    const n = Math.max(o.items.length, o.swItems.length);
    for (let i = 0; i < n; i++) {
      const sw = o.swItems[i], it = o.items[i], first = i === 0;
      const f = (v: string) => (first ? v : "");
      rows.push({
        __partial: o.partial && first ? "1" : "",
        "Mã đơn hàng": f(o.code), "Trạng thái": f(o.state), "Ngày tạo đơn": f(vnStamp(o.createdAt)),
        "Mã sản phẩm": sw?.code ?? "", "Số lượng": n2s(sw?.qty), "Giá Salework": n2s(sw?.price),
        "Tên sản phẩm trên sàn": it?.name ?? "", "Số lượng_1": n2s(it?.qty), "Giá sàn TMĐT": n2s(it?.price),
        "Tổng COD": f(n2s(o.total)), "Mã phiếu nhập hoàn": "", "Lý do hoàn": f(o.reason), "Khách trả trước": f(n2s(o.paid)),
        "Mã vận đơn": f(o.track), "Đơn vị vận chuyển": f(o.carrier), "Shop": f(o.shop), "Tổng giá trị": f(n2s(o.paid || o.total)),
        "Ngày trả hàng thành công": f(vnStamp(o.returnedDate)), "Mã trả hàng": f(o.returnTrack),
        "Ngày xác nhận hoàn hàng": f(vnStamp(o.returnSuccess)), "Loại đơn hoàn": f(o.kind),
      });
    }
  }
  return rows;
}

/** Giờ Việt Nam "DD/MM/YYYY HH:mm", cách Sheet ghi ngày. */
export function vnMinute(iso: string): string {
  const [time = "", date = ""] = vnStamp(iso).split(" ");
  return date ? `${date} ${time.slice(0, 5)}` : "";
}

/**
 * Đơn hủy Shopee đã quét đóng gói -> kiện nhập, đi qua ĐÚNG bộ chuyển của Sheet (tab "Huỷ · chi tiết", loại "Huỷ sau chuẩn bị"),
 * nên Sheet gửi lại sau đó chỉ cập nhật chứ không thành đơn khác (29/12/2026).
 */
export function mapCancelledPacked(orders: readonly CancelledOrder[], nowMs: number, year: number): unknown[] {
  const rows = orders.flatMap((o) => (o.items.length > 0 ? o.items : [{ name: "", model: "", qty: 1 }]).map((i) => ({
    "Ngày": vnMinute(o.createdAt), "Mã": o.code, "Mã đơn": o.code, "Loại": "Huỷ sau chuẩn bị", "Ai huỷ": "", "Lý do": "Hủy sau khi shop đã đóng gói", "Khách ghi": "",
    "Tên sản phẩm": i.name, "Phân loại": i.model, "SL": String(i.qty || 1), "Tiền": o.total > 0 ? String(o.total) : "", "Trạng thái": "Đã huỷ", "Mã vận đơn": o.track,
  })));
  if (rows.length === 0) return [];
  // cột "Ngày" của Sheet là giờ khách ĐẶT; giờ hủy thật lấy từ Salework
  const cancelled = new Map(orders.map((o) => [o.code, vnMinute(o.cancelledAt)]));
  return QLHH.sheetToParcels([rows], { skipTypes: "", maxDays: "", onlyReturns: false, now: nowMs + 7 * 3_600_000, year }).parcels.map((raw) => {
    const p = raw as { orderId?: string; returnDate?: string }, at = cancelled.get(String(p.orderId ?? "").toUpperCase());
    return at ? { ...p, returnDate: at } : p;
  });
}

// ------------------------------------------------------------------ PlatformImportPrep: dòng sản phẩm phụ mang mã + trạng thái của dòng đơn
const ID_COLUMNS = new Set(["orderid", "madonhang", "iddonhang", "madon", "returnorderid", "returnid", "masokhieunai", "makhieunai", "mayeucautrahang",
  "returnlogisticstrackingid", "returntrackingid", "returntracking", "mavandontrahang", "mvdtrahang", "trackingid", "trackingnumber", "tracking", "mavandon", "mvd"]);
const isStatus = (k: string) => /status|trangthai|loaidonhoan/.test(k) || k === "trangthaitrahanghoantien";

export function inheritOrderCells(rows: readonly SheetRow[]): SheetRow[] {
  let ids: [string, string][] = [], statuses: [string, string][] = [];
  return rows.map((row) => {
    const filled = Object.entries(row).filter(([k, v]) => !k.startsWith("__source") && v.trim().length > 0);
    const own = filled.filter(([k]) => ID_COLUMNS.has(keyOf(k)));
    if (own.length > 0) { ids = own; statuses = filled.filter(([k]) => isStatus(keyOf(k))); return { ...row }; }
    const out = { ...row, ...Object.fromEntries(ids) };
    for (const [k, v] of statuses) if (!(row[k] ?? "").trim()) out[k] = v;
    return out;
  });
}

// ------------------------------------------------------------------ TikTokMapper.Map
/** DetectTikTokCarrierFromCode (được thử trước hàm nhận hãng chung). */
function tiktokCarrier(code: string): string {
  const t = code.toUpperCase().trim();
  if (!t) return "";
  if (/^8[0245][0-9]{10,12}$/.test(t)) return "J&T Express";
  if (t.startsWith("VT")) return "Viettel Post";
  if (t.startsWith("SPX")) return "SPX Express";
  if (t.startsWith("GHN") || t.startsWith("G8")) return "GHN";
  if (t.startsWith("S") && t.includes(".")) return "GHTK";
  if (/^(NLVN|NIVN|SHPVN)/.test(t)) return "Ninja Van";
  if (t.startsWith("VN") || t.endsWith("VN")) return "VNPost";
  if (/^(BEST|TTVN)/.test(t)) return "Best Express";
  return "";
}

export function parcelKey(orderId: string, track: string, returnOrderId: string): string {
  const code = cleanTrackingCode(track), id = returnOrderId.trim().toUpperCase();
  return code ? "TRACK:" + code + (id ? ":RETURN:" + id : "") : id ? "RETURN:" + id : "ORDER:" + orderId.trim().toUpperCase();
}

const REASONS: Record<string, string> = {
  "change of mind": "Đổi ý / Không còn nhu cầu", "ordered wrong size": "Đặt nhầm size", "item too big or too small": "Mặc rộng / chật không vừa",
  "poor quality": "Chất lượng kém", "product is defective or doesn't work": "Hàng lỗi / Không sử dụng được", "product doesn't match description": "Hàng không đúng mô tả",
  "missing parts or accessories": "Thiếu hàng / phụ kiện", "package damaged": "Bưu kiện hư hỏng", "suspected counterfeit": "Nghi ngờ hàng giả",
  "delayed delivery": "Giao hàng chậm trễ", "wrong product sent": "Shop gửi sai sản phẩm", "received the wrong item": "Shop gửi sai sản phẩm", "received wrong item": "Shop gửi sai sản phẩm",
};
const RETURN_SUB: Record<string, string> = {
  "awaiting customer shipment": "Chờ khách gửi hàng", "return shipped": "Đang vận chuyển về", "refund apply": "Chờ shop duyệt hoàn tiền", "return rejected": "Từ chối hoàn trả",
  "request canceled": "Khách đã hủy yêu cầu", "refund success": "Đã hoàn tiền", "completed": "Đã hoàn tất",
};
function returnStatus(status: string, sub: string): string {
  const vi = RETURN_SUB[sub.toLowerCase().trim()];
  if (vi) return vi;
  if (sub) return sub;
  if (status === "In Process") return "Đang xử lý";
  if (status === "To Process") return "Chờ xử lý";
  if (status === "Refund rejected") return "Từ chối hoàn";
  return status || "Chờ xử lý";
}
function trackingColumn(row: SheetRow): string[] {
  const raw = row["Tracking Codes"] || row["Mã vận đơn lịch sử"] || "";
  if (!raw) return [];
  let codes: unknown;
  try { codes = JSON.parse(raw); } catch { codes = null; }
  return (Array.isArray(codes) ? codes.map((c) => String(c ?? "")) : raw.split(/[;,|]/)).map((c) => cleanTrackingCode(c)).filter(Boolean);
}

/** Lỗi khi ô số lượng không phải số nguyên không âm (cả file bị từ chối, giống máy tính). */
export function mapSaleworkRows(rows: readonly SheetRow[], year: number): MapResult {
  const out: MapResult = { parcels: [], skipped: 0, failedDelivery: 0 };
  const keys: string[] = [];
  for (const r of rows.slice(0, 50)) for (const k of Object.keys(r)) if (!keys.includes(k)) keys.push(k);
  const normed = keys.map((k) => [k, keyOf(k)] as const);
  const find = (exact: string[], includes: string[] = [], excludes: string[] = []): string | null => {
    for (const e of exact) { const n = keyOf(e), hit = normed.find(([, v]) => v === n); if (hit) return hit[0]; }
    for (const p of includes) { const hit = normed.find(([, v]) => v.includes(p) && !excludes.some((x) => v.includes(x))); if (hit) return hit[0]; }
    return null;
  };

  const returnOrderIdK = find(["Return Order ID", "Mã yêu cầu trả hàng", "Return ID"], ["returnorderid", "returnid", "mayeucau"]);
  const returnTrackK = find(["Return Logistics Tracking ID", "Mã vận đơn trả hàng", "Return Tracking ID", "Return Tracking"], ["returnlogisticstrackingid", "mvdtrahang", "returntracking"]);
  const swReturnedK = returnTrackK ? null : find(["Ngày trả hàng thành công"]);
  const swReturnTrackK = returnTrackK ? null : find(["Mã trả hàng", "Mã vận đơn hoàn", "Mã vận đơn hoàn về"]);
  const kindK = find(["Loại đơn hoàn"], ["loaidonhoan"]);
  const returnTypeK = find(["Return Type", "Cancelation/Return Type", "Loại yêu cầu", "Loại hủy"], ["returntype", "cancelationreturntype", "canceltype", "loaiyeucau"]);
  const returnReasonK = find(["Return Reason", "Cancel Reason", "Lý do hoàn", "Lý do trả hàng", "Lý do hủy"], ["returnreason", "cancelreason", "lydohoan", "lydotrahang", "lydohuy"]);
  const returnStatusK = find(["Return Status", "Trạng thái hoàn"], ["returnstatus", "trangthaihoan"]);
  const returnSubK = find(["Return Sub Status", "Trạng thái chi tiết"], ["returnsubstatus"]);
  const requestedK = find(["Time Requested", "Thời gian khiếu nại", "Thời gian hoàn", "Thời gian yêu cầu"], ["timerequested", "thoigiankhieunai", "thoigianhoan", "ngayhoan", "ngayyeucau"]);
  const refundTimeK = find(["Refund Time", "Thời gian hoàn tiền"], ["refundtime", "thoigianhoantien"]);
  const unitReturnK = find(["Return unit price", "Đơn giá hoàn"], ["returnunitprice", "dongiahoan"]);
  const cancelledK = find(["Cancelled Time", "Thời gian hủy"], ["cancelledtime", "thoigianhuy"]);
  const orderSubK = find(["Order Substatus", "Trạng thái phụ"], ["ordersubstatus", "substatus"]);
  const returnQtyK = find(["Sku Quantity of return", "Return Quantity", "Số lượng hoàn"], ["skuquantityofreturn", "returnquantity", "soluonghoan"]);
  const shippedK = find(["Shipped Time", "Thời gian gửi"], ["shippedtime", "thoigiangui"]);
  const rtsK = find(["RTS Time", "Thời gian đóng"], ["rtstime", "thoigiandong"]);
  const trackK = returnTrackK ?? find(["Mã vận đơn", "Tracking ID", "Mã vận đơn trả hàng", "Mã vận đơn giao hàng", "Return Logistics Tracking ID"],
    ["mavandon", "trackingid", "trackingnumber", "tracking", "mvd", "sovandon", "mabuugui"]);
  const forwardK = find(["Tracking ID", "Mã vận đơn giao hàng", "Mã vận đơn"], ["forwardtracking", "mavandongiaohang"], ["return", "trahang"]);
  const orderedQtyK = find(["Quantity", "Số lượng"], ["orderedquantity"], ["return", "hoan"]);
  const orderIdK = find(["Order ID", "Mã đơn hàng", "ID đơn hàng"], ["orderid", "madonhang", "iddonhang", "madon"], ["masokhieunai", "makhieunai"]);
  const carrierK = find(["Shipping Provider Name", "Đơn vị vận chuyển", "Nhà vận chuyển"], ["shippingprovidername", "donvivanchuyen", "shippingprovider", "nhavanchuyen", "dvvc", "carrier"]);
  const productK = find(["Product Name", "Tên sản phẩm trên sàn", "Tên sản phẩm"], ["productname", "tensanphamtrensan", "tensanpham", "tensp"], ["masanpham", "id", "masku", "skuid"]);
  const varK = find(["Variation", "SKU Name", "Tên phân loại trên sàn", "Tên phân loại"], ["variation", "skuname", "tenphanloaitrensan", "tenphanloai", "phanloai", "tenbienthe"],
    ["maphanloai", "masanpham", "masku", "skuid"]);
  const sellerSkuK = find(["Seller SKU", "Mã sản phẩm Salework", "SKU phân loại"], ["sellersku", "masanphamsalework", "skuphanloai"]);
  const skuIdK = find(["SKU ID", "Sku ID", "Mã SKU"], ["skuid", "masku"]);
  const qtyK = find(["Return Quantity", "Quantity", "Số lượng", "Số lượng hoàn"], ["returnquantity", "quantity", "soluong", "qty"], ["tongsoluong"]);
  const totalK = find(["Order Amount", "Order Total", "Tổng giá trị"], ["orderamount", "ordertotal", "tonggiatri"]);
  const discountedK = find(["SKU Subtotal After Discount", "Tổng tiền hàng sau chiết khấu"], ["skusubtotalafterdiscount", "tongtienhangsauchietkhau"]);
  const originalK = find(["SKU Unit Original Price", "Giá sàn TMĐT", "Đơn giá"], ["skuunitoriginalprice", "giasantmdt"]);
  const subtotalK = find(["Tổng tiền hàng", "SKU Subtotal Before Discount"], ["tongtienhang"], ["sauchietkhau"]);
  const swPriceK = find(["Giá Salework"], ["giasalework"]);
  const revenueK = find(["Doanh thu ước tính"], ["doanhthuuoctinh"]);
  const createdK = find(["Ngày tạo đơn", "Created Time"], ["ngaytaodon", "createdtime"]);
  const present = (a: (string | null)[]) => a.filter((k): k is string => k !== null);
  const shipKs = present([shippedK, rtsK, requestedK, find(["Thời gian xử lý"], ["thoigianxuly"]), createdK]);
  const returnKs = present([requestedK, cancelledK, refundTimeK, find(["Thời gian đóng"], ["thoigiandong"]), find(["Ngày tạo đơn"], ["ngaytaodon"])]);
  const statusK = returnStatusK ?? find(["Return Status", "Trạng thái đơn hàng", "Order Status"], ["returnstatus", "trangthaidonhang", "orderstatus", "trangthai"]);
  const noteK = returnReasonK ?? find(["Return Reason", "Cancel Reason", "Lý do hủy", "Lý do"], ["returnreason", "cancelreason", "lydohuy", "lydo"]);
  const preOrderK = find(["Hàng đặt trước", "Pre-order", "Preorder", "Normal or Pre-order", "Loại đơn hàng"], ["hangdattruoc", "dattruoc", "preorder", "normalorpreorder", "loaidonhang"]);
  const isReturnFile = returnOrderIdK !== null || returnTrackK !== null;
  const perLine = (k: string | null) => keyOf(k ?? "").includes("skusubtotal");

  const groups = new Map<string, { p: MappedParcel; money: Map<string, number> }>();
  const zeroReturned = new Set<string>();
  let lastKey = "", lastSkipped = false, lastSource: string | undefined, started = false;

  for (const row of rows) {
    const get = (k: string | null) => (k === null ? "" : row[k] ?? "");
    const has = (k: string | null) => get(k).trim().length > 0;
    if (!started || row.__sourceFileId !== lastSource) { lastKey = ""; lastSkipped = false; lastSource = row.__sourceFileId; started = true; }

    let track = has(trackK) ? clean(get(trackK)) : "";
    if (!track) for (const [k, n] of normed) if (n.includes("mavandon") || n.includes("tracking")) { track = clean(get(k)); if (track) break; }
    let orderId = normalizeScientificOrderId(get(orderIdK));
    const returnId = normalizeScientificOrderId(get(returnOrderIdK));
    if (!orderId && returnId) orderId = returnId;
    const prod = get(productK).trim(), variation = get(varK).trim(), sellerSku = get(sellerSkuK).trim();

    let continuation = false;
    if (!track && !orderId && !returnId) {
      if (lastKey && !lastSkipped && groups.has(lastKey) && (prod || variation || sellerSku)) continuation = true;
      else continue;
    }

    const statusText = get(statusK).trim(), subText = get(returnSubK) ? get(returnSubK).trim() : get(orderSubK).trim();
    const reason = get(noteK).trim(), type = get(returnTypeK).trim();
    const hasRetQty = has(returnQtyK), retQty = hasRetQty ? parseQuantity(get(returnQtyK)) : 0;
    if (hasRetQty && retQty === 0) {
      const k = continuation ? lastKey : parcelKey(orderId, track, returnId);
      zeroReturned.add(k); lastKey = k; lastSkipped = false;
      const g = groups.get(k);
      if (g) g.p.isPartialReturn = true;
      continue;
    }
    const orderedQty = orderedQtyK ? parseQuantity(get(orderedQtyK)) : 0;
    const st = removeTones(statusText), sub = removeTones(subText), why = removeTones(reason), ty = removeTones(type);
    const cancelWord = /\bhuy\b|\bcancel(?:led|ed)?\b/;
    const cancelled = cancelWord.test(st) || cancelWord.test(sub) || ty.includes("cancel");
    const failed = why.includes("that bai") || why.includes("fail");
    const returnWord = /\b(?:hoan|tra|return(?:ed|ing)?|refund(?:ed|ing)?)\b/;
    const partialKind = removeTones(get(kindK)).includes("mot phan") && !st.includes("that thu");
    const isReturn = returnWord.test(st) || returnWord.test(sub) || retQty > 0 || returnId.length > 0 || has(returnTrackK) || partialKind;
    if (!continuation) {
      if (!(failed || cancelled || isReturn || st.includes("that thu"))) { out.skipped++; lastSkipped = true; continue; }
      lastSkipped = false;
    }
    const gk = continuation ? lastKey : parcelKey(orderId, track, returnId);
    lastKey = gk;

    let qty = 1;
    if (has(qtyK)) { const q = parseQuantity(get(qtyK)); if (q > 0) qty = q; }
    if (hasRetQty) qty = retQty;
    const po = removeTones(get(preOrderK)).trim();
    const preOrder = /dat truoc|preorder|pre-order/.test(po) || ["co", "yes", "true"].includes(po) ? "Hàng đặt trước" : "Đơn thường";
    const firstDate = (ks: string[]) => { for (const k of ks) { const d = get(k) ? extractDate(get(k), year) : ""; if (d) return d; } return ""; };
    let ship = firstDate(shipKs), ret = firstDate(returnKs);
    ret = ret || ship; ship = ship || ret;

    let note = reason ? REASONS[reason.toLowerCase()] ?? reason : type;
    let platformStatus: string, returnedAt = "";
    if (isReturnFile) platformStatus = returnStatus(statusText, subText);
    else if (swReturnTrackK) {
      returnedAt = get(swReturnedK).trim();
      platformStatus = returnedAt ? "Đã về" : has(swReturnTrackK) ? "Đang về" : "Chờ khách gửi hàng";
    } else platformStatus = reason || statusText + (subText ? " - " + subText : "");

    let orderType: string;
    if (failed) { orderType = "Giao không thành công"; out.failedDelivery++; }
    else if (isReturn) orderType = ty.includes("refund only") || ty.includes("chi hoan") ? "Chỉ hoàn tiền" : "Trả hàng/Hoàn tiền";
    else if (cancelled) orderType = "Đơn hủy";
    else if (st.includes("that thu")) { orderType = "THẤT THOÁT"; note = note ? `THẤT THOÁT | ${note}` : "THẤT THOÁT (Trạng thái Salework)"; }
    else orderType = "Đang chuyển hoàn / Vận chuyển";

    const pv = QLHH.parseProductAndVariation(prod, variation, sellerSku);
    const carrier = tiktokCarrier(track) || QLHH.detectCarrierByTrackingCode(track) || get(carrierK).trim() || (track ? "J&T Express" : "Chờ bưu cục tiếp nhận");
    const partial = (hasRetQty && orderedQty > retQty) || ty.includes("partial") || why.includes("mot phan") || partialKind || row.__partial === "1";   // THẤT THU + một phần: vẫn là THẤT THOÁT nhưng phải mang cờ một phần

    let g = groups.get(gk);
    if (!g) {
      g = { money: new Map(), p: {
        shipDate: ship, returnDate: ret, recvDate: "", platform: "TikTok Shop", orderType, isPartialReturn: partial, platformStatus, returnedAt, preOrder,
        orderId, returnOrderId: returnId, forwardTrack: "", returnTrack: "", trackingCodes: [], track, altTrack: "", carrier, price: 0, priceHasValue: false,
        priceNeedsReview: null, importSelectedPriceMode: "tong_gia_tri", status: "Chưa về", note, items: [], deadline: "", importPriceBasis: "", rawDetails: null,
      } };
      groups.set(gk, g);
    }
    const p = g.p, money = g.money;
    const rt = clean(get(returnTrackK ?? swReturnTrackK)), fw = clean(get(forwardK));
    p.returnTrack ||= rt; p.forwardTrack ||= fw;
    p.trackingCodes = uniq([p.track, p.forwardTrack, p.returnTrack, ...p.trackingCodes, track, fw, rt, ...trackingColumn(row)].map((c) => cleanTrackingCode(c)));
    const collect = (slot: string, k: string | null, value: number, sum: boolean) => {
      if (!has(k)) return;
      if (sum) money.set(slot, (money.get(slot) ?? 0) + value);
      else if (!money.has(slot)) money.set(slot, value);
    };
    collect("unitReturn", unitReturnK, parseMoney(get(unitReturnK)) * qty, true);
    collect("total", totalK, parseMoney(get(totalK)), false);
    collect("discounted", discountedK, parseMoney(get(discountedK)), perLine(discountedK));
    collect("originalUnit", originalK, parseMoney(get(originalK)) * qty, true);
    collect("subtotal", subtotalK, parseMoney(get(subtotalK)), perLine(subtotalK));
    collect("saleworkUnit", swPriceK, parseMoney(get(swPriceK)) * qty, true);
    collect("revenue", revenueK, parseMoney(get(revenueK)), false);
    if (partial) p.isPartialReturn = true;
    if (preOrder === "Hàng đặt trước") p.preOrder = preOrder;
    p.track ||= track; p.orderId ||= orderId; p.returnOrderId ||= returnId; p.shipDate ||= ship; p.returnDate ||= ret;
    p.platformStatus ||= platformStatus; p.returnedAt ||= returnedAt; p.note ||= note;
    if (p.carrier === "Chờ bưu cục tiếp nhận") p.carrier = carrier;
    if (pv.product || pv.color || pv.size)
      p.items.push({ product: pv.product, color: pv.color, size: pv.size, qty, returnedQty: p.returnOrderId || p.returnTrack ? qty : 0,
        sellerSku: sellerSku || null, skuId: has(skuIdK) ? get(skuIdK).trim() : null });
  }

  for (const { p, money } of groups.values()) {
    if (zeroReturned.has(parcelKey(p.orderId, p.returnTrack || p.track || p.forwardTrack, p.returnOrderId))) p.isPartialReturn = true;
    p.priceHasValue = money.size > 0;
    p.price = money.get("unitReturn") ?? money.get("discounted") ?? money.get("total") ?? money.get("originalUnit") ?? money.get("subtotal") ?? 0;
    if (p.priceHasValue) p.priceNeedsReview = false;
    if (p.items.length === 0) p.items.push({ product: "", color: "", size: "", qty: 1, returnedQty: 0, sellerSku: null, skuId: null });
    out.parcels.push(p);
  }
  return out;
}
