import { normalize } from "../../core/src/tracking";
import { cleanTrackingCode } from "../../core/src/matching";

/** Danh sách trắng (cloud/API.md mục 1): khóa nào ngoài danh sách đều bị TỪ CHỐI (mặc định cấm dữ liệu cá nhân/dữ liệu thô). */
export const PARCEL_KEYS = new Set([
  "id", "orderId", "returnOrderId", "track", "returnTrack", "altTrack", "forwardTrack", "trackingCodes", "scanAliases",
  "platform", "orderType", "platformStatus", "preOrder", "status", "carrier",
  "shipDate", "returnDate", "recvDate", "returnedAt", "deadline", "price", "note", "userNote",
  "importWeek", "importedAt", "isWatchlist", "watchlistReason", "isPartialReturn", "photoId", "items", "extra",
  "isArchived", "archivedAt", "isDeleted", "deletedAt", "deletedFrom",
  // khiếu nại (26/11/2026): CHỈ có khi đơn đang/đã khiếu nại (đơn thường không có khóa -> băm cũ không đổi)
  "complaintStatus", "complaintAt", "complaintNote", "complaintDoneAt",
  // do máy chủ/nguồn thêm, bỏ qua khi lưu
  "rev", "updatedAt", "hash",
]);
export const RETURN_KEYS = ["rtAccepted", "rtShipped", "rtRefunded", "claimFrom", "claimTo", "claimWhy"] as const;
export const EXTRA_KEYS = new Set<string>([
  "returnReason", "returnStatus", "returnShippingStatus", "returnSuccessTime", "cancelType",
  "forwardCarrier", "returnCarrier", "priceNeedsReview", "priceHasValue",
  // xóa vĩnh viễn từ mục Đã xóa (28/11/2026): giờ xóa; kiện không còn hiện ở đâu, mã không còn khớp
  "purged",
  // hàng bẩn / rách (08/12/2026): người dùng đánh dấu cả đơn, nhập lại không bao giờ xóa
  "defect", "defectAt",
  // người quét đóng gói + giờ quét, lấy từ Salework (chủ dự án yêu cầu 30/12/2026); chỉ cloud ghi, nhập lại không xóa
  "packedBy", "packedAt",
  // TikTok đã hoàn tiền cho khách mà kho chưa nhận (chủ dự án duyệt 31/12/2026): giờ hoàn tiền; chỉ cloud ghi, nhập lại không xóa
  "refundedAt",
  // đường đi của kiện TikTok khách trả (chủ dự án duyệt 01/01/2027): lúc chấp nhận, lúc khách gửi, lúc hoàn tiền, khiếu nại được từ / tới, vì sao; chỉ cloud ghi
  ...RETURN_KEYS,
]);
const ITEM_KEYS = new Set(["product", "color", "size", "qty", "returnedQty", "sku", "skuId"]);

export interface Item { product: string; color: string; size: string; qty: number; returnedQty: number; sku?: string; skuId?: string }

export interface Parcel {
  id: string; orderId: string; returnOrderId: string; track: string; returnTrack: string; altTrack: string; forwardTrack: string;
  trackingCodes: string[]; scanAliases: string[];
  platform: string; orderType: string; platformStatus: string; preOrder: string; status: string; carrier: string;
  shipDate: string; returnDate: string; recvDate: string; returnedAt: string; deadline: string;
  price: number; note: string; userNote: string; importWeek: string; importedAt: string;
  isWatchlist: boolean; watchlistReason: string; isPartialReturn: boolean; photoId: string;
  items: Item[]; extra: Record<string, string | number | boolean>;
  isArchived: boolean; archivedAt: string; isDeleted: boolean; deletedAt: string; deletedFrom: string;
  complaintStatus?: string; complaintAt?: string; complaintNote?: string;
  /** Lúc khiếu nại xong (Thành công / Thất bại); đơn khiếu nại Thành công tự lưu trữ sau 30 ngày kể từ đây (27/11/2026). */
  complaintDoneAt?: string;
}

/** Trạng thái khiếu nại hợp lệ ("" = bỏ khiếu nại). */
export const COMPLAINT_STATUS = new Set(["Đang xử lý", "Thành công", "Thất bại"]);

/** Chép các trường khiếu nại (nếu có) từ `from` sang `to`; không có thì xóa khỏi `to`. */
export function copyComplaint(from: Parcel | null | undefined, to: Parcel): void {
  for (const k of ["complaintStatus", "complaintAt", "complaintNote", "complaintDoneAt"] as const) {
    const v = from?.[k];
    if (v) to[k] = v; else delete to[k];
  }
  // hàng bẩn / rách (08/12/2026): người dùng đánh dấu, nhập lại không bao giờ đổi/xóa
  for (const k of ["defect", "defectAt", "packedBy", "packedAt", "refundedAt", ...RETURN_KEYS]) {
    const v = from?.extra?.[k];
    if (v) to.extra = { ...to.extra, [k]: v };
    else if (to.extra && k in to.extra) { const e = { ...to.extra }; delete e[k]; to.extra = e; }
  }
}

/** Hàng có vấn đề khi mở kiện: bẩn / rách (08/12/2026), sai hàng / thiếu hàng / túi rỗng (27/12/2026). */
export const DEFECTS = new Set(["Sai hàng", "Thiếu hàng", "Rách", "Bẩn", "Túi rỗng"]);

export interface Validation { ok: true; parcel: Parcel }
export interface Invalid { ok: false; reason: string }

const str = (v: unknown): string => (typeof v === "string" ? v : v === undefined || v === null ? "" : String(v));
const strArr = (v: unknown): string[] => (Array.isArray(v) ? v.map(str) : []);

/** Kiểm tra + chuẩn hóa một kiện đến từ máy khách/nguồn nhập. */
export function parseParcel(raw: unknown): Validation | Invalid {
  if (typeof raw !== "object" || raw === null || Array.isArray(raw)) return { ok: false, reason: "không phải đối tượng" };
  const o = raw as Record<string, unknown>;
  for (const k of Object.keys(o)) if (!PARCEL_KEYS.has(k)) return { ok: false, reason: `khóa không được phép: ${k}` };
  const id = str(o.id).trim();
  if (id.length === 0 || id.length > 200) return { ok: false, reason: "thiếu id" };

  const extraIn = (typeof o.extra === "object" && o.extra !== null && !Array.isArray(o.extra) ? o.extra : {}) as Record<string, unknown>;
  const extra: Record<string, string | number | boolean> = {};
  for (const k of Object.keys(extraIn)) {
    if (!EXTRA_KEYS.has(k)) return { ok: false, reason: `extra.${k} không được phép` };
    const v = extraIn[k];
    if (typeof v === "string" || typeof v === "number" || typeof v === "boolean") extra[k] = v;
  }

  const items: Item[] = [];
  if (Array.isArray(o.items)) {
    for (const it of o.items) {
      if (typeof it !== "object" || it === null) return { ok: false, reason: "sản phẩm không hợp lệ" };
      const r = it as Record<string, unknown>;
      for (const k of Object.keys(r)) if (!ITEM_KEYS.has(k)) return { ok: false, reason: `items.${k} không được phép` };
      const item: Item = { product: str(r.product), color: str(r.color), size: str(r.size), qty: Number(r.qty) || 0, returnedQty: Number(r.returnedQty) || 0 };
      if (r.sku !== undefined && r.sku !== null) item.sku = str(r.sku);
      if (r.skuId !== undefined && r.skuId !== null) item.skuId = str(r.skuId);
      items.push(item);
    }
  }
  if (items.length > 200) return { ok: false, reason: "quá nhiều sản phẩm" };

  const p: Parcel = {
    id, orderId: str(o.orderId), returnOrderId: str(o.returnOrderId), track: str(o.track), returnTrack: str(o.returnTrack),
    altTrack: str(o.altTrack), forwardTrack: str(o.forwardTrack), trackingCodes: strArr(o.trackingCodes), scanAliases: strArr(o.scanAliases),
    platform: str(o.platform), orderType: str(o.orderType), platformStatus: str(o.platformStatus), preOrder: str(o.preOrder),
    status: str(o.status), carrier: str(o.carrier),
    shipDate: str(o.shipDate), returnDate: str(o.returnDate), recvDate: str(o.recvDate), returnedAt: str(o.returnedAt), deadline: str(o.deadline),
    price: Number(o.price) || 0, note: str(o.note), userNote: str(o.userNote), importWeek: str(o.importWeek), importedAt: str(o.importedAt),
    isWatchlist: o.isWatchlist === true, watchlistReason: str(o.watchlistReason), isPartialReturn: o.isPartialReturn === true,
    photoId: str(o.photoId), items, extra,
    isArchived: o.isArchived === true, archivedAt: str(o.archivedAt), isDeleted: o.isDeleted === true, deletedAt: str(o.deletedAt), deletedFrom: str(o.deletedFrom),
  };
  if (str(o.complaintStatus)) {
    if (!COMPLAINT_STATUS.has(str(o.complaintStatus))) return { ok: false, reason: "trạng thái khiếu nại không hợp lệ" };
    p.complaintStatus = str(o.complaintStatus);
    if (str(o.complaintAt)) p.complaintAt = str(o.complaintAt);
    if (str(o.complaintNote)) p.complaintNote = str(o.complaintNote);
    if (str(o.complaintDoneAt)) p.complaintDoneAt = str(o.complaintDoneAt);
  }
  return { ok: true, parcel: p };
}

/** Chuỗi JSON ổn định (khóa theo thứ tự cố định) để tính băm. */
export function canonical(p: Parcel): string {
  return JSON.stringify(p, Object.keys(p).sort());
}

export async function sha256Hex(text: string): Promise<string> {
  const buf = await crypto.subtle.digest("SHA-256", new TextEncoder().encode(text));
  return [...new Uint8Array(buf)].map((b) => b.toString(16).padStart(2, "0")).join("");
}

/** Mã dùng để tra nhanh khi quét: "own" (mã riêng của kiện) và "weak" (mã giao đi/mã đơn/mã yêu cầu hoàn). */
export function codesOf(p: Parcel): { code: string; kind: "own" | "weak" }[] {
  const out = new Map<string, "own" | "weak">();
  const own = [p.track, p.returnTrack, p.altTrack, ...p.trackingCodes, ...p.scanAliases].map(normalize).filter((c) => c.length > 0);
  for (const c of own) out.set(c, "own");
  // bản "làm sạch" (tách mã từ link...) để nhập Sheet tìm được ứng viên như bộ so khớp nhập dùng
  for (const c of [p.track, p.returnTrack, p.altTrack, p.forwardTrack, ...p.trackingCodes].map((x) => cleanTrackingCode(x)).filter((c) => c.length > 0))
    if (!out.has(c)) out.set(`${c}\u0000clean`, "weak");
  for (const c of [p.forwardTrack, p.orderId, p.returnOrderId].map(normalize).filter((c) => c.length > 0)) {
    // cùng một mã vừa là mã riêng vừa là mã yếu của chính kiện: giữ cả hai dòng tra
    out.set(`${c}\u0000weak`, "weak");
  }
  return [...out.entries()].map(([k, kind]) => ({ code: kind === "weak" ? k.split("\u0000")[0] as string : k, kind }));
}
