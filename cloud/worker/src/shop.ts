import { fromWorkersAi, toWorkersAi, workersAiErrorStatus } from "./workersai";
import { buildNewParcel, isOffPlatform, offPlatformCode, ownCodes, parseNewOrder } from "./neworder";
import { answerText, buildStats, digestMessages, isPending, parseVnDate, ruleText } from "./digest";
import { DEFAULT_AI_CONFIG, parseAiConfig, type AiConfig } from "./aiconfig";
import { checkSaleworkOrders, fetchCancelledPacked, fetchShopeeCancelled, fetchRequestsFor, fetchShopeeDelivered, fetchTiktokRequests, fetchWaitingReturns, isPartialOrder, returnProgress, SaleworkError, unitsOf, type CancelledOrder, type SaleworkResult, type TiktokRequest } from "./salework";
import { isLiveRequest, returnedQty } from "./returnedqty";
import { inheritOrderCells, mapCancelledPacked, mapSaleworkRows, toSheetRows, vnMinute } from "./saleworkmap";
import { DurableObject } from "cloudflare:workers";
import { decide, ReceiveStatus } from "../../core/src/scan";
import { resolve } from "../../core/src/tracking";
import { Db, SCHEMA, type Row } from "./db";
import { StockError, StockLedger } from "./stock";
import { canonical, codesOf, COMPLAINT_STATUS, copyComplaint, DEFECTS, parseParcel, RETURN_KEYS, sha256Hex, type Parcel } from "./parcel";
import { returnWatchEligible } from "./returnwatch";
import { applyImport, dedupeItems as mergeDuplicateItems, isShopeeFulfilled, type MOrder, type OtherEntry } from "../../core/src/merge";
import { lookupKeys, orderToParcel, parcelToOrder, parseIncoming, vnToday } from "./sheetimport";
import { applySupersede, mergeWarehouse } from "./supersede";
import type { NewRowKind } from "../../core/src/merge";
import type { Env } from "./index";

const DAY_MS = 86_400_000;
const LIMITS = { requests: 100_000, rowsWritten: 100_000, rowsRead: 5_000_000 };
/** Tự đổi theo nội dung SCHEMA (khỏi quên tăng số khi thêm bảng). Đổi thêm phần chữ khi chỉ sửa migrate(). */
const SCHEMA_VERSION = "2026-12-27." + [...SCHEMA].reduce((h, c) => Math.imul(h ^ c.charCodeAt(0), 16777619) >>> 0, 2166136261).toString(36);

export const QUOTA_LOCKED = "Cloud tạm khóa tới 07:00 sáng (giờ Việt Nam): đã hết lượt đọc hoặc ghi trong ngày của gói miễn phí. Dữ liệu không mất.";
/** Lỗi Cloudflare khi hết lượt ghi HOẶC lượt đọc Durable Object (gói miễn phí). */
export function isWriteQuotaError(e: unknown): boolean {
  return /Exceeded allowed rows (written|read)/i.test(String((e as { message?: unknown })?.message ?? e));
}
const VALID_STATUS = new Set<string>(Object.values(ReceiveStatus));
const EDITABLE_CELLS = new Set(["complaintStatus", "complaintNote", "platformStatus", "carrier", "shipDate", "returnDate", "recvDate", "returnedAt", "deadline", "orderType", "price", "note", "userNote", "watchlistReason"]);
const PHOTO_ID = /^[A-Za-z0-9_-]{6,80}$/;
const MAX_PHOTO_BYTES = 1_000_000;
// VIDEO KHIẾU NẠI (29/12/2026): mã bắt đầu "kn-video-"; nặng gấp hàng chục lần ảnh nên chỉ giữ 60 ngày (kho miễn phí 10 GB), ảnh khiếu nại vẫn giữ mãi.
const PACKED_DAYS = 14;   // đơn hủy đã đóng gói: tìm trong ngần ấy ngày
const VIDEO_PREFIX = "kn-video-";
const MAX_VIDEO_BYTES = 40_000_000;
const VIDEO_RETENTION_DAYS = 60;
// GỬI TỆP THEO PHẦN (31/12/2026): nhà mạng giới hạn khoảng 110 KB/giây cho MỖI kết nối tới workers.dev, nên máy khách cắt tệp gửi nhiều kết nối cùng lúc.
// Phần tạm nằm ở R2 "u/<thiết bị>/<mã ảnh>/<số>", ghép xong thì xóa; phần bỏ dở quá 1 ngày do cleanup() dọn.
const PHOTO_TOO_BIG = "Ảnh quá lớn (tối đa 1 MB sau khi thu nhỏ).";
const VIDEO_TOO_BIG = `Video quá nặng (tối đa ${MAX_VIDEO_BYTES / 1_000_000} MB). Quay ngắn hơn hoặc cắt bớt.`;
const MAX_PART_BYTES = 1_000_000;
const MAX_PARTS = 200;
/** Tên việc trong sổ lượt đọc: đường gọi đã bỏ mã đơn, mã ảnh (không ghi mã nào ra sổ). */
const usageLabel = (method: string, path: string): string =>
  method + " " + path.replace(/^\/(parcels|photos|devices)\/[^/]+/, "/$1/*").replace(/\/parts\/.*/, "/parts").replace(/^\/ai\/.*/, "/ai").slice(0, 40);
const partKey = (deviceId: string, photoId: string, n: number) => `u/${deviceId}/${photoId}/${n}`;
// ảnh gửi sau lượt quét: điện thoại giữ ảnh trong hàng chờ khi mất mạng rồi gửi lại (chủ dự án 26/11/2026) -> cho 3 ngày;
// vẫn chỉ nhận ảnh của kiện mà CHÍNH thiết bị đó đã quét xác nhận đúng một kiện.
const SCAN_PHOTO_WINDOW_MS = 3 * 86_400_000;

class ApiError extends Error {
  constructor(readonly status: number, readonly code: string, message: string) { super(message); }
}
const fail = (status: number, code: string, message: string): never => { throw new ApiError(status, code, message); };

const ITEMS_BATCH = 25;   // mỗi lượt gọi chỉ được ra ngoài 50 lần, đăng nhập đã tốn khoảng 10
const REFUND_DONE = "TRẢ HÀNG HOÀN TIỀN THÀNH CÔNG";
/** Hoàn tiền quá ngần ấy ngày mà kho chưa quét mới tính là nghi thất lạc. */
/**
 * Các khoảng [từ, tới] ngày trước, tính theo lúc khách YÊU CẦU hoàn, mỗi tối đọc lần lượt, cách nhau 1 phút (mỗi lượt đọc tối đa 2.000 yêu cầu).
 * Yêu cầu mới hơn 10 ngày thì chưa thể hoàn tiền quá 10 ngày. 01/01/2027: đọc 24 ngày gần nhất chỉ bắt được 3 trên 24 kiện của tháng 12.
 */
const REFUND_WINDOWS: readonly (readonly [number, number])[] = [[28, 10], [44, 29], [59, 45]];
/** Đường đi của kiện khách trả: mỗi lượt đọc yêu cầu 14 ngày gần nhất; lượt tối đọc thêm khoảng trước đó (khách có 10 ngày để gửi + sàn đợi 14 ngày). */
const TRACK_WINDOWS: readonly (readonly [number, number])[] = [[14, 0], [28, 15]];
const REQUEST_ACCEPTED = "CHẤP NHẬN HOÀN", REQUEST_CANCELLED = "HUỶ YÊU CẦU HOÀN";
const REFUND_GRACE_DAYS = 10;   // 01/01/2027: 2.947 kiện thật, quá 7 ngày mới nhận có 87 kiện, quá 10 ngày chỉ có 3
const SHOPEE_DAYS = 60, SALEWORK_TRIES = 3, SALEWORK_RETRY_MS = 5 * 60_000;
interface SaleworkOutcome { ok: boolean; step?: string; message?: string; retry?: boolean | number; [k: string]: unknown }
interface SaleworkState { at?: number; loginFails?: number; retry?: number; ok?: boolean; step?: string; message?: string; [k: string]: unknown }
/** Ném ra để hoàn lại toàn bộ thay đổi của một lượt chạy khô. */
class DryRun extends Error {}

interface Device { deviceId: string; name: string; kind: string; role: string }

/** Giờ Việt Nam (UTC+7) theo định dạng app cũ: dd/MM/yyyy HH:mm:ss */
export function vnTime(ms: number): string {
  const d = new Date(ms + 7 * 3_600_000);
  const p = (n: number) => String(n).padStart(2, "0");
  return `${p(d.getUTCDate())}/${p(d.getUTCMonth() + 1)}/${d.getUTCFullYear()} ${p(d.getUTCHours())}:${p(d.getUTCMinutes())}:${p(d.getUTCSeconds())}`;
}

const json = (data: unknown, status = 200): Response => Response.json(data, { status });
const errorResponse = (e: ApiError): Response => json({ error: { code: e.code, message: e.message } }, e.status);

function b64url(bytes: Uint8Array): string {
  let s = "";
  for (const b of bytes) s += String.fromCharCode(b);
  return btoa(s).replace(/\+/g, "-").replace(/\//g, "_").replace(/=+$/, "");
}

function timingSafeEqual(a: string, b: string): boolean {
  const ea = new TextEncoder().encode(a), eb = new TextEncoder().encode(b);
  if (ea.length !== eb.length) return false;
  let r = 0;
  for (let i = 0; i < ea.length; i++) r |= (ea[i] as number) ^ (eb[i] as number);
  return r === 0;
}

export class ShopDO extends DurableObject<Env> {
  private db: Db;
  private pendingReq = 0;
  /** Ngày (UTC) Cloudflare đã chặn ghi vì hết lượt gói miễn phí: cả ngày đó coi như "stop". */
  private hardStopDay = "";
  private schemaReady = false;
  private lastFlush = Date.now();
  private flushedWritten = 0;
  private flushedRead = 0;
  private readonly usage = new Map<string, [number, number, number]>();   // việc -> [số lần, lượt đọc, lượt ghi], chờ ghi xuống
  private talliedRead = 0;
  private talliedWritten = 0;

  constructor(ctx: DurableObjectState, env: Env) {
    super(ctx, env);
    this.db = new Db(ctx.storage.sql);
    ctx.blockConcurrencyWhile(async () => this.ensureSchema());
    // Ping/pong tự động, không đánh thức Durable Object (tiết kiệm yêu cầu).
    ctx.setWebSocketAutoResponse(new WebSocketRequestResponsePair('{"t":"ping"}', '{"t":"pong"}'));
  }

  /** Tạo / nâng cấp bảng. Bị khóa hạn mức thì để sang ngày mới thử lại (gọi ở mỗi yêu cầu cho tới khi xong). */
  private ensureSchema(): void {
      if (this.schemaReady || this.hardStopDay === this.dayKey()) return;
      // Chỉ chạy lệnh tạo bảng khi phiên bản lược đồ đổi: CREATE ... IF NOT EXISTS vẫn bị Cloudflare tính là GHI, nên khi hết lượt ghi
      // trong ngày mà chạy mỗi lần khởi động thì MỌI yêu cầu (kể cả đọc) đều lỗi. Lỗi ở đây không được làm sập cả Durable Object.
      try {
        if (this.schemaVersion() !== SCHEMA_VERSION) this.migrate();
        this.schemaReady = true;
      } catch (e) {
        if (isWriteQuotaError(e)) this.hardStopDay = this.dayKey();
        else console.error("khởi tạo lược đồ lỗi", e);
      }
  }

  private schemaVersion(): string {
    try { return String(this.db.first<Row>("SELECT v FROM meta WHERE k = 'schema'")?.v ?? ""); } catch { return ""; }
  }

  private migrate(): void {
      this.db.exec(SCHEMA);
      this.db.run("INSERT OR IGNORE INTO meta(k, v) VALUES ('rev', '0')");
      // cột "auto": 1 = dấu cloud TỰ thêm lúc nhập (dữ liệu cũ được phép thay giờ gốc vào), 0 = dấu gốc/đã có người đụng
      if (!this.db.all<Row>("PRAGMA table_info(return_watch)").some((c) => c.name === "auto"))
      {
        this.db.exec("ALTER TABLE return_watch ADD COLUMN auto INTEGER NOT NULL DEFAULT 0");
        // một lần lúc nâng cấp: dấu chưa ai bỏ/khôi phục coi như tự thêm (gửi lại dữ liệu cũ cùng giá trị thì không đổi gì)
        this.db.exec("UPDATE return_watch SET auto = 1 WHERE parcel_id NOT IN (SELECT parcel_id FROM audit_log WHERE action IN ('rwRemove','rwRestore'))");
      }
      // cột "keep": 1 = ảnh dữ liệu cũ chuyển từ máy tính, giữ vĩnh viễn (chủ dự án 26/11/2026); ảnh điện thoại chụp vẫn 90 ngày
      if (!this.db.all<Row>("PRAGMA table_info(photos)").some((c) => c.name === "keep")) {
        this.db.exec("ALTER TABLE photos ADD COLUMN keep INTEGER NOT NULL DEFAULT 0");
        // một lần lúc nâng cấp: ảnh do MÁY TÍNH tải lên (chỉ có thể là ảnh cũ chuyển sang) -> giữ
        this.db.exec("UPDATE photos SET keep = 1 WHERE device_id IN (SELECT device_id FROM devices WHERE kind = 'pc')");
      }
      this.db.run("INSERT OR REPLACE INTO meta(k, v) VALUES ('schema', ?)", SCHEMA_VERSION);
  }

  // ===================================================== điểm vào
  async fetch(req: Request): Promise<Response> {
    const url = new URL(req.url);
    const path = url.pathname.replace(/^\/v1/, "") || "/";
    try {
      await this.prime(req, url);
      this.ensureSchema();
      const res = await this.route(req, url, path);
      this.tally(usageLabel(req.method, path));
      this.countRequest();
      return res;
    } catch (e) {
      this.tally(usageLabel(req.method, path));
      this.countRequest();
      if (e instanceof ApiError) return errorResponse(e);
      if (isWriteQuotaError(e)) {
        // Cloudflare hết lượt ghi gói miễn phí trong ngày: chặn MỌI truy vấn (kể cả SELECT) tới 00:00 UTC. Báo 429 để máy khách dừng và thử lại sau.
        this.hardStopDay = this.dayKey();
        console.warn("chặn ghi", path, (e as Error)?.stack);
        return errorResponse(new ApiError(429, "quota_exceeded", QUOTA_LOCKED));
      }
      console.error("lỗi không mong đợi", e);
      return json({ error: { code: "internal", message: "Lỗi máy chủ, thử lại sau." } }, 500);
    }
  }

  private async route(req: Request, url: URL, path: string): Promise<Response> {
    const m = req.method;
    // ---- không cần token
    if (m === "POST" && path === "/pair/bootstrap") return this.pairBootstrap(await this.body(req));
    if (m === "POST" && path === "/pair/complete") return this.pairComplete(await this.body(req));
    if (m === "POST" && path === "/pair/join") return this.pairJoin(await this.body(req));
    if (path === "/import" || path === "/import/state" || path === "/import/sheet" || path === "/import/fill" || path === "/import/issues") {
      const dev = this.authImport(req);
      if (m === "POST" && path === "/import") return this.importParcels(await this.body(req), dev);
      if (m === "GET" && path === "/import/state") return this.importState(url.searchParams.get("source") ?? "");
      if (m === "POST" && path === "/import/sheet") return this.importSheet(await this.body(req));
      if (m === "POST" && path === "/import/fill") return this.importFill(await this.body(req), dev);
      if (m === "GET" && path === "/import/issues") return this.importIssues();
    }
    // đơn bán để trừ kho: script Sheet (khóa nhập) hoặc thiết bị đã ghép
    if (m === "POST" && path === "/stock/sales") { this.authImport(req); return this.stockWrite(await this.body(req), (ledger, body) => ledger.sales(body, Date.now())); }
    if (m === "GET" && path === "/ws") return this.upgradeWs(req, url);

    // ---- cần token thiết bị
    const dev = this.authDevice(req);
    if (m === "GET" && path === "/me") return json({ deviceId: dev.deviceId, deviceName: dev.name, role: dev.role });
    if (m === "POST" && path === "/pair/start") return this.pairStart(dev);
    if (m === "GET" && path === "/devices") return this.listDevices(dev);
    if (m === "POST" && path === "/devices/me/token") return this.rotateToken(dev, await this.body(req));
    if (m === "DELETE" && path.startsWith("/devices/")) return this.revokeDevice(dev, decodeURIComponent(path.slice("/devices/".length)));
    if (m === "GET" && path === "/sync") return this.sync(url);
    if (m === "GET" && path === "/stock") return json(new StockLedger(this.db).snapshot());
    if (m === "GET" && path === "/stock/skus") return json(new StockLedger(this.db).skus());
    if (m === "GET" && path === "/stock/decisions") return json(this.ctx.storage.transactionSync(() => new StockLedger(this.db).decisions(Number(url.searchParams.get("since")) || 0, Number(url.searchParams.get("docs")) || 0)));
    if (m === "GET" && path === "/stock/shelved") return json(new StockLedger(this.db).shelved());
    if (m === "GET" && path === "/stock/return") {
      try { return json(new StockLedger(this.db).returnOf(url.searchParams.get("parcelId") ?? "")); }
      catch (e) { if (e instanceof StockError) return fail(422, "invalid", e.message); throw e; }
    }
    if (m === "PUT" && path === "/stock/catalog") { this.requireOwner(dev); return this.stockWrite(await this.body(req), (ledger, body) => ledger.setCatalog(body, Date.now())); }
    if (m === "POST" && path === "/stock/ops") return this.stockOps(await this.body(req), dev);
    if (m === "POST" && path === "/ops") return this.ops(await this.body(req), dev);
    if (m === "GET" && path === "/quota") return json(this.quotaSnapshot(true));
    if (m === "GET" && path === "/import/log") return this.importLog();
    if (m === "POST" && path === "/import/mapped") return this.importMapped(await this.body(req), dev);
    if (m === "GET" && path === "/ai/digests") return this.listDigests(url);
    if (m === "POST" && path === "/admin/ai-digest") { this.requireOwner(dev); return json(await this.runDigest()); }
    if (m === "GET" && path === "/salework") return json({ ...this.saleworkState(), shopee: JSON.parse(this.meta("salework_shopee") ?? "null"), packed: JSON.parse(this.meta("salework_packed") ?? "null"), cancelled: JSON.parse(this.meta("salework_cancelled") ?? "null"), items: JSON.parse(this.meta("salework_items") ?? "null"), refunded: JSON.parse(this.meta("salework_refunded") ?? "null"), track: JSON.parse(this.meta("salework_track") ?? "null") });
    if (m === "POST" && path === "/admin/salework") { this.requireOwner(dev); return this.saleworkManual(await this.body(req)); }
    if (m === "POST" && path === "/admin/purge-fresh-sheet") return this.purgeFreshSheet(await this.body(req), dev);
    if (m === "POST" && path === "/admin/legacy-received") { this.requireOwner(dev); return this.restoreLegacyReceived(await this.body(req), dev.deviceId); }
    if (m === "POST" && path === "/admin/return-cancelled") { this.requireOwner(dev); const b = await this.body(req); return this.closeCancelledReturns(b.run === true, Math.max(0, Number(b.olderDays ?? 30) || 0), dev.deviceId); }
    if (m === "POST" && path === "/admin/dedupe-codeless") return this.dedupeCodeless(await this.body(req), dev);
    if (m === "POST" && path === "/admin/fix-tiktok-platform") return this.fixTiktokPlatform(await this.body(req), dev);
    if (m === "GET" && path === "/ai/status") return this.aiStatus();
    if (m === "PUT" && path === "/admin/ai-config") { this.requireOwner(dev); return this.putAiConfig(await this.body(req)); }
    if (path.startsWith("/admin/transfer/")) { this.requireOwner(dev); return this.transfer(req, url, path.slice("/admin/transfer/".length)); }
    const ai = /^\/ai\/(xkiro|groq|gemini|nvidia|cloudflare)\/chat\/completions$/.exec(path);
    if (m === "POST" && ai) return this.aiProxy(req, ai[1] as AiProvider);
    const part = /^\/photos\/([^/]+)\/parts\/(\d{1,3})$/.exec(path);
    if (m === "PUT" && part) return this.putPart(req, decodeURIComponent(part[1] as string), Number(part[2]), dev);
    if (m === "PUT" && path.startsWith("/photos/")) return this.putPhoto(req, url, decodeURIComponent(path.slice("/photos/".length)), dev);
    if (m === "GET" && path.startsWith("/photos/")) return this.getPhoto(url, decodeURIComponent(path.slice("/photos/".length)));
    const pp = /^\/parcels\/([^/]+)\/photos$/.exec(path);
    if (m === "GET" && pp) return this.parcelPhotos(decodeURIComponent(pp[1] as string), url.searchParams.get("video") === "1");
    const ph = /^\/parcels\/([^/]+)\/history$/.exec(path);
    if (m === "GET" && ph) return this.parcelHistory(decodeURIComponent(ph[1] as string));
    return fail(404, "not_found", "Không có đường dẫn này.");
  }

  /** Một thay đổi sổ kho: trọn vẹn hoặc không gì cả. */
  private stockWrite(body: Record<string, unknown>, work: (ledger: StockLedger, body: Record<string, unknown>) => unknown): Response {
    try { return json(this.ctx.storage.transactionSync(() => work(new StockLedger(this.db), body))); }
    catch (e) { if (e instanceof StockError) return fail(422, "invalid", e.message); throw e; }
  }

  /** Thao tác kho từ điện thoại / máy tính. Gửi lại cùng opId trả đúng kết quả cũ, không làm lần hai; thao tác bị từ chối không ghi gì. */
  /** Chọn mã cho món chưa nhận ra: nếu món chỉ có tên cụt (chưa có màu lẫn size, vd. file Viettel Post "Ve", "Dh") thì ghi luôn tên + màu + size của mã vào đơn. Món đã đủ thông tin thì giữ nguyên. */
  private fillItemFromSku(op: Record<string, unknown>, dev: Device, ledger: StockLedger): void {
    const sub = typeof op.sub === "string" ? op.sub : "";
    const sku = this.db.first<Row>("SELECT main, color, size, name FROM stock_skus WHERE sub = ?", sub);
    if (!sku || typeof op.parcelId !== "string" || !Number.isInteger(op.index)) return;
    const product = String(sku.name || sku.main || "").trim();
    if (!product) return;
    // đơn 2+ sản phẩm: chỉ đổi đúng món vừa chọn và các dòng GIỐNG HỆT nó (cùng khóa ghép mã); món khác giữ nguyên
    for (const index of ledger.sameKeyIndexes(op.parcelId, Number(op.index))) {
      try { this.opSetItemInfo({ type: "setItemInfo", id: op.parcelId, index, replace: true, product, color: String(sku.color ?? ""), size: String(sku.size ?? "") }, dev); }
      catch { continue; /* món đã đủ màu/size: giữ nguyên */ }
      ledger.pinAlias(op.parcelId, index, sub);
    }
  }

  /** Đơn có 2+ sản phẩm nhưng file chỉ ghi 1 dòng: thêm một món (tên + màu + size của mã đã chọn) vào kiện, gắn luôn mã đó. Không đụng món có sẵn. */
  private addItemFromSku(op: Record<string, unknown>, dev: Device, ledger: StockLedger): void {
    const sub = typeof op.sub === "string" ? op.sub : "";
    const sku = this.db.first<Row>("SELECT main, color, size, name FROM stock_skus WHERE sub = ?", sub);
    if (!sku) throw new StockError("Mã này chưa có trong bảng mã.");
    if (typeof op.parcelId !== "string") throw new StockError("Thiếu kiện.");
    const product = String(sku.name || sku.main || "").trim();
    if (!product) throw new StockError("Mã này chưa có tên sản phẩm.");
    let newIndex = -1;
    try {
      this.opMutate({ id: op.parcelId }, dev, "setItemInfo", (p) => {
        if (p.items.length >= 20) fail(409, "conflict", "Đơn đã có quá nhiều món.");
        const back = p.items.some((i) => (Number(i.returnedQty) || 0) > 0) ? 1 : 0;   // đơn hoàn một phần: món mới tính là món hoàn
        p.items.push({ product, color: String(sku.color ?? ""), size: String(sku.size ?? ""), qty: 1, returnedQty: back } as Parcel["items"][number]);
        newIndex = p.items.length - 1;
      });
    } catch (e) { if (e instanceof StockError) throw e; throw new StockError("Chưa thêm được món vào đơn."); }
    ledger.pinAlias(op.parcelId, newIndex, sub);
  }

  private stockOps(body: Record<string, unknown>, dev: Device): Response {
    const ops = body.ops;
    if (!Array.isArray(ops) || ops.length === 0 || ops.length > 50) return fail(422, "invalid", "Cần từ 1 đến 50 thao tác.");
    const ledger = new StockLedger(this.db);
    const results = ops.map((raw: unknown) => {
      const op = (typeof raw === "object" && raw !== null ? raw : {}) as Record<string, unknown>;
      const opId = typeof op.opId === "string" ? op.opId : "";
      if (opId.length < 8 || opId.length > 80) return { opId, ok: false, message: "Thiếu opId." };
      const done = this.db.first<Row>("SELECT result FROM ops_done WHERE op_id = ?", "stock:" + opId);
      if (done) return JSON.parse(String(done.result));
      try {
        return this.ctx.storage.transactionSync(() => {
          const isAdd = op.type === "addItem";
          if (isAdd) this.addItemFromSku(op, dev, ledger);
          const result = { opId, ok: true, ...(isAdd ? {} : ledger.record(op, dev.deviceId + ":" + opId, dev.name, Date.now())) };
          if (op.type === "setAlias") this.fillItemFromSku(op, dev, ledger);
          this.db.run("INSERT INTO ops_done(op_id, result, at) VALUES (?, ?, ?)", "stock:" + opId, JSON.stringify(result), Date.now());
          return result;
        });
      } catch (e) {
        if (e instanceof StockError) return { opId, ok: false, message: e.message };
        throw e;
      }
    });
    return json({ results });
  }

  private async body(req: Request): Promise<Record<string, unknown>> {
    let v: unknown;
    try { v = await req.json(); } catch { return fail(422, "invalid", "Dữ liệu gửi lên không phải JSON hợp lệ."); }
    if (typeof v !== "object" || v === null || Array.isArray(v)) return fail(422, "invalid", "Dữ liệu gửi lên không hợp lệ.");
    return v as Record<string, unknown>;
  }

  // ===================================================== xác thực
  private tokenHash(token: string): Promise<string> { return sha256Hex(token); }

  private authDevice(req: Request): Device {
    const h = req.headers.get("Authorization") ?? "";
    const token = h.startsWith("Bearer ") ? h.slice(7).trim() : "";
    return this.deviceByToken(token);
  }

  /** Token đã được băm sẵn ở `prime` (băm là bất đồng bộ) nên tra cứu ở đây là đồng bộ. */
  private deviceByToken(token: string): Device {
    if (!token) return fail(401, "unauthorized", "Thiếu token thiết bị.");
    return this.lookupToken(token);
  }

  private tokenCache = new Map<string, string>();
  private lookupToken(token: string): Device {
    const hash = this.tokenCache.get(token);
    if (!hash) return fail(401, "unauthorized", "Token không hợp lệ.");
    const r = this.db.first<Row>("SELECT device_id, name, kind, role, revoked, last_seen_at FROM devices WHERE token_hash = ?", hash);
    if (!r || r.revoked) { this.tokenCache.delete(token); return fail(401, "unauthorized", "Thiết bị chưa được ghép hoặc đã bị thu hồi."); }
    const now = Date.now();
    // "lần cuối thấy máy" chỉ là thông tin phụ: không ghi khi đang bị chặn ghi, và lỗi ghi không được làm hỏng yêu cầu (đọc vẫn phải chạy)
    if (now - Number(r.last_seen_at) > 5 * 60_000 && this.hardStopDay !== this.dayKey()) {
      try { this.db.run("UPDATE devices SET last_seen_at = ? WHERE device_id = ?", now, r.device_id as string); }
      catch (e) { if (isWriteQuotaError(e)) this.hardStopDay = this.dayKey(); else throw e; }
    }
    return { deviceId: r.device_id as string, name: r.name as string, kind: r.kind as string, role: r.role as string };
  }

  private async prime(req: Request, url: URL): Promise<void> {
    const h = req.headers.get("Authorization") ?? "";
    const token = (h.startsWith("Bearer ") ? h.slice(7).trim() : "") || url.searchParams.get("token") || "";
    if (token && !this.tokenCache.has(token)) this.tokenCache.set(token, await this.tokenHash(token));
  }

  private authImport(req: Request): Device | null {
    const key = req.headers.get("X-Import-Key");
    if (key) {
      if (!this.env.IMPORT_KEY || !timingSafeEqual(key, this.env.IMPORT_KEY)) return fail(401, "unauthorized", "Khóa nhập không đúng.");
      return null;
    }
    return this.authDevice(req);
  }

  // ===================================================== chuyển cloud sang tài khoản khác (27/11/2026)
  /**
   * Chép NGUYÊN TRẠNG dữ liệu cloud cũ sang cloud mới (khác tài khoản Cloudflare): công cụ scripts/cloud-transfer.mjs đọc từng bảng
   * (`export`) + từng ảnh (`blob`) ở cloud cũ, rồi ghi y hệt vào cloud mới (`begin` -> `import` + `blob` -> `end`).
   * Chỉ chủ cửa hàng. Cổng ghi chỉ mở khi cloud mới CÒN TRỐNG (chưa có đơn) và đóng lại ở `end`.
   * Thiết bị cũ chép sang ở trạng thái THU HỒI (giữ tên người quét trong lịch sử; máy cũ phải ghép lại).
   */
  private static readonly TRANSFER_TABLES = new Set(["parcels", "parcel_codes", "return_watch", "audit_log", "scans", "photos",
    "import_state", "ai_digest", "import_log", "import_issues", "devices", "meta"]);

  private async transfer(req: Request, url: URL, action: string): Promise<Response> {
    const m = req.method;
    const table = (url.searchParams.get("table") ?? "").trim();
    const blobKey = (url.searchParams.get("key") ?? "").trim();
    const validKey = /^[pt]\/[A-Za-z0-9_.~-]{1,200}$/.test(blobKey);
    if (m === "GET" && action === "export") {
      if (!ShopDO.TRANSFER_TABLES.has(table)) return fail(422, "invalid", "Bảng không chép được.");
      const offset = Math.max(0, Number(url.searchParams.get("offset")) || 0);
      const limit = Math.min(500, Math.max(1, Number(url.searchParams.get("limit")) || 200));
      const order = table === "parcel_codes" ? "code, kind, parcel_id" : table === "meta" ? "k" : "rowid";
      const after = url.searchParams.get("after");
      if (after !== null) {
        // Lấy tiếp TỪ dòng cuối của trang trước. OFFSET thì cloud phải đọc lại mọi dòng đã qua: một lần sao lưu tốn 2 triệu lượt đọc thay vì 86 nghìn (27/12/2026).
        const cols = order.split(", ");
        let from: SqlStorageValue[] = [];
        if (after) {
          try { from = JSON.parse(after) as SqlStorageValue[]; } catch { /* báo lỗi ở dưới */ }
          if (!Array.isArray(from) || from.length !== cols.length || !from.every((v) => typeof v === "string" || typeof v === "number")) return fail(422, "invalid", "Mốc trang không hợp lệ.");
        }
        const rows = this.db.all<Row>(`SELECT ${order === "rowid" ? "rowid AS _rid, " : ""}* FROM ${table} ${after ? `WHERE (${order}) > (${cols.map(() => "?").join(", ")})` : ""} ORDER BY ${order} LIMIT ?`, ...from, limit + 1);
        const page = rows.slice(0, limit), last = page[page.length - 1];
        const next = last ? JSON.stringify(cols.map((c) => last[c === "rowid" ? "_rid" : c])) : "";
        return json({ rows: page.map(({ _rid, ...r }) => r), more: rows.length > limit, next });
      }
      const rows = this.db.all<Row>(`SELECT * FROM ${table} ORDER BY ${order} LIMIT ? OFFSET ?`, limit + 1, offset);
      return json({ rows: rows.slice(0, limit), more: rows.length > limit });
    }
    if (m === "GET" && action === "blob") {
      if (!validKey) return fail(422, "invalid", "Khóa ảnh không hợp lệ.");
      const obj = await this.env.IMAGES.get(blobKey);
      if (!obj) return fail(404, "not_found", "Không có ảnh.");
      return new Response(obj.body, { headers: { "Content-Type": obj.httpMetadata?.contentType ?? "application/octet-stream" } });
    }
    if (m === "GET" && action === "counts") return json({ counts: this.transferCounts() });

    // ---- ghi (cloud mới)
    if (m === "POST" && action === "begin") {
      const b = await this.body(req);
      if (b.confirm !== "CHEP_DU_LIEU_CLOUD") return fail(422, "invalid", "Thiếu xác nhận.");
      if (Number(this.db.first<Row>("SELECT COUNT(*) AS n FROM parcels")?.n ?? 0) > 0)
        return fail(409, "conflict", "Cloud này đã có dữ liệu: chỉ chép vào cloud mới còn trống.");
      this.setMeta("transfer_open", "1");
      return json({ ok: true });
    }
    if (this.meta("transfer_open") !== "1") return fail(409, "conflict", "Chưa mở chép dữ liệu (cần cloud mới còn trống + lệnh begin).");
    if (m === "POST" && action === "import") {
      const b = await this.body(req);
      const t = typeof b.table === "string" ? b.table : "";
      if (!ShopDO.TRANSFER_TABLES.has(t)) return fail(422, "invalid", "Bảng không chép được.");
      const rows = Array.isArray(b.rows) ? (b.rows as Record<string, unknown>[]).slice(0, 1000) : [];
      const cols = new Set(this.db.all<Row>(`PRAGMA table_info(${t})`).map((c) => String(c.name)));
      let written = 0;
      this.ctx.storage.transactionSync(() => {
        for (const r of rows) {
          if (typeof r !== "object" || r === null) continue;
          const row = { ...r } as Record<string, unknown>;
          if (t === "meta") {
            const k = String(row.k ?? "");
            if (!k || k === "schema" || k === "transfer_open" || k.startsWith("cache:")) continue;
            if (k === "rev") { if (Number(row.v) > this.currentRev()) this.setMeta("rev", String(Number(row.v))); continue; }
          }
          if (t === "devices") row.revoked = 1;   // máy cũ: chỉ giữ tên, không dùng được nữa
          const keys = Object.keys(row).filter((k) => cols.has(k));
          if (keys.length === 0) continue;
          const verb = t === "devices" ? "INSERT OR IGNORE" : "INSERT OR REPLACE";
          this.db.run(`${verb} INTO ${t}(${keys.join(",")}) VALUES (${keys.map(() => "?").join(",")})`,
            ...keys.map((k) => { const v = row[k]; return v === null || v === undefined ? null : typeof v === "number" ? v : String(v); }) as SqlStorageValue[]);
          written++;
        }
      });
      return json({ written });
    }
    if (m === "PUT" && action === "blob") {
      if (!validKey) return fail(422, "invalid", "Khóa ảnh không hợp lệ.");
      const bytes = await req.arrayBuffer();
      if (bytes.byteLength === 0 || bytes.byteLength > 5 * 1024 * 1024) return fail(422, "invalid", "Ảnh rỗng hoặc quá lớn.");
      await this.env.IMAGES.put(blobKey, bytes, { httpMetadata: { contentType: req.headers.get("Content-Type") ?? "image/jpeg" } });
      return json({ ok: true });
    }
    if (m === "POST" && action === "end") {
      const maxRev = Math.max(
        Number(this.db.first<Row>("SELECT MAX(rev) AS r FROM parcels")?.r ?? 0),
        Number(this.db.first<Row>("SELECT MAX(rev) AS r FROM return_watch")?.r ?? 0));
      if (maxRev > this.currentRev()) this.setMeta("rev", String(maxRev));
      this.db.run("DELETE FROM meta WHERE k = 'transfer_open'");
      this.broadcast();
      return json({ ok: true, counts: this.transferCounts() });
    }
    return fail(404, "not_found", "Không có lệnh này.");
  }

  /** Số dòng mỗi bảng (đối chiếu cloud cũ / cloud mới). */
  private transferCounts(): Record<string, number> {
    const out: Record<string, number> = {};
    for (const t of ShopDO.TRANSFER_TABLES) out[t] = Number(this.db.first<Row>(`SELECT COUNT(*) AS n FROM ${t}`)?.n ?? 0);
    out.photosLive = Number(this.db.first<Row>("SELECT COUNT(*) AS n FROM photos WHERE deleted_at = 0")?.n ?? 0);
    out.received = Number(this.db.first<Row>("SELECT COUNT(*) AS n FROM parcels WHERE status = 'Hàng đã trả'")?.n ?? 0);
    return out;
  }

  private requireOwner(dev: Device): void {
    if (dev.role !== "owner") fail(403, "forbidden", "Chỉ chủ cửa hàng mới làm được việc này.");
  }

  // ===================================================== ghép thiết bị
  private newToken(): string { return b64url(crypto.getRandomValues(new Uint8Array(32))); }

  private async createDevice(name: string, kind: string, role: string): Promise<{ deviceId: string; token: string; role: string }> {
    const token = this.newToken();
    const deviceId = crypto.randomUUID();
    const hash = await this.tokenHash(token);
    this.db.run("INSERT INTO devices(device_id, name, kind, role, token_hash, created_at, last_seen_at) VALUES (?,?,?,?,?,?,?)",
      deviceId, name, kind, role, hash, Date.now(), Date.now());
    return { deviceId, token, role };
  }

  private cleanName(v: unknown): string {
    const s = typeof v === "string" ? v.trim() : "";
    if (s.length === 0 || s.length > 80) fail(422, "invalid", "Tên thiết bị phải có từ 1 đến 80 ký tự.");
    return s;
  }
  private cleanKind(v: unknown): string {
    // "web": trang web (thử trên máy / sau này trên claude.ai), vai trò nhân viên như điện thoại
    if (v !== "pc" && v !== "phone" && v !== "web") fail(422, "invalid", "Loại thiết bị phải là pc, phone hoặc web.");
    return v as string;
  }

  private async pairBootstrap(b: Record<string, unknown>): Promise<Response> {
    const count = Number(this.db.first<Row>("SELECT COUNT(*) AS n FROM devices")?.n ?? 0);
    if (count > 0) return fail(403, "forbidden", "Đã có thiết bị; không dùng được khóa khởi tạo nữa.");
    const key = typeof b.bootstrapKey === "string" ? b.bootstrapKey : "";
    if (!this.env.BOOTSTRAP_KEY || !timingSafeEqual(key, this.env.BOOTSTRAP_KEY)) return fail(401, "unauthorized", "Khóa khởi tạo không đúng.");
    const d = await this.createDevice(this.cleanName(b.deviceName), this.cleanKind(b.kind), "owner");
    return json(d);
  }

  private async pairComplete(b: Record<string, unknown>): Promise<Response> {
    const now = Date.now();
    // chống dò mã 6 số: tối đa 20 lần sai mỗi 10 phút
    const failN = Number(this.meta("pairfail_n") ?? 0), failAt = Number(this.meta("pairfail_at") ?? 0);
    if (now - failAt < 600_000 && failN >= 20) return fail(429, "quota_exceeded", "Nhập sai quá nhiều lần. Thử lại sau 10 phút.");
    const code = typeof b.code === "string" ? b.code.trim() : "";
    const row = this.db.first<Row>("SELECT code, expires_at, used FROM pair_codes WHERE code = ?", code);
    if (!row || row.used || Number(row.expires_at) < now) {
      if (now - failAt >= 600_000) { this.setMeta("pairfail_n", "1"); this.setMeta("pairfail_at", String(now)); }
      else this.setMeta("pairfail_n", String(failN + 1));
      return fail(401, "unauthorized", "Mã ghép không đúng hoặc đã hết hạn.");
    }
    const name = this.cleanName(b.deviceName), kind = this.cleanKind(b.kind);
    this.db.run("UPDATE pair_codes SET used = 1 WHERE code = ?", code);
    return json(await this.createDevice(name, kind, "staff"));
  }

  /**
   * Ghép bằng MẬT KHẨU CỬA HÀNG (chủ tự đặt: `wrangler secret put JOIN_KEY`): điện thoại tự ghép, không cần máy tính tạo mã.
   * Mỗi máy vẫn có token riêng (vai trò nhân viên, thu hồi được từng máy). Chống dò: 10 lần sai / 15 phút thì khóa tạm.
   */
  private async pairJoin(b: Record<string, unknown>): Promise<Response> {
    const want = this.env.JOIN_KEY ?? "";
    if (want.length < 8) return fail(503, "unavailable", "Chủ cửa hàng chưa đặt mật khẩu cửa hàng trên cloud.");
    const now = Date.now();
    const failN = Number(this.meta("joinfail_n") ?? 0), failAt = Number(this.meta("joinfail_at") ?? 0);
    if (now - failAt < 900_000 && failN >= 10) return fail(429, "quota_exceeded", "Nhập sai mật khẩu quá nhiều lần. Thử lại sau 15 phút.");
    const key = typeof b.joinKey === "string" ? b.joinKey.trim() : "";
    if (!timingSafeEqual(key, want)) {
      if (now - failAt >= 900_000) { this.setMeta("joinfail_n", "1"); this.setMeta("joinfail_at", String(now)); }
      else this.setMeta("joinfail_n", String(failN + 1));
      return fail(401, "unauthorized", "Mật khẩu cửa hàng không đúng.");
    }
    return json(await this.createDevice(this.cleanName(b.deviceName), this.cleanKind(b.kind), "staff"));
  }

  private pairStart(dev: Device): Response {
    this.requireOwner(dev);
    const n = crypto.getRandomValues(new Uint32Array(1))[0] as number % 1_000_000;
    const code = String(n).padStart(6, "0");
    const expiresAt = Date.now() + 10 * 60_000;
    this.db.run("DELETE FROM pair_codes WHERE expires_at < ?", Date.now());
    this.db.run("INSERT OR REPLACE INTO pair_codes(code, expires_at, created_by, used) VALUES (?,?,?,0)", code, expiresAt, dev.deviceId);
    return json({ code, expiresAt });
  }

  private listDevices(dev: Device): Response {
    this.requireOwner(dev);
    const rows = this.db.all<Row>("SELECT device_id, name, kind, role, last_seen_at, revoked FROM devices ORDER BY created_at");
    return json(rows.map((r) => ({ deviceId: r.device_id, deviceName: r.name, kind: r.kind, role: r.role, lastSeenAt: r.last_seen_at, revoked: !!r.revoked })));
  }

  /**
   * Đổi khóa của CHÍNH thiết bị đang gọi (28/12/2026: máy tính từng bị mã độc, phải thay khóa mà không mất vai trò chủ).
   * Máy tự sinh khóa mới và lưu lại TRƯỚC khi gọi, nên rớt mạng giữa chừng cũng không tự khóa mình ở ngoài. Khóa cũ hết hiệu lực ngay.
   */
  // ===================================================== tự lấy đơn chờ hoàn từ Salework (chủ dự án duyệt 28/12/2026)
  private saleworkBusy = false;

  /** Theo lịch 10:00, 13:00, 17:00, 22:00 (giờ Việt Nam). Mỗi lượt bắt đầu lại số lần thử. */
  async runSaleworkSchedule(): Promise<void> {
    // sai mật khẩu 3 lượt liền thì thôi, tránh Salework khóa tài khoản; chạy tay kèm force = true để mở lại
    if ((this.saleworkState().loginFails ?? 0) >= 3) return;
    this.tally("khác");
    try { if ((await this.saleworkAttempt(1)).ok) await this.saleworkShopeeTurn(); } finally { this.endJob("Salework (theo lịch)"); }
  }

  /** Việc chạy theo giờ không đi qua countRequest: xong là ghi số đếm ngay, không thì cloud ngủ là mất. */
  private endJob(label: string): void {
    this.tally(label);
    if (this.hardStopDay === this.dayKey()) return;
    try { this.flushQuota(); } catch (e) { if (isWriteQuotaError(e)) this.hardStopDay = this.dayKey(); else throw e; }
  }

  /** Hẹn giờ thử lại (chỉ dùng cho Salework). */
  async alarm(): Promise<void> {
    this.tally("khác");
    try { await this.alarmTurn(); } finally { this.endJob("Salework (hẹn giờ)"); }
  }

  private async alarmTurn(): Promise<void> {
    const next = this.saleworkState().retry ?? 0;
    if (next > 1) { if ((await this.saleworkAttempt(next)).ok) await this.saleworkShopeeTurn(); return; }
    if (this.meta("salework_cancel_due") === "1") {
      this.setMeta("salework_cancel_due", "0");
      this.setMeta("salework_items_due", "0");      // "0" + mã = tra tiếp sau mã đó
      await this.ctx.storage.setAlarm(Date.now() + 60_000);
      await this.saleworkShopeeStep("cancelled");
      await this.saleworkPackedStep();
      return;
    }
    const due = this.meta("salework_items_due") ?? "";
    if (due) { await this.saleworkItemsStep(due.slice(1)); return; }
    const track = Number(this.meta("salework_track_due")) || 0;
    if (track > 0) {
      this.setMeta("salework_track_due", "0");
      await this.saleworkTrackStep(track);
      if (this.isEvening()) {
        if (track < TRACK_WINDOWS.length) this.setMeta("salework_track_due", String(track + 1)); else this.setMeta("salework_refund_due", "1");
        await this.ctx.storage.setAlarm(Date.now() + 60_000);
      }
      return;
    }
    const part = Number(this.meta("salework_refund_due")) || 0;   // 1, 2, 3: khoảng ngày kế tiếp; 0 = không có việc
    if (part > 0) {
      this.setMeta("salework_refund_due", "0");
      if (await this.saleworkRefundedStep(part) && part < REFUND_WINDOWS.length) { this.setMeta("salework_refund_due", String(part + 1)); await this.ctx.storage.setAlarm(Date.now() + 60_000); }
    }
  }

  private isEvening(): boolean { return Number(vnTime(Date.now()).slice(11, 13)) >= 20; }

  /** Sau mỗi lượt lấy đơn (chủ dự án duyệt 01/01/2027). Hỏng 2 lượt liền mới báo. */
  private async saleworkTrackStep(part: number): Promise<void> {
    let old: { fails?: number } = {};
    try { old = JSON.parse(this.meta("salework_track") ?? "{}") as typeof old; } catch { /* coi như chưa có */ }
    const [days, skip] = TRACK_WINDOWS[part - 1]!;
    let r: SaleworkOutcome;
    try { r = await this.saleworkTrack(false, days, skip); }
    catch (e) { console.error("salework track", e); r = { ok: false, step: "import", message: "Dữ liệu Salework có chỗ không đọc được." }; }
    if (r.ok && r.complete === false) r = { ...r, ok: false, step: "check", message: "Số yêu cầu hoàn nhiều hơn mức đọc được một lượt." };
    const fails = r.ok ? 0 : (Number(old.fails) || 0) + 1;
    this.setMeta("salework_track", JSON.stringify({ ...r, part, at: Date.now(), fails }));
    if (fails !== 2 || Number((JSON.parse(this.meta("salework_items") ?? "{}") as { fails?: number }).fails) > 0) return;   // bước trước cũng hỏng thì đã báo rồi, không báo hai lần
    const now = Date.now();
    this.db.run("INSERT INTO ai_digest(at, slot, text, by_ai, stats) VALUES (?,?,?,0,'{}')", now, vnTime(now).slice(11, 16),
      `⚠ Hai lượt liền cloud chưa cập nhật được khách TikTok đã gửi trả hàng chưa: ${r.message ?? ""} Hạn khiếu nại đơn TikTok có thể thiếu đơn mới. Đơn vẫn nạp bình thường.`);
    this.broadcast();
  }

  /**
   * Ghi vào kiện TikTok CÒN CHỜ: lúc sàn chấp nhận trả, lúc khách gửi, lúc hoàn tiền, khiếu nại được từ / tới ngày nào (để hai app nhắc).
   * Có mã vận đơn hoàn thì khớp đúng mã; khách chưa gửi thì khớp theo mã đơn và CHỈ khi đơn có đúng một kiện chưa có mã + một yêu cầu. Khách huỷ yêu cầu thì bỏ các mốc.
   * Không đổi trạng thái, không đụng kiện đã nhận; chỉ ghi khi có đổi.
   */
  private async saleworkTrack(dry: boolean, days: number, skip: number, wantList = false): Promise<SaleworkOutcome> {
    if (this.saleworkBusy) return { ok: false, step: "busy", message: "Đang có một lượt lấy đơn chạy dở." };
    this.saleworkBusy = true;
    const t0 = Date.now();
    try {
      const { SALEWORK_USER: user = "", SALEWORK_PASS: pass = "", SALEWORK_COMPANY: company = "" } = this.env;
      const got = await fetchTiktokRequests((u, i) => fetch(u, i), { company, user, pass }, t0, days, false, skip);
      const at = (ms: number) => (ms > 0 ? vnMinute(new Date(ms).toISOString()) : "");
      // nhiều yêu cầu chung một mã vận đơn (gửi chung kiện, hoặc huỷ rồi xin lại): lấy MỘT, còn hiệu lực trước, mới nhất trước; không thì mỗi lượt ghi qua ghi lại
      const best = new Map<string, TiktokRequest>(), rank = (r: TiktokRequest) => (r.status === REQUEST_CANCELLED ? 0 : 1e15) + r.updated;
      for (const r of got.requests) if (r.track) { const k = normalizeForLookup(r.track), b = best.get(k); if (!b || rank(r) > rank(b)) best.set(k, r); }
      const unsent = new Map<string, number>();
      for (const r of got.requests) if (!r.track && r.status === REQUEST_ACCEPTED) unsent.set(r.order, (unsent.get(r.order) ?? 0) + 1);
      const list: { order: string; track: string; shipped: string; from: string; to: string; why: string }[] = [];
      let accepted = 0, shipped = 0, cancelled = 0, open = 0, marked = 0;
      const find = (code: string) => this.db.all<Row>("SELECT DISTINCT p.data FROM parcel_codes c JOIN parcels p ON p.id = c.parcel_id WHERE c.code = ? AND p.is_deleted = 0 AND p.is_archived = 0", normalizeForLookup(code))
        .map((x) => JSON.parse(x.data as string) as Parcel).filter((p) => p.platform === "TikTok" && p.orderType !== "Đơn hủy" && !p.recvDate && isPending(p));
      try {
        this.ctx.storage.transactionSync(() => {
          for (const r of [...best.values(), ...got.requests.filter((x) => !x.track)]) {
            const gone = r.status === REQUEST_CANCELLED, g = returnProgress(r.steps);
            let found: Parcel[];
            if (r.track) found = find(r.track).filter((p) => normalizeForLookup(p.returnTrack) === normalizeForLookup(r.track));
            else {
              if (gone ? unsent.has(r.order) : unsent.get(r.order) !== 1 || !g.accepted) continue;
              found = find(r.order).filter((p) => p.orderId === r.order && !p.returnTrack);
              if (found.length !== 1) continue;
            }
            const v = gone ? null : { rtAccepted: at(g.accepted), rtShipped: at(g.shipped), rtRefunded: at(g.refunded), claimFrom: at(g.claimFrom), claimTo: at(g.claimTo), claimWhy: g.why };
            for (const p of found) {
              // huỷ TRƯỚC lúc yêu cầu đang theo được chấp nhận = yêu cầu cũ (khách huỷ rồi xin lại, hai yêu cầu nằm ở hai đợt quét): không xoá mốc mới
              if (gone && r.updated < (parseVnDate(String(p.extra.rtAccepted ?? "")) ?? 0)) continue;
              const extra = { ...p.extra };
              for (const k of RETURN_KEYS) if (v?.[k]) extra[k] = v[k]; else delete extra[k];
              if (gone) { if (p.extra.rtAccepted || p.extra.rtShipped) cancelled++; }
              else if (g.shipped) shipped++; else accepted++;
              if (v && g.claimFrom && g.claimFrom <= t0 && t0 < g.claimTo) { open++; if (wantList) list.push({ order: p.orderId, track: p.returnTrack, shipped: v.rtShipped, from: v.claimFrom, to: v.claimTo, why: v.claimWhy }); }
              if (RETURN_KEYS.every((k) => (p.extra[k] ?? "") === (extra[k] ?? ""))) continue;
              p.extra = extra;
              this.writeParcel(p, "");
              marked++;
            }
          }
          if (dry) throw new DryRun();
        });
      } catch (e) { if (!(e instanceof DryRun)) throw e; }
      if (!dry && marked > 0) this.broadcast();
      return { ok: true, dry, ms: Date.now() - t0, read: got.requests.length, pages: got.pages, complete: got.complete, accepted, shipped, cancelled, open, marked, ...(wantList ? { list } : {}) };
    } catch (e) {
      if (e instanceof SaleworkError) return { ok: false, step: e.step, message: e.message, refused: e.refused };
      if (isWriteQuotaError(e)) { this.hardStopDay = this.dayKey(); return { ok: false, step: "quota", message: QUOTA_LOCKED }; }
      throw e;
    } finally { this.saleworkBusy = false; }
  }

  /** Mỗi tối một lần (chủ dự án duyệt 31/12/2026). Hỏng 2 tối liền mới báo. */
  private async saleworkRefundedStep(part: number): Promise<boolean> {
    let old: { fails?: number; read?: number; refunded?: number; marked?: number } = {};
    try { old = JSON.parse(this.meta("salework_refunded") ?? "{}") as typeof old; } catch { /* coi như chưa có */ }
    const [days, skip] = REFUND_WINDOWS[part - 1]!;
    let r: SaleworkOutcome;
    try { r = await this.saleworkRefunded(false, days, skip); }
    catch (e) { console.error("salework refunded", e); r = { ok: false, step: "import", message: "Dữ liệu Salework có chỗ không đọc được." }; }
    // đọc chưa hết khoảng ngày là bắt sót: coi như hỏng để còn báo, không lặng lẽ cho qua
    if (r.ok && r.complete === false) r = { ...r, ok: false, step: "check", message: "Số yêu cầu hoàn nhiều hơn mức đọc được một lượt." };
    const fails = r.ok ? (part < REFUND_WINDOWS.length ? Number(old.fails) || 0 : 0) : (Number(old.fails) || 0) + 1;
    const sum = (k: "read" | "refunded" | "marked") => (part > 1 ? Number(old[k]) || 0 : 0) + (Number(r[k]) || 0);
    this.setMeta("salework_refunded", JSON.stringify({ ...r, part, read: sum("read"), refunded: sum("refunded"), marked: sum("marked"), at: Date.now(), fails }));
    if (r.ok || fails !== 2) return r.ok;
    const now = Date.now();
    this.db.run("INSERT INTO ai_digest(at, slot, text, by_ai, stats) VALUES (?,?,?,0,'{}')", now, vnTime(now).slice(11, 16),
      `⚠ Hai tối liền cloud chưa đối chiếu được đơn TikTok đã hoàn tiền trên Salework: ${r.message ?? ""} Mục Nghi thất lạc có thể thiếu kiện. Đơn vẫn nạp bình thường.`);
    this.broadcast();
    return false;
  }

  /**
   * TikTok đã hoàn tiền cho khách từ lâu mà kho CHƯA nhận kiện: ghi giờ hoàn tiền để hai app đưa vào "Nghi thất lạc".
   * Chỉ khớp đúng MÃ VẬN ĐƠN HOÀN (không khớp theo mã đơn: một đơn có thể nhiều kiện). Không đổi trạng thái, không ghi giờ hàng về.
   */
  private async saleworkRefunded(dry: boolean, days: number, skip: number, wantList = false): Promise<SaleworkOutcome> {
    if (this.saleworkBusy) return { ok: false, step: "busy", message: "Đang có một lượt lấy đơn chạy dở." };
    this.saleworkBusy = true;
    const t0 = Date.now();
    try {
      const { SALEWORK_USER: user = "", SALEWORK_PASS: pass = "", SALEWORK_COMPANY: company = "" } = this.env;
      const got = await fetchTiktokRequests((u, i) => fetch(u, i), { company, user, pass }, t0, days, false, skip);
      const done = got.requests.filter((r) => r.status === REFUND_DONE && r.track && r.updated > 0);
      const list: { order: string; track: string; at: string }[] = [];
      try {
        this.ctx.storage.transactionSync(() => {
          for (const r of done) {
            if (t0 - r.updated < REFUND_GRACE_DAYS * 86_400_000) continue;
            const found = this.db.all<Row>("SELECT DISTINCT p.data FROM parcel_codes c JOIN parcels p ON p.id = c.parcel_id WHERE c.code = ? AND p.is_deleted = 0 AND p.is_archived = 0", normalizeForLookup(r.track))
              .map((x) => JSON.parse(x.data as string) as Parcel);
            for (const p of found) {
              if (p.platform !== "TikTok" || normalizeForLookup(p.returnTrack) !== normalizeForLookup(r.track) || p.recvDate || !isPending(p) || p.extra.refundedAt) continue;
              const at = vnMinute(new Date(r.updated).toISOString());
              p.extra = { ...p.extra, refundedAt: at };
              this.writeParcel(p, "");
              list.push({ order: p.orderId, track: p.returnTrack, at });
            }
          }
          if (dry) throw new DryRun();
        });
      } catch (e) { if (!(e instanceof DryRun)) throw e; }
      if (!dry && list.length > 0) this.broadcast();
      return { ok: true, dry, ms: Date.now() - t0, read: got.requests.length, pages: got.pages, complete: got.complete, refunded: done.length, marked: list.length, ...(wantList ? { list } : {}) };
    } catch (e) {
      if (e instanceof SaleworkError) return { ok: false, step: e.step, message: e.message, refused: e.refused };
      if (isWriteQuotaError(e)) { this.hardStopDay = this.dayKey(); return { ok: false, step: "quota", message: QUOTA_LOCKED }; }
      throw e;
    } finally { this.saleworkBusy = false; }
  }

  /** Bước cuối của mỗi lượt: tra món khách trả cho mọi đơn TikTok từ 2 món còn chờ, mỗi đợt 25 đơn (ITEMS_BATCH), cách nhau 1 phút. */
  private async saleworkItemsStep(after: string): Promise<void> {
    this.setMeta("salework_items_due", "");
    let old: { fails?: number; checked?: number; fixed?: number } = {};
    try { old = JSON.parse(this.meta("salework_items") ?? "{}") as typeof old; } catch { /* coi như chưa có */ }
    let r: SaleworkOutcome;
    // lượt tối soát thêm đơn đã nhận 14 ngày qua: khách gửi 2 kiện thì kiện kia có thể có mã sau khi kiện này đã nhận
    try { r = await this.saleworkItems(false, after, this.isEvening() ? 14 : 0); }
    catch (e) { console.error("salework items", e); r = { ok: false, step: "import", message: "Dữ liệu Salework có chỗ không đọc được." }; }
    const fails = r.ok ? 0 : (Number(old.fails) || 0) + 1, sum = (k: "checked" | "fixed") => (after ? Number(old[k]) || 0 : 0) + (Number(r[k]) || 0);
    this.setMeta("salework_items", JSON.stringify({ ...r, checked: sum("checked"), fixed: sum("fixed"), at: Date.now(), fails }));
    if (r.ok && r.next) { this.setMeta("salework_items_due", "0" + String(r.next)); await this.ctx.storage.setAlarm(Date.now() + 60_000); }
    // hết các đợt: cập nhật đường đi của kiện khách trả; lượt tối rồi mới đối chiếu kiện đã hoàn tiền
    else { this.setMeta("salework_track_due", "1"); await this.ctx.storage.setAlarm(Date.now() + 60_000); }
    if (fails !== 2) return;
    const now = Date.now();
    this.db.run("INSERT INTO ai_digest(at, slot, text, by_ai, stats) VALUES (?,?,?,0,'{}')", now, vnTime(now).slice(11, 16),
      `⚠ Hai lượt liền cloud chưa tra được khách trả món nào trên Salework: ${r.message ?? ""} Đơn TikTok từ 2 món mới về có thể chưa ghi rõ số món trả. Đơn vẫn nạp bình thường.`);
    this.broadcast();
  }

  /**
   * Đơn TikTok từ 2 món CÒN CHỜ (cả đơn cũ, cả đơn Salework không gắn cờ): ghi số món khách trả theo trang "Yêu cầu hoàn".
   * `days` > 0: soát thêm đơn đã nhận trong ngần ấy ngày, CHỈ để tách đơn khách gửi thành nhiều kiện.
   * Khách gửi mỗi món một kiện (mỗi yêu cầu một mã vận đơn): mỗi kiện một dòng, thêm dòng cho mã chưa có trên app (kể cả mã đã bị xóa thì thôi).
   * Trả 1 ghi 1, trả đủ ghi đủ. Không có yêu cầu hoặc món không khớp chắc chắn thì để nguyên. Chỉ đụng số món trả, không đụng cờ của sàn.
   */
  private async saleworkItems(dry: boolean, after: string, days = 0, only?: ReadonlySet<string>): Promise<SaleworkOutcome> {
    if (this.saleworkBusy) return { ok: false, step: "busy", message: "Đang có một lượt lấy đơn chạy dở." };
    this.saleworkBusy = true;
    const t0 = Date.now();
    try {
      const many = (p: Parcel) => p.platform === "TikTok" && p.items.reduce((n, i) => n + (i.qty > 0 ? i.qty : 1), 0) > 1;
      const waiting = (p: Parcel) => many(p) && !p.recvDate && p.status !== ReceiveStatus.received;
      const recent = (p: Parcel) => { const m = /(\d{2})\/(\d{2})\/(\d{4})/.exec(p.recvDate); return days > 0 && !!m && many(p) && t0 - Date.UTC(+m[3]!, +m[2]! - 1, +m[1]!) < days * 86_400_000; };
      // cả danh sách chỉ lập ở đợt đầu, các đợt sau dùng lại: mỗi lần lập phải đọc cả bảng kiện (hơn 14 nghìn lượt)
      const kept = after && !only ? (JSON.parse(this.meta("salework_items_list") ?? "null") as { days: number; all: string[] } | null) : null;
      const all = kept && kept.days === days ? kept.all : [...new Set(this.db.all<Row>("SELECT data FROM parcels WHERE is_deleted = 0 AND ((is_archived = 0 AND status <> ?) OR ? > 0) AND json_extract(data, '$.platform') = 'TikTok'", ReceiveStatus.received, days)
        .map((r) => JSON.parse(r.data as string) as Parcel).filter((p) => (waiting(p) && !p.isArchived) || recent(p)).map((p) => p.orderId.trim()).filter((o) => /^\d{16,20}$/.test(o)))].sort();
      const left = all.filter((o) => o > after && (!only || only.has(o))), codes = left.slice(0, ITEMS_BATCH), next = left.length > codes.length ? codes[codes.length - 1]! : "";
      const split: { order: string; id: string; track: string; qty: number[] }[] = [];
      if (!dry && !only) {
        if (next && !kept) this.setMeta("salework_items_list", JSON.stringify({ days, all }));
        else if (!next && after) this.db.run("DELETE FROM meta WHERE k = 'salework_items_list'");
      }
      const none: string[] = [], unsure: string[] = [], changes: { order: string; id: string; before: number[]; after: number[] }[] = [];
      if (codes.length === 0) return { ok: true, dry, ms: Date.now() - t0, total: all.length, checked: 0, fixed: 0, failed: 0, none, unsure, split, next };
      const { SALEWORK_USER: user = "", SALEWORK_PASS: pass = "", SALEWORK_COMPANY: company = "" } = this.env;
      const got = await fetchRequestsFor((u, i) => fetch(u, i), { company, user, pass }, t0, codes);
      try {
        this.ctx.storage.transactionSync(() => {
          for (const [code, list] of got.requests) {
            if (!list.some(isLiveRequest)) { none.push(code); continue; }
            const found = this.db.all<Row>("SELECT DISTINCT p.data FROM parcel_codes c JOIN parcels p ON p.id = c.parcel_id WHERE c.code = ? AND p.is_deleted = 0", normalizeForLookup(code))
              .map((r) => JSON.parse(r.data as string) as Parcel).filter((p) => p.platform === "TikTok" && p.orderId.trim() === code);
            // các mã kiện khác nhau của cùng đơn; kiện trên app mang một trong các mã đó thì các mã còn lại là kiện khác
            const live = list.filter((r) => isLiveRequest(r) && r.track), tracks = [...new Set(live.map((r) => r.track))];
            const base = tracks.length > 1 ? found.find((p) => tracks.includes(p.returnTrack)) : undefined;
            if (base) for (const track of tracks) {
              if (this.db.first<Row>("SELECT 1 AS x FROM parcel_codes WHERE code = ?", normalizeForLookup(track))) continue;
              const qty = returnedQty(base.items, live.filter((r) => r.track === track));
              if (!qty) { unsure.push(code); continue; }
              const p = this.siblingParcel(base, track, qty, t0);
              this.writeParcel(p, "");
              this.audit("salework", "splitParcel", p.id, null, { from: base.id, returnTrack: track, returnedQty: qty });
              split.push({ order: code, id: p.id, track, qty });
            }
            for (const p of found.filter((x) => waiting(x) || (tracks.length > 1 && tracks.includes(x.returnTrack) && recent(x)))) {
              const known = this.returnedOf(p, list, found.length);
              if (!known) { unsure.push(code); continue; }
              const before = p.items.map((i) => Number(i.returnedQty) || 0);
              if (known.every((n, i) => n === before[i])) continue;
              p.items.forEach((i, k) => { i.returnedQty = known[k]!; });
              this.writeParcel(p);
              this.audit("salework", "returnedItems", p.id, { returnedQty: before }, { returnedQty: known });
              changes.push({ order: code, id: p.id, before, after: known });
            }
          }
          if (dry) throw new DryRun();
        });
      } catch (e) { if (!(e instanceof DryRun)) throw e; }
      if (!dry && changes.length + split.length > 0) this.broadcast();
      return { ok: true, dry, ms: Date.now() - t0, total: all.length, checked: got.requests.size, fixed: changes.length, failed: got.failed, none, unsure, split, next, ...(dry ? { changes } : {}) };
    } catch (e) {
      if (e instanceof SaleworkError) return { ok: false, step: e.step, message: e.message, refused: e.refused };
      if (isWriteQuotaError(e)) { this.hardStopDay = this.dayKey(); return { ok: false, step: "quota", message: QUOTA_LOCKED }; }
      throw e;
    } finally { this.saleworkBusy = false; }
  }

  /** Kiện thứ hai của cùng đơn: chép thông tin ĐƠN HÀNG, không chép gì của lần nhận kiện kia (ngày nhận, ảnh, ghi chú, theo dõi, khiếu nại, hàng lỗi). */
  private siblingParcel(base: Parcel, track: string, qty: number[], now: number): Parcel {
    const { complaintStatus: _a, complaintAt: _b, complaintNote: _c, complaintDoneAt: _d, ...rest } = base;
    const forward = base.forwardTrack || (base.track !== base.returnTrack ? base.track : "");
    return { ...rest, id: "w_" + crypto.randomUUID().replace(/-/g, ""), returnOrderId: "", track: base.track === base.returnTrack ? track : base.track, returnTrack: track, altTrack: "",
      forwardTrack: forward, trackingCodes: [forward, track].filter((c) => c.length > 0), scanAliases: [], status: "Chưa về", platformStatus: "Đang về", recvDate: "", returnedAt: "", deadline: "",
      note: "Khách gửi trả thành nhiều kiện, đây là kiện riêng.", userNote: "", photoId: "", isWatchlist: false, watchlistReason: "", isPartialReturn: true, importedAt: vnTime(now),
      items: base.items.map((i, k) => ({ ...i, returnedQty: qty[k]! })), extra: {}, isArchived: false, archivedAt: "", isDeleted: false, deletedAt: "", deletedFrom: "" };
  }

  /** Số món trả của MỘT kiện: có yêu cầu trùng mã vận đơn hoàn thì chỉ tính yêu cầu đó; đơn nhiều kiện mà không có mã khớp thì chịu (null). */
  private returnedOf(p: Parcel, all: SaleworkResult["requests"][string], siblings: number): number[] | null {
    const mine = p.returnTrack ? all.filter((r) => r.track && r.track === p.returnTrack) : [];
    return siblings > 1 && mine.length === 0 ? null : returnedQty(p.items, mine.length > 0 ? mine : all);
  }

  /** Phần đơn hoàn làm ngay, phần đơn hủy hẹn 1 phút sau: mỗi lượt gọi chỉ được ra ngoài 50 lần. */
  private async saleworkShopeeTurn(): Promise<void> {
    await this.saleworkShopeeStep("returns");
    this.setMeta("salework_cancel_due", "1");
    await this.ctx.storage.setAlarm(Date.now() + 60_000);
  }

  /** Sau mỗi lượt TikTok: đánh dấu đơn Shopee do Shopee giao. Hỏng một lượt thì lượt sau tự bù; hỏng 2 lượt liền mới báo. */
  private async saleworkShopeeStep(kind: "returns" | "cancelled"): Promise<void> {
    const key = kind === "cancelled" ? "salework_cancelled" : "salework_shopee";
    let fails = 0;
    try { fails = Number((JSON.parse(this.meta(key) ?? "{}") as { fails?: number }).fails) || 0; } catch { /* coi như chưa hỏng */ }
    let r: SaleworkOutcome;
    try { r = await this.saleworkShopee(false, SHOPEE_DAYS, false, false, kind === "cancelled"); }
    catch (e) { console.error("salework shopee", e); r = { ok: false, step: "import", message: "Dữ liệu Salework có chỗ không đọc được." }; }
    fails = r.ok ? 0 : fails + 1;
    this.setMeta(key, JSON.stringify({ ...r, at: Date.now(), fails }));
    if (fails !== 2) return;
    const now = Date.now();
    this.db.run("INSERT INTO ai_digest(at, slot, text, by_ai, stats) VALUES (?,?,?,0,'{}')", now, vnTime(now).slice(11, 16),
      `⚠ Hai lượt liền cloud chưa kiểm tra được ${kind === "cancelled" ? "đơn hủy Shopee" : "đơn hoàn Shopee"} do Shopee giao trên Salework: ${r.message ?? ""} Đơn loại này có thể vẫn ghi chờ nhận. Đơn TikTok vẫn lấy bình thường.`);
    this.broadcast();
  }

  /** Đơn hủy Shopee ĐÃ QUÉT ĐÓNG GÓI mà Sheet bỏ sót (chủ dự án duyệt 29/12/2026): tự thêm sau mỗi lượt. Hỏng 2 lượt liền mới báo. */
  private async saleworkPackedStep(): Promise<void> {
    let fails = 0;
    try { fails = Number((JSON.parse(this.meta("salework_packed") ?? "{}") as { fails?: number }).fails) || 0; } catch { /* coi như chưa hỏng */ }
    let r: Record<string, unknown>;
    try { r = await this.saleworkPacked(PACKED_DAYS, [], true); }
    catch (e) { console.error("salework packed", e); r = { ok: false, step: "import", message: "Dữ liệu Salework có chỗ không đọc được." }; }
    fails = r.ok ? 0 : fails + 1;
    const { ok, step, message, read, packed, added, dated, packSet } = r;
    this.setMeta("salework_packed", JSON.stringify({ ok, step, message, read, packed, added, dated, packSet, at: Date.now(), fails }));
    if (fails !== 2) return;
    const now = Date.now();
    this.db.run("INSERT INTO ai_digest(at, slot, text, by_ai, stats) VALUES (?,?,?,0,'{}')", now, vnTime(now).slice(11, 16),
      `⚠ Hai lượt liền cloud chưa lấy được đơn hủy Shopee đã đóng gói trên Salework: ${message ?? ""} Đơn loại này có thể thiếu trên app. Đơn khác vẫn lấy bình thường.`);
    this.broadcast();
  }

  private saleworkState(): SaleworkState {
    try { return JSON.parse(this.meta("salework_auto") ?? "{}") as SaleworkState; } catch { return {}; }
  }

  /** Lỗi tạm (mạng, Salework bận) thì thử lại sau 5 phút, tối đa 3 lần; đăng nhập sai / dữ liệu lạ / hết hạn mức thì dừng ngay và báo. */
  private async saleworkAttempt(attempt: number): Promise<SaleworkOutcome> {
    if (!this.env.SALEWORK_USER || !this.env.SALEWORK_PASS || !this.env.SALEWORK_COMPANY) return { ok: false, step: "config", message: "Chưa gõ tài khoản Salework vào cloud." };
    const r = await this.saleworkRun(false);
    if (!r.ok && r.step === "busy") return r;
    const again = !r.ok && r.retry === true && attempt < SALEWORK_TRIES;
    const loginFails = r.ok ? 0 : (this.saleworkState().loginFails ?? 0) + (r.refused ? 1 : 0);
    this.setMeta("salework_auto", JSON.stringify({ ...r, at: Date.now(), loginFails, retry: again ? attempt + 1 : 0 } satisfies SaleworkState));
    if (again) await this.ctx.storage.setAlarm(Date.now() + SALEWORK_RETRY_MS);
    else if (!r.ok) this.tellSaleworkFailed(r.message ?? "", loginFails >= 3);
    return r;
  }

  /** Báo ngay trong mục gợi ý của hai app (không cần cài bản mới). */
  private tellSaleworkFailed(message: string, stopped: boolean): void {
    const now = Date.now();
    const text = `⚠ Cloud chưa lấy được đơn hoàn từ Salework lúc ${vnTime(now).slice(11, 16)}: ${message} Chưa nạp thêm đơn nào từ lượt này; vẫn lấy bằng tay được như trước.`
      + (stopped ? " Đã sai đăng nhập 3 lượt liền nên cloud tạm ngừng tự lấy, cần gõ lại tài khoản Salework." : "");
    this.db.run("INSERT INTO ai_digest(at, slot, text, by_ai, stats) VALUES (?,?,?,0,'{}')", now, vnTime(now).slice(11, 16), text);
    this.broadcast();
  }

  /**
   * Một lượt: đọc TOÀN BỘ danh sách, kiểm tra xong mới nạp, đi đúng đường nạp Salework của máy tính (importMapped, chế độ bổ sung).
   * dry = tính sẽ đổi gì rồi hoàn lại, không ghi đơn nào.
   */
  private async saleworkRun(dry: boolean, wantParcels = false): Promise<SaleworkOutcome> {
    if (this.saleworkBusy) return { ok: false, step: "busy", message: "Đang có một lượt lấy đơn chạy dở." };
    this.saleworkBusy = true;
    const t0 = Date.now();
    try {
      const { SALEWORK_USER: user = "", SALEWORK_PASS: pass = "", SALEWORK_COMPANY: company = "" } = this.env;
      const got = await fetchWaitingReturns((u, i) => fetch(u, i), { company, user, pass }, t0);
      const bad = checkSaleworkOrders(got);
      if (bad) return { ok: false, step: "check", message: bad };
      const rows = inheritOrderCells(toSheetRows(got.orders));
      const mapped = mapSaleworkRows(rows, vnToday(t0).year);
      const sum = { added: 0, updated: 0, written: 0, superseded: 0, skippedDeleted: 0, ambiguous: 0, rejected: 0 };
      const send = async (parcels: unknown[], orderIds: string[]) => {
        const res = await this.importIncoming({ parcels, signature: "cloud-" + t0 }, "salework", "tiktok", new Set(orderIds), undefined, "supplement", dry);
        const d = await res.json() as Record<keyof typeof sum, unknown>;
        for (const k of Object.keys(sum) as (keyof typeof sum)[]) sum[k] += Array.isArray(d[k]) ? (d[k] as unknown[]).length : Number(d[k]) || 0;
      };
      for (let i = 0; i < mapped.parcels.length; i += 100) await send(mapped.parcels.slice(i, i + 100), []);
      const ids = [...new Set(got.orders.map((o) => o.code.toUpperCase()))].sort();
      for (let i = 0; i < ids.length; i += 500) await send([], ids.slice(i, i + 500));
      const partial = this.applyReturnedItems(got, dry);
      const pack = this.savePackers(got.orders, "TikTok", dry);
      return { ok: true, dry, ms: Date.now() - t0, orders: got.orders.length, packSet: pack.packSet, packNone: pack.packNone, ...(wantParcels ? { packers: pack.packers } : {}), parcels: mapped.parcels.length, notReturn: mapped.skipped, ...sum,
        partialOrders: partial.orders, partialFixed: partial.changes.length, partialUnknown: partial.unknown, ...(wantParcels ? { partialChanges: partial.changes } : {}),
        ...(wantParcels ? { list: mapped.parcels, source: got.orders } : {}) };
    } catch (e) {
      if (e instanceof SaleworkError) return { ok: false, step: e.step, message: e.message, refused: e.refused, retry: !e.refused };
      if (isWriteQuotaError(e)) { this.hardStopDay = this.dayKey(); return { ok: false, step: "quota", message: QUOTA_LOCKED }; }
      if (e instanceof ApiError) return { ok: false, step: "import", message: e.message };
      console.error("salework", e);
      return { ok: false, step: "import", message: "Dữ liệu Salework có chỗ không đọc được nên chưa nạp hết." };
    } finally { this.saleworkBusy = false; }
  }

  /**
   * Đơn TikTok từ 2 món: ghi đúng số món khách TRẢ (danh sách chờ hoàn của Salework liệt kê mọi món đã mua).
   * Chỉ đụng kiện chưa nhận; không rõ món nào thì để 0 hết + cờ một phần, điện thoại báo "chưa rõ món nào". Kết quả đã rõ lần trước thì giữ.
   */
  private applyReturnedItems(got: SaleworkResult, dry: boolean): { orders: number; unknown: string[]; changes: { order: string; id: string; before: number[]; after: number[] }[] } {
    const out = { orders: 0, unknown: [] as string[], changes: [] as { order: string; id: string; before: number[]; after: number[] }[] };
    try {
      this.ctx.storage.transactionSync(() => {
        for (const o of got.orders) {
          if (unitsOf(o) < 2) continue;
          const partial = isPartialOrder(o);
          if (partial) out.orders++;
          const found = this.db.all<Row>("SELECT DISTINCT p.data FROM parcel_codes c JOIN parcels p ON p.id = c.parcel_id WHERE c.code = ? AND p.is_deleted = 0", normalizeForLookup(o.code))
            .map((r) => JSON.parse(r.data as string) as Parcel).filter((p) => p.platform === "TikTok" && p.orderId.trim() === o.code);
          for (const p of found) {
            if (p.recvDate || p.status === ReceiveStatus.received) continue;
            const before = p.items.map((i) => Number(i.returnedQty) || 0), full = p.items.map((i) => (i.qty > 0 ? i.qty : 1));
            const some = before.reduce((a, b) => a + b, 0), mixed = some > 0 && before.some((n, i) => n < full[i]!);
            let after = before;
            if (partial) {
              const known = this.returnedOf(p, got.requests[o.code] ?? [], found.length);
              if (known) after = known;
              else { out.unknown.push(o.code); if (!mixed) after = before.map(() => 0); }
            } else continue;   // Salework không gắn cờ: saleworkItems tra trang "Yêu cầu hoàn" rồi mới ghi
            if (after.every((n, i) => n === before[i]) && p.isPartialReturn === partial) continue;
            p.items.forEach((i, k) => { i.returnedQty = after[k]!; });
            p.isPartialReturn = partial;
            this.writeParcel(p);
            this.audit("salework", "returnedItems", p.id, { returnedQty: before }, { returnedQty: after });
            out.changes.push({ order: o.code, id: p.id, before, after });
          }
        }
        if (dry) throw new DryRun();
      });
    } catch (e) { if (!(e instanceof DryRun)) throw e; }
    return out;
  }

  /** Chủ cửa hàng: mặc định chạy khô; run = true nạp thật ngay. Đã hỏng đăng nhập thì cần force = true. */
  private async saleworkManual(b: Record<string, unknown>): Promise<Response> {
    if (!this.env.SALEWORK_USER || !this.env.SALEWORK_PASS) return fail(503, "not_configured", "Chưa gõ tài khoản Salework vào cloud.");
    if ((this.saleworkState().loginFails ?? 0) > 0 && b.force !== true) return fail(409, "login_failed_before", "Lần trước Salework không cho đăng nhập. Kiểm tra lại tài khoản rồi chạy lại.");
    if (b.requests === true) {   // chỉ đọc: khách TikTok trả đúng những món nào
      const { SALEWORK_USER: user = "", SALEWORK_PASS: pass = "", SALEWORK_COMPANY: company = "" } = this.env;
      try { const { requests, ...rest } = await fetchTiktokRequests((u, i) => fetch(u, i), { company, user, pass }, Date.now(), Math.min(60, Math.max(1, Number(b.days) || 30)), b.waiting !== false, Math.min(59, Math.max(0, Number(b.skip) || 0)));
        return json({ ok: true, ...rest, count: requests.length, list: requests }); }
      catch (e) { if (e instanceof SaleworkError) return json({ ok: false, step: e.step, message: e.message }); throw e; }
    }
    if (b.track === true) return json(await this.saleworkTrack(b.run !== true, Math.min(60, Math.max(1, Number(b.days) || TRACK_WINDOWS[0]![0])), Math.min(59, Math.max(0, Number(b.skip) || 0)), b.list === true));
    if (b.refunded === true) return json(await this.saleworkRefunded(b.run !== true, Math.min(60, Math.max(1, Number(b.days) || REFUND_WINDOWS[0]![0])), Math.min(59, Math.max(0, Number(b.skip ?? REFUND_WINDOWS[0]![1]) || 0)), b.list === true));
    if (b.items === true) return json(await this.saleworkItems(b.run !== true, typeof b.after === "string" ? b.after : "", Math.min(60, Math.max(0, Number(b.days) || 0)), Array.isArray(b.orders) ? new Set(b.orders.map(String)) : undefined));
    if (b.packed === true) return json(await this.saleworkPacked(Math.min(60, Math.max(1, Number(b.days) || 14)), Array.isArray(b.orders) ? b.orders.map((x) => String(x).toUpperCase()) : [], b.run === true, b.datesOnly === true));
    if (b.shopee === true || b.cancelled === true) return json(await this.saleworkShopee(b.run !== true, Math.min(90, Math.max(1, Number(b.days) || SHOPEE_DAYS)), b.list === true, b.all === true, b.cancelled === true));
    return json(b.run === true ? await this.saleworkAttempt(SALEWORK_TRIES) : await this.saleworkRun(true, b.list === true));
  }

  private async rotateToken(dev: Device, b: Record<string, unknown>): Promise<Response> {
    const next = typeof b.newToken === "string" ? b.newToken : "";
    if (!/^[A-Za-z0-9_-]{43,128}$/.test(next)) return fail(422, "invalid", "Khóa mới phải là chuỗi ngẫu nhiên từ 43 ký tự.");
    const hash = await this.tokenHash(next);
    if (this.db.first<Row>("SELECT device_id FROM devices WHERE token_hash = ?", hash)) return fail(409, "conflict", "Khóa mới đã được dùng.");
    this.db.run("UPDATE devices SET token_hash = ? WHERE device_id = ?", hash, dev.deviceId);
    this.tokenCache.clear();
    for (const ws of this.ctx.getWebSockets(dev.deviceId)) { try { ws.close(4001, "rotated"); } catch { /* đã đóng */ } }
    return json({ ok: true });
  }

  private revokeDevice(dev: Device, id: string): Response {
    this.requireOwner(dev);
    if (id === dev.deviceId) return fail(422, "invalid", "Không thu hồi chính thiết bị của chủ.");
    const n = this.db.run("UPDATE devices SET revoked = 1 WHERE device_id = ?", id);
    if (n === 0) return fail(404, "not_found", "Không thấy thiết bị.");
    this.tokenCache.clear();
    for (const ws of this.ctx.getWebSockets(id)) { try { ws.close(4001, "revoked"); } catch { /* đã đóng */ } }
    return json({ ok: true });
  }

  // ===================================================== meta / rev
  private meta(k: string): string | undefined { return this.db.first<Row>("SELECT v FROM meta WHERE k = ?", k)?.v as string | undefined; }
  private setMeta(k: string, v: string): void { this.db.run("INSERT INTO meta(k, v) VALUES (?, ?) ON CONFLICT(k) DO UPDATE SET v = excluded.v", k, v); }
  private nextRev(): number {
    const r = this.db.first<Row>("UPDATE meta SET v = CAST(v AS INTEGER) + 1 WHERE k = 'rev' RETURNING v");
    return Number(r?.v ?? 0);
  }
  private currentRev(): number { return Number(this.meta("rev") ?? 0); }

  // ===================================================== kiện
  private loadParcel(id: string): Parcel | undefined {
    const r = this.db.first<Row>("SELECT data FROM parcels WHERE id = ?", id);
    return r ? (JSON.parse(r.data as string) as Parcel) : undefined;
  }

  /** Ghi một kiện (thêm hoặc cập nhật): tăng rev, cập nhật bảng tra mã khi mã đổi. Gọi trong giao dịch. */
  private writeParcel(p: Parcel, srcHash?: string): number {
    const rev = this.nextRev();
    const now = Date.now();
    const data = JSON.stringify(p);
    if (srcHash === undefined) {
      this.db.run("UPDATE parcels SET rev = ?, updated_at = ?, data = ?, status = ?, is_archived = ?, is_deleted = ? WHERE id = ?",
        rev, now, data, p.status, p.isArchived ? 1 : 0, p.isDeleted ? 1 : 0, p.id);
    } else {
      this.db.run(`INSERT INTO parcels(id, rev, updated_at, data, status, is_archived, is_deleted, src_hash) VALUES (?,?,?,?,?,?,?,?)
        ON CONFLICT(id) DO UPDATE SET rev = excluded.rev, updated_at = excluded.updated_at, data = excluded.data, status = excluded.status,
        is_archived = excluded.is_archived, is_deleted = excluded.is_deleted, src_hash = excluded.src_hash`,
        p.id, rev, now, data, p.status, p.isArchived ? 1 : 0, p.isDeleted ? 1 : 0, srcHash);
    }
    this.refreshCodes(p);
    this.touchReturnWatch(p);
    return rev;
  }

  /** Đơn đủ điều kiện mà chưa có dấu thì TỰ vào Bảng Hàng Hoàn Về (một lần; không bao giờ đổi dòng đã có, kể cả đã bị bỏ). */
  private touchReturnWatch(p: Parcel): void {
    if (!returnWatchEligible(p)) return;
    if (this.db.first<Row>("SELECT 1 AS x FROM return_watch WHERE parcel_id = ?", p.id)) return;
    this.db.run("INSERT INTO return_watch(parcel_id, since, off, rev, auto) VALUES (?,?,0,?,1)", p.id, Date.now(), this.nextRev());
  }

  private refreshCodes(p: Parcel): void {
    if (p.extra?.purged) { this.db.run("DELETE FROM parcel_codes WHERE parcel_id = ?", p.id); return; }   // đã xóa vĩnh viễn: mã không còn khớp
    const want = codesOf(p).map((c) => `${c.kind}|${c.code}`).sort();
    const have = this.db.all<Row>("SELECT kind, code FROM parcel_codes WHERE parcel_id = ?", p.id).map((r) => `${r.kind}|${r.code}`).sort();
    if (want.length === have.length && want.every((v, i) => v === have[i])) return;
    this.db.run("DELETE FROM parcel_codes WHERE parcel_id = ?", p.id);
    for (const c of codesOf(p)) this.db.run("INSERT OR IGNORE INTO parcel_codes(code, kind, parcel_id) VALUES (?,?,?)", c.code, c.kind, p.id);
  }

  /** Người dùng đã từng tự đổi trạng thái kho của kiện trên cloud (máy tính / điện thoại). */
  private userSetStatus(parcelId: string): boolean {
    return !!this.db.first<Row>("SELECT 1 AS x FROM audit_log WHERE parcel_id = ? AND action = 'setStatus' LIMIT 1", parcelId);
  }

  /** Các ô của kiện đã được người dùng sửa trên cloud (sửa ô / sửa ghi chú / nhập tên sản phẩm sau khi quét): nhập đơn không đè các ô này. */
  private cloudEditedFields(parcelId: string): Set<string> {
    const out = new Set<string>();
    for (const r of this.db.all<Row>("SELECT after FROM audit_log WHERE parcel_id = ? AND action IN ('editCell','editNote','setItemInfo')", parcelId)) {
      try { for (const k of Object.keys(JSON.parse(r.after as string) ?? {})) out.add(k); } catch { /* bỏ qua dòng hỏng */ }
    }
    return out;
  }

  private audit(deviceId: string, action: string, parcelId: string, before: unknown, after: unknown): void {
    this.db.run("INSERT INTO audit_log(at, device_id, action, parcel_id, before, after) VALUES (?,?,?,?,?,?)",
      Date.now(), deviceId, action, parcelId, JSON.stringify(before ?? null), JSON.stringify(after ?? null));
  }

  private toWire(p: Parcel, rev: number, updatedAt: number): Record<string, unknown> { return { ...p, rev, updatedAt }; }

  // ===================================================== đồng bộ
  private sync(url: URL): Response {
    const since = Math.max(0, Number(url.searchParams.get("since") ?? 0) || 0);
    const limit = Math.min(1000, Math.max(1, Number(url.searchParams.get("limit") ?? 500) || 500));
    // hai nguồn thay đổi (kiện + bảng hoàn về) trộn theo rev; mỗi nguồn lấy tối đa limit+1 dòng nhỏ nhất nên n dòng nhỏ nhất chung luôn nằm trong đó
    const parcels = this.db.all<Row>("SELECT data, rev, updated_at FROM parcels WHERE rev > ? ORDER BY rev LIMIT ?", since, limit + 1)
      .map((r) => ({ rev: Number(r.rev), change: { type: "parcel", rev: Number(r.rev), parcel: this.toWire(JSON.parse(r.data as string) as Parcel, Number(r.rev), Number(r.updated_at)) } as Record<string, unknown> }));
    const watch = this.db.all<Row>("SELECT parcel_id, since, off, rev FROM return_watch WHERE rev > ? ORDER BY rev LIMIT ?", since, limit + 1)
      .map((r) => ({ rev: Number(r.rev), change: { type: "returnWatch", rev: Number(r.rev), key: r.parcel_id, since: Number(r.since), off: !!r.off } as Record<string, unknown> }));
    const merged = [...parcels, ...watch].sort((a, b) => a.rev - b.rev);
    const more = merged.length > limit;
    const page = more ? merged.slice(0, limit) : merged;
    const rev = more ? (page[page.length - 1] as { rev: number }).rev : this.currentRev();
    return json({ rev, more, changes: page.map((x) => x.change) });
  }

  // ===================================================== thao tác ghi
  private async ops(b: Record<string, unknown>, dev: Device): Promise<Response> {
    const ops = Array.isArray(b.ops) ? (b.ops as Record<string, unknown>[]) : fail(422, "invalid", "Thiếu danh sách thao tác.");
    if (ops.length === 0 || ops.length > 50) fail(422, "invalid", "Mỗi lần gửi từ 1 đến 50 thao tác.");
    const results: unknown[] = [];
    let changed = false;
    for (const op of ops) {
      const opId = typeof op.opId === "string" ? op.opId : "";
      if (opId.length < 8 || opId.length > 80) { results.push({ opId, ok: false, error: { code: "invalid", message: "Thiếu hoặc sai opId." } }); continue; }
      const done = this.db.first<Row>("SELECT result FROM ops_done WHERE op_id = ?", opId);
      if (done) { results.push(JSON.parse(done.result as string)); continue; }
      let res: Record<string, unknown>;
      try {
        const quota = this.quotaSnapshot(false);
        if (op.type !== "scan" && quota.level === "stop")
          fail(429, "quota_exceeded", "Hết hạn mức hôm nay: thao tác ghi tạm dừng tới 07:00 sáng mai (giờ Việt Nam).");
        if (op.type === "scan" && quota.scanStop)
          fail(429, "quota_exceeded", "Cloud sắp hết hạn mức hôm nay: tạm dừng quét tới 07:00 sáng (giờ Việt Nam) để tránh khóa cả cloud.");
        const before = this.currentRev();
        const result = this.ctx.storage.transactionSync(() => this.runOp(op, dev));
        const rev = this.currentRev();
        if (rev !== before) changed = true;
        res = { opId, ok: true, rev, result };
      } catch (e) {
        if (!(e instanceof ApiError)) throw e;
        res = { opId, ok: false, error: { code: e.code, message: e.message } };
      }
      const retryable = !res.ok && (res as { error?: { code?: string } }).error?.code === "quota_exceeded";
      if (!retryable) this.db.run("INSERT OR REPLACE INTO ops_done(op_id, result, at) VALUES (?,?,?)", opId, JSON.stringify(res), Date.now());
      results.push(res);
    }
    if (changed) this.broadcast();
    return json({ results });
  }

  private runOp(op: Record<string, unknown>, dev: Device): Record<string, unknown> {
    switch (op.type) {
      case "scan": return this.opScan(op, dev);
      case "setStatus": return this.opSetStatus(op, dev);
      case "editNote": return this.opEditNote(op, dev);
      case "setWatch": return this.opMutate(op, dev, "setWatch", (p) => {
        p.isWatchlist = op.on === true;
        p.watchlistReason = p.isWatchlist ? this.text(op.reason, 500) : "";
      });
      // hàng CÓ VẤN ĐỀ (bẩn / rách 08/12/2026; sai / thiếu / túi rỗng 27/12/2026): đánh dấu cả đơn để xuất cho kế toán trừ kho; "" = bỏ đánh dấu
      case "setDefect": {
        const v = this.text(op.value, 20).trim();
        if (v && !DEFECTS.has(v)) return fail(422, "invalid", "Chỉ chọn Sai hàng, Thiếu hàng, Rách, Bẩn hoặc Túi rỗng.");
        return this.opMutate(op, dev, "setDefect", (p) => {
          if (!v) { delete p.extra.defect; delete p.extra.defectAt; return; }
          if (p.extra.defect !== v || !p.extra.defectAt) p.extra.defectAt = vnTime(Date.now());
          p.extra.defect = v;
        });
      }
      case "archive": return this.opMutate(op, dev, "archive", (p) => { p.isArchived = true; p.archivedAt = vnTime(Date.now()); });
      case "unarchive": return this.opMutate(op, dev, "unarchive", (p) => { p.isArchived = false; p.archivedAt = ""; });
      case "delete": return this.opMutate(op, dev, "delete", (p) => { p.deletedFrom = p.isArchived ? "Kho lưu trữ" : "Bảng chính"; p.isDeleted = true; p.deletedAt = vnTime(Date.now()); });
      case "restore": return this.opMutate(op, dev, "restore", (p) => {
        if (p.extra?.purged) fail(409, "conflict", "Đơn đã bị xóa vĩnh viễn, không khôi phục được.");
        p.isDeleted = false; p.deletedAt = ""; p.deletedFrom = "";
      });
      case "dedupeItems": {
        // DỌN DÒNG LẶP (chủ dự án 30/11/2026): chỉ chủ cửa hàng. Bỏ dòng KHÔNG SKU khi có dòng CÓ SKU cùng tên/màu/size (mỗi dòng có SKU "ăn" tối đa một dòng không SKU).
        this.requireOwner(dev);
        return this.opMutate(op, dev, "dedupeItems", (p) => {
          const k = (i: Parcel["items"][number]) => [i.product, i.color, i.size].map((v) => (v ?? "").normalize("NFC").trim().toLowerCase().replace(/\s+/g, " ")).join("|");
          const sku = (i: Parcel["items"][number]) => String((i as { skuId?: string; sku?: string }).skuId ?? (i as { sku?: string }).sku ?? "").trim();
          const spare = new Map<string, number>();
          for (const i of p.items) if (sku(i)) spare.set(k(i), (spare.get(k(i)) ?? 0) + 1);
          p.items = p.items.filter((i) => {
            if (sku(i)) return true;
            const n = spare.get(k(i)) ?? 0;
            if (n > 0) { spare.set(k(i), n - 1); return false; }
            return true;
          });
          // 25/12/2026: gộp tiếp các dòng cùng món do hai nguồn ghi khác nhau (tên ngắn từ Sheet + tên dài Premium từ Excel...) bằng bộ gộp chung của lõi
          mergeSameProductItems(p, true);
        });
      }
      case "dedupeAllItems": {
        // QUÉT DỌN MỘT LẦN (chủ dự án 26/12/2026): đơn đã lưu từ trước có hai dòng cùng một món (vd. "I LOVE PET" + tên dài Premium) -> gộp, ghi nhật ký trước/sau từng đơn. Chỉ chủ cửa hàng.
        this.requireOwner(dev);
        let merged = 0;
        for (const r of this.db.all<Row>("SELECT id FROM parcels WHERE json_array_length(json_extract(data, '$.items')) >= 2")) {
          const p = this.need(String(r.id));
          const before = JSON.parse(JSON.stringify(p)) as Parcel;
          if (!mergeSameProductItems(p)) continue;
          this.writeParcel(p);
          this.audit(dev.deviceId, "dedupeItems", p.id, diffOf(before, p, "before"), diffOf(before, p, "after"));
          merged++;
        }
        return { merged };
      }
      case "absorb": {
        // GỘP BẢN TRÙNG (chủ dự án 30/11/2026): chỉ chủ cửa hàng. `id` = bản ĐÃ NHẬN giữ lại, `from` = bản chưa nhận thừa CÙNG mã vận đơn.
        // Bản giữ được bổ sung mã đơn thật / tên sản phẩm / mã yêu cầu / mã vận đơn (giữ ngày nhận, ảnh); bản thừa xóa MỀM (khôi phục được).
        this.requireOwner(dev);
        const stale = this.need(op.from);
        const own = (x: Parcel) => new Set(codesOf(x).filter((c) => c.kind === "own").map((c) => c.code));
        const keeper = this.need(op.id);
        const keepCodes = own(keeper), staleCodes = own(stale);
        if (stale.isDeleted) fail(409, "conflict", "Bản thừa đã ở mục Đã xóa.");
        // (3) 06/12/2026 (chủ dự án): Shopee KHÔNG tách một đơn thành nhiều kiện -> cùng mã đơn + cùng loại đơn (không phải đơn hủy) là cùng kiện
        const sameOrder = keeper.platform === "Shopee" && stale.platform === "Shopee" && !!stale.orderId.trim()
          && stale.orderId.trim().toUpperCase() === keeper.orderId.trim().toUpperCase()
          && !/h[ủu]y/i.test(keeper.orderType) && !/h[ủu]y/i.test(stale.orderType)
          && (keeper.orderType || "Trả hàng/Hoàn tiền").trim() === (stale.orderType || "Trả hàng/Hoàn tiền").trim();
        if (stale.status === ReceiveStatus.received && !sameOrder) fail(409, "conflict", "Bản thừa đã nhận kho: không gộp.");
        // hai kiểu: (1) chung mã vận đơn, bản giữ ĐÃ nhận; (2) Shopee ĐỔI MÃ: cùng mã đơn + lúc yêu cầu + sản phẩm/màu/size/số lượng (bản giữ = mã mới)
        const sig = (x: Parcel) => x.items.map((i) => [i.product, i.color, i.size].map((v) => v.normalize("NFC").trim().toLowerCase().replace(/s+/g, " ")).join("|") + "|" + i.qty).sort().join("#");
        const replaced = keeper.platform === "Shopee" && stale.platform === "Shopee" && !!stale.orderId && stale.orderId.trim().toUpperCase() === keeper.orderId.trim().toUpperCase()
          && !!stale.returnDate && stale.returnDate.trim() === keeper.returnDate.trim() && !!sig(stale) && sig(stale) === sig(keeper);
        const shared = [...staleCodes].some((c) => keepCodes.has(c));
        if (!replaced && !shared && !sameOrder) fail(409, "conflict", "Hai bản không chung mã vận đơn và không phải đổi mã: không gộp.");
        const res = this.opMutate(op, dev, "absorb", (p) => {
          if (p.isDeleted || (!replaced && !sameOrder && p.status !== ReceiveStatus.received)) fail(409, "conflict", "Bản giữ lại phải là bản đã nhận, chưa xóa.");
          const up = (s: string) => s.trim().toUpperCase();
          const placeholderId = !p.orderId || [p.track, p.returnTrack, p.forwardTrack, p.altTrack].some((t) => t && up(t) === up(p.orderId));
          if (!placeholderId && stale.orderId && up(stale.orderId) !== up(p.orderId)) fail(409, "conflict", "Khác mã đơn: không gộp.");
          if (placeholderId && stale.orderId) p.orderId = stale.orderId;
          if (!p.returnOrderId && stale.returnOrderId) p.returnOrderId = stale.returnOrderId;
          for (const k of ["returnTrack", "forwardTrack", "carrier", "shipDate", "orderType", "platformStatus", "preOrder"] as const)
            if (!p[k] && stale[k]) p[k] = stale[k];
          if (!p.price && stale.price) p.price = stale.price;
          const ph = /Sản phẩm mới|Chưa rõ sản phẩm/;
          if (!p.items.some((i) => i.product && !ph.test(i.product)) && stale.items.some((i) => i.product)) p.items = stale.items.map((i) => ({ ...i }));
          p.trackingCodes = [...new Set([...p.trackingCodes, ...stale.trackingCodes, stale.track, stale.returnTrack].filter((x) => !!x))];   // mã cũ quét vẫn ra
          if (sameOrder) mergeWarehouse(stale, p);   // đã nhận + ngày nhận, ảnh, ghi chú, theo dõi chuyển sang bản giữ (không ghi đè cái đã có)
        });
        const before = JSON.parse(JSON.stringify(stale)) as Parcel;
        stale.isDeleted = true; stale.deletedAt = vnTime(Date.now()); stale.deletedFrom = stale.isArchived ? "Kho lưu trữ" : "Bảng chính";
        stale.note = (stale.note ? stale.note + " · " : "") + (sameOrder ? "Gộp vào kiện cùng mã đơn (Shopee đổi mã vận đơn)" : "Gộp trùng vào kiện đã nhận");
        this.writeParcel(stale);
        this.audit(dev.deviceId, "absorbed", stale.id, diffOf(before, stale, "before"), { ...diffOf(before, stale, "after"), into: String(op.id) });
        return res;
      }
      case "purge": {
        // XÓA VĨNH VIỄN (chủ dự án 28/11/2026): chỉ chủ cửa hàng, chỉ đơn ĐÃ ở mục Đã xóa. Đánh dấu extra.purged (không còn hiện ở đâu,
        // không khôi phục từ app), gỡ mã khỏi bảng tra (quét / nạp lại = như chưa từng có). Dữ liệu vẫn còn trong bản sao lưu hằng ngày.
        this.requireOwner(dev);
        return this.opMutate(op, dev, "purge", (p) => {
          if (!p.isDeleted) fail(409, "conflict", "Chỉ xóa vĩnh viễn đơn đang ở mục Đã xóa.");
          p.extra = { ...(p.extra ?? {}), purged: vnTime(Date.now()) };
        });
      }
      case "editCell": return this.opEditCell(op, dev);
      case "setItemInfo": return this.opSetItemInfo(op, dev);
      case "newOrder": return this.opNewOrder(op, dev);
      case "rwRemove": return this.opReturnWatch(op, dev, true);
      case "rwRestore": return this.opReturnWatch(op, dev, false);
      default: return fail(422, "invalid", `Loại thao tác không hỗ trợ: ${String(op.type)}`);
    }
  }

  private text(v: unknown, max: number): string {
    const s = typeof v === "string" ? v : "";
    if (s.length > max) fail(422, "invalid", `Chữ quá dài (tối đa ${max} ký tự).`);
    return s;
  }

  private need(id: unknown): Parcel {
    const pid = typeof id === "string" ? id : "";
    const p = pid ? this.loadParcel(pid) : undefined;
    if (!p) return fail(404, "not_found", "Không tìm thấy kiện.");
    return p;
  }

  /** Kiện trong Kho lưu trữ: chỉ BÁO, không bao giờ nhận (chưa nhận -> yêu cầu kiểm tra). */
  private archivedDecision(archived: Parcel[], code: string): ReturnType<typeof decide<Parcel>> {
    const d = decide(archived, code);
    return d.kind === "receive" ? { kind: "needsManualCheck", order: d.order, candidates: 1 } : d;
  }

  private opScan(op: Record<string, unknown>, dev: Device): Record<string, unknown> {
    const code = typeof op.code === "string" ? op.code : "";
    const key = normalizeForLookup(code);   // ứng viên lấy theo mã đã chuẩn hóa; quyết định cuối do decide() (cùng bộ ca thử với C#)
    const cands: Parcel[] = key.length === 0 ? [] : this.db.all<Row>(
      `SELECT DISTINCT p.data FROM parcel_codes c JOIN parcels p ON p.id = c.parcel_id
       WHERE c.code = ? AND p.is_archived = 0 AND p.is_deleted = 0`, key).map((r) => JSON.parse(r.data as string) as Parcel);
    // khách huỷ trả nên app không chờ, nhưng hàng đang ở trên tay thì là về thật: nhận như thường (người dùng tự đặt "Không cần nhận" thì vẫn phải kiểm tra)
    for (const c of cands) if (c.status === ReceiveStatus.notNeeded && returnCancelled(c) && !isShopeeFulfilled(String(c.extra.forwardCarrier ?? "")) && !this.userSetStatus(c.id))
      c.status = ReceiveStatus.notReturned;
    let d = decide(cands, code);
    if (d.kind === "receive" && resolve(cands, code).via === "forward-or-order") {
      const withArchived: Parcel[] = this.db.all<Row>(
        `SELECT DISTINCT p.data FROM parcel_codes c JOIN parcels p ON p.id = c.parcel_id WHERE c.code = ? AND p.is_deleted = 0`, key)
        .map((r) => JSON.parse(r.data as string) as Parcel);
      const all = resolve(withArchived, code);
      if (all.kind === "ambiguous") d = { kind: "ambiguous", order: null, candidates: all.candidates.length };
      // mã là mã RIÊNG của một kiện lưu trữ: không nhận nhầm kiện khác chỉ vì cùng mã giao đi / mã đơn (quy tắc 2)
      else if (all.kind === "match" && all.candidates[0]!.id !== d.order?.id) d = this.archivedDecision(withArchived.filter((p) => p.isArchived), code);
    } else if (d.kind === "notFound" && key.length > 0) {
      // ảnh 44-45 (03/12/2026): kiện đã nhận rồi vào Kho lưu trữ, quét lại phải báo TRÙNG chứ không phải "Không có"
      d = this.archivedDecision(this.db.all<Row>(
        `SELECT DISTINCT p.data FROM parcel_codes c JOIN parcels p ON p.id = c.parcel_id
         WHERE c.code = ? AND p.is_archived = 1 AND p.is_deleted = 0`, key).map((r) => JSON.parse(r.data as string) as Parcel), code);
    }
    switch (d.kind) {
      case "notFound": return { outcome: "notFound", ack: false, message: "Không tìm thấy kiện." };
      case "ambiguous": return { outcome: "ambiguous", ack: false, message: `${d.candidates} kiện cùng khớp mã này, cần kiểm tra thủ công.` };
      case "needsManualCheck": if (d.order?.status === ReceiveStatus.notNeeded && isShopeeFulfilled(String(d.order.extra?.forwardCarrier ?? "")))
        return { outcome: "needsManualCheck", ack: false, message: "Đơn do Shopee giữ kho và giao, bình thường không về kho mình. Nếu hàng về thật, mở đơn rồi đổi trạng thái sang đã nhận.", parcel: d.order };
        return { outcome: "needsManualCheck", ack: false, message: `${d.order?.isArchived ? "Kiện đang ở Kho lưu trữ, trạng thái" : "Trạng thái"} "${d.order?.status}": cần kiểm tra thủ công.`, parcel: d.order };
      case "alreadyReceived": {
        const o = d.order as Parcel;
        this.db.run("INSERT INTO scans(parcel_id, device_id, at, outcome) VALUES (?,?,?,?)", o.id, dev.deviceId, Date.now(), "alreadyReceived");
        const who = this.db.first<Row>(
          `SELECT d.name AS name, a.at AS at FROM audit_log a JOIN devices d ON d.device_id = a.device_id
           WHERE a.parcel_id = ? AND a.action = 'scan.receive' ORDER BY a.id DESC LIMIT 1`, o.id);
        return {
          outcome: "alreadyReceived", ack: true, message: "Kiện đã nhận trước đó.", parcel: o,
          receivedBy: who?.name ?? null, receivedAt: o.recvDate || (who ? vnTime(Number(who.at)) : null),
        };
      }
      case "receive": {
        const o = d.order as Parcel;
        const prev = o.status;
        o.status = ReceiveStatus.received;
        o.recvDate = vnTime(Date.now());
        const rev = this.writeParcel(o);   // một Durable Object xử lý tuần tự + giao dịch: không thể có hai máy cùng nhận một kiện
        this.audit(dev.deviceId, "scan.receive", o.id, { status: prev }, { status: o.status, recvDate: o.recvDate });
        this.db.run("INSERT INTO scans(parcel_id, device_id, at, outcome) VALUES (?,?,?,?)", o.id, dev.deviceId, Date.now(), "received");
        return { outcome: "received", ack: true, message: "Đã nhận kiện.", parcel: this.toWire(o, rev, Date.now()), receivedBy: dev.name, receivedAt: o.recvDate };
      }
    }
  }

  private opSetStatus(op: Record<string, unknown>, dev: Device): Record<string, unknown> {
    const status = typeof op.status === "string" ? op.status : "";
    if (!VALID_STATUS.has(status)) return fail(422, "invalid", "Trạng thái không hợp lệ.");
    return this.opMutate(op, dev, "setStatus", (p) => {
      if (typeof op.expectedStatus === "string" && p.status !== op.expectedStatus)
        fail(409, "conflict", `Trạng thái hiện tại là "${p.status}", không phải "${op.expectedStatus}". Tải lại rồi thử lại.`);
      p.status = status;
      if (status === ReceiveStatus.received && p.recvDate === "") p.recvDate = vnTime(Date.now());
      // chủ dự án 28/11/2026 (đơn 2610300U6NUPAA): đổi về "Chưa trả" / "Chưa về" = CHƯA nhận -> bỏ ngày nhận kho
      // (trước đây giữ lại nên đơn chưa nhận vẫn hiện ngày nhập kho)
      if (status === ReceiveStatus.notReturned || status === ReceiveStatus.notYetArrived) p.recvDate = "";
    });
  }

  private opEditNote(op: Record<string, unknown>, dev: Device): Record<string, unknown> {
    return this.opMutate(op, dev, "editNote", (p) => {
      if (op.note !== undefined) p.note = this.text(op.note, 2000);
      if (op.userNote !== undefined) p.userNote = this.text(op.userNote, 2000);
    });
  }

  private opEditCell(op: Record<string, unknown>, dev: Device): Record<string, unknown> {
    const field = typeof op.field === "string" ? op.field : "";
    if (!EDITABLE_CELLS.has(field)) return fail(422, "invalid", `Ô không được sửa: ${field}`);
    if (field === "complaintStatus") {
      // khiếu nại (26/11/2026): "" = bỏ khiếu nại (xóa cả ngày + ghi chú); đặt lần đầu thì ghi ngày khiếu nại
      const v = this.text(op.value, 50).trim();
      if (v && !COMPLAINT_STATUS.has(v)) return fail(422, "invalid", "Trạng thái khiếu nại không hợp lệ.");
      // lý do (27/11/2026): khiếu nại / đổi trạng thái kèm lý do -> thêm một dòng "ngày giờ · trạng thái: lý do" vào ghi chú khiếu nại
      const reason = this.text(op.reason, 500).replace(/\s+/g, " ").trim();
      return this.opMutate(op, dev, "editCell", (p) => {
        if (!v) { delete p.complaintStatus; delete p.complaintAt; delete p.complaintNote; delete p.complaintDoneAt; return; }
        if (reason) {
          const line = `${vnTime(Date.now()).slice(0, 16)} · ${v}: ${reason}`;
          const all = p.complaintNote ? `${p.complaintNote}\n${line}` : line;
          p.complaintNote = all.length > 4000 ? all.slice(-4000) : all;   // quá dài: bỏ phần cũ nhất
        }
        if (!p.complaintStatus || !p.complaintAt) p.complaintAt = vnTime(Date.now());
        // ngày khiếu nại xong: ghi khi chuyển sang Thành công / Thất bại; quay lại Đang xử lý thì xóa
        if (v === "Đang xử lý") delete p.complaintDoneAt;
        else if (v !== p.complaintStatus || !p.complaintDoneAt) p.complaintDoneAt = vnTime(Date.now());
        p.complaintStatus = v;
      });
    }
    if (field === "complaintNote") {
      return this.opMutate(op, dev, "editCell", (p) => {
        if (!p.complaintStatus) fail(409, "conflict", "Đơn chưa khiếu nại.");
        const v = this.text(op.value, 4000);
        if (v) p.complaintNote = v; else delete p.complaintNote;
      });
    }
    return this.opMutate(op, dev, "editCell", (p) => {
      const rec = p as unknown as Record<string, unknown>;
      rec[field] = field === "price" ? Number(op.value) || 0 : this.text(op.value, 2000);
    });
  }

  /**
   * BỔ SUNG TÊN SẢN PHẨM (chủ dự án 24/12/2026): file đơn ngoài sàn (Viettel Post) không có tên sản phẩm nên không đồng bộ được vào kho;
   * khi quét nhận trên điện thoại, kiện thiếu tên phải được nhập thêm tên + màu + size. CHỈ điền chỗ trống: dòng đã có tên thì từ chối,
   * không bao giờ ghi đè dữ liệu cũ. Kiện chưa có dòng nào thì tạo một dòng số lượng 1.
   */
  private opSetItemInfo(op: Record<string, unknown>, dev: Device): Record<string, unknown> {
    const product = this.text(op.product, 200).replace(/\s+/g, " ").trim();
    const color = this.text(op.color, 100).replace(/\s+/g, " ").trim();
    const size = this.text(op.size, 100).replace(/\s+/g, " ").trim();
    if (!product) return fail(422, "invalid", "Cần nhập tên sản phẩm.");
    const replaceAt = op.replace === true && Number.isInteger(op.index) ? Number(op.index) : -1;
    return this.opMutate(op, dev, "setItemInfo", (p) => {
      if (op.edit === true) {   // 29/12/2026: người dùng chủ động sửa một món; `was` = chữ đang thấy trên máy, khác bản trên cloud thì từ chối
        const it = Number.isInteger(op.index) ? p.items[Number(op.index)] : undefined;
        if (!it) return fail(404, "not_found", "Đơn không có món này.");
        const was = (op.was ?? {}) as Record<string, unknown>;
        if ((["product", "color", "size"] as const).some((k) => (it[k] ?? "").trim() !== String(was[k] ?? "").trim())) return fail(409, "conflict", "Món này vừa được sửa ở máy khác. Đóng rồi mở lại đơn để xem bản mới.");
        it.product = product; it.color = color; it.size = size;
        delete it.sku; delete it.skuId;   // mã đi theo tên cũ
        return;
      }
      if (replaceAt >= 0) {   // chọn mã trên kệ cho món tên cụt: thay bằng tên/màu/size đúng, CHỈ khi món chưa có màu lẫn size (bản cũ nằm trong nhật ký)
        const it = p.items[replaceAt];
        if (!it) fail(404, "not_found", "Kiện không có món này.");
        if ((it!.color ?? "").trim() || (it!.size ?? "").trim()) fail(409, "conflict", "Món đã có màu / size, không ghi đè.");
        it!.product = product; it!.color = color; it!.size = size;
        return;
      }
      const blank = p.items.find((i) => !(i.product ?? "").trim());
      if (blank) { blank.product = product; blank.color = color; blank.size = size; return; }
      if (p.items.length > 0) fail(409, "conflict", "Kiện đã có tên sản phẩm, không ghi đè.");
      p.items.push({ product, color, size, qty: 1, returnedQty: 0 } as Parcel["items"][number]);
    });
  }

  /** Bỏ khỏi / khôi phục vào Bảng Hàng Hoàn Về (không xóa đơn). */
  private opReturnWatch(op: Record<string, unknown>, dev: Device, off: boolean): Record<string, unknown> {
    const p = this.need(op.id);
    const row = this.db.first<Row>("SELECT off FROM return_watch WHERE parcel_id = ?", p.id);
    if (!row) return fail(404, "not_found", "Đơn không nằm trong Bảng Hàng Hoàn Về.");
    if (!!row.off !== off) {
      this.db.run("UPDATE return_watch SET off = ?, auto = 0, rev = ? WHERE parcel_id = ?", off ? 1 : 0, this.nextRev(), p.id);
      this.audit(dev.deviceId, off ? "rwRemove" : "rwRestore", p.id, { off: !off }, { off });
    }
    return { off };
  }

  /** Đọc kiện → áp thay đổi → ghi + nhật ký (trước/sau). */
  private opMutate(op: Record<string, unknown>, dev: Device, action: string, apply: (p: Parcel) => void): Record<string, unknown> {
    const p = this.need(op.id);
    const before = JSON.parse(JSON.stringify(p)) as Parcel;
    apply(p);
    const rev = this.writeParcel(p);
    this.audit(dev.deviceId, action, p.id, diffOf(before, p, "before"), diffOf(before, p, "after"));
    return { parcel: this.toWire(p, rev, Date.now()) };
  }

  /**
   * Tạo đơn mới (máy tính nhập tay / điện thoại quét "Đơn mới"), cùng quy tắc NewOrderService của máy tính:
   * mã đã có ở bất kỳ đâu (kể cả lưu trữ, đã xóa) -> KHÔNG tạo lại; không hồi sinh đơn đã xóa.
   */
  private opNewOrder(op: Record<string, unknown>, dev: Device): Record<string, unknown> {
    const input = parseNewOrder(op);
    // đơn ngoài sàn chưa có mã vận đơn: cloud tự sinh mã "NS..." chưa dùng ở đâu (ghi lên kiện để quét nhận)
    if (!normalizeForLookup(input.code) && isOffPlatform(input.platform)) {
      for (let i = 0; i < 20; i++) {
        const c = offPlatformCode(vnTime(Date.now()));
        if (!this.db.first<Row>("SELECT 1 AS x FROM parcel_codes WHERE code = ? LIMIT 1", c)) { input.code = c; break; }
      }
    }
    const code = normalizeForLookup(input.code);
    if (!code) return { outcome: "invalid", message: "Mã vận đơn trống", code: input.code };
    const oid = normalizeForLookup(input.orderId);
    const keys = [code, ...(oid ? [oid] : [])];
    const rows = this.db.all<Row>(
      `SELECT DISTINCT p.data FROM parcel_codes c JOIN parcels p ON p.id = c.parcel_id WHERE c.code IN (${keys.map(() => "?").join(",")})`, ...keys);
    const hit = rows.map((r) => JSON.parse(r.data as string) as Parcel)
      .find((p) => ownCodes(p).has(code) || (!!oid && normalizeForLookup(p.orderId) === oid && !p.track));
    if (hit) {
      const where = hit.isDeleted ? "mục Đã xóa" : hit.isArchived ? "Kho lưu trữ" : "Bảng chính";
      return { outcome: "duplicate", message: `ĐƠN ĐÃ CÓ Ở ${where.toUpperCase()}, KHÔNG TẠO LẠI`, code, orderId: hit.orderId, where };
    }
    const p = buildNewParcel("n_" + crypto.randomUUID().replace(/-/g, ""), input, vnTime(Date.now()));
    const rev = this.writeParcel(p, "");
    this.audit(dev.deviceId, input.origin === "phone" ? "phone_new_order" : "manual_new_order", p.id, {}, { track: p.track, platform: p.platform });
    return { outcome: "success", message: `ĐÃ TẠO ĐƠN MỚI Ở BẢNG CHÍNH (${p.platform})`, code, platform: p.platform, orderId: p.orderId, parcel: this.toWire(p, rev, Date.now()) };
  }

  // ===================================================== nhập đơn
  private async importParcels(b: Record<string, unknown>, _dev: Device | null): Promise<Response> {
    const source = typeof b.source === "string" ? b.source : "";
    if (!["sheet", "file", "folder", "salework"].includes(source)) return fail(422, "invalid", "Nguồn nhập không hợp lệ.");
    const list = Array.isArray(b.parcels) ? b.parcels : fail(422, "invalid", "Thiếu danh sách kiện.");
    if (list.length > 500) fail(422, "invalid", "Tối đa 500 kiện mỗi lần.");
    if (this.quotaSnapshot(false).level === "stop") fail(429, "quota_exceeded", "Hết hạn mức hôm nay: nhập đơn tạm dừng tới 07:00 sáng mai (giờ Việt Nam).");

    // phần bất đồng bộ (băm) làm trước, phần ghi chạy trong một giao dịch
    const prepared: { p: Parcel; hash: string }[] = [];
    const rejected: { id: string; reason: string }[] = [];
    for (const raw of list) {
      const v = parseParcel(raw);
      if (!v.ok) { rejected.push({ id: typeof (raw as { id?: unknown })?.id === "string" ? (raw as { id: string }).id : "", reason: v.reason }); continue; }
      const given = typeof (raw as { hash?: unknown }).hash === "string" ? (raw as { hash: string }).hash : "";
      const hash = given || (await sha256Hex(canonical(v.parcel)));   // băm của dữ liệu GỐC gửi lên (để nhận ra lần gửi lại y hệt)
      mergeSameProductItems(v.parcel);   // 26/12/2026: một món ghi hai kiểu tên thì chỉ lưu một dòng
      prepared.push({ p: v.parcel, hash });
    }

    let added = 0, updated = 0, unchanged = 0, watchAdded = 0, watchFixed = 0;
    this.ctx.storage.transactionSync(() => {
      for (const { p, hash } of prepared) {
        const ex = this.db.first<Row>("SELECT data, src_hash FROM parcels WHERE id = ?", p.id);
        if (!ex) { this.writeParcel(p, hash); added++; continue; }
        if (ex.src_hash === hash) { unchanged++; continue; }
        const merged = mergeImport(JSON.parse(ex.data as string) as Parcel, p, this.cloudEditedFields(p.id), this.userSetStatus(p.id));
        this.writeParcel(merged, hash);
        updated++;
      }
      // dấu Bảng Hàng Hoàn Về của dữ liệu cũ: THÊM khi chưa có. Dòng đã có chỉ được thay khi đó là dấu cloud TỰ tạo lúc nhập
      // (chưa ai bỏ/khôi phục: không có nhật ký rwRemove/rwRestore) — để giữ đúng giờ hàng về gốc cho cảnh báo 12h/24h.
      for (const w of Array.isArray(b.returnWatch) ? (b.returnWatch as unknown[]).slice(0, 2000) : []) {
        const e = w as { id?: unknown; since?: unknown; off?: unknown };
        if (typeof e.id !== "string" || !this.db.first<Row>("SELECT 1 AS x FROM parcels WHERE id = ?", e.id)) continue;
        const since = Number(e.since) > 0 ? Number(e.since) : Date.now(), off = e.off === true ? 1 : 0;
        const ex = this.db.first<Row>("SELECT since, off, auto FROM return_watch WHERE parcel_id = ?", e.id);
        if (!ex) {
          this.db.run("INSERT INTO return_watch(parcel_id, since, off, rev) VALUES (?,?,?,?)", e.id, since, off, this.nextRev());
          watchAdded++;
          continue;
        }
        if (!Number(ex.auto)) continue;
        if (this.db.first<Row>("SELECT 1 AS x FROM audit_log WHERE parcel_id = ? AND action IN ('rwRemove','rwRestore')", e.id)) continue;
        this.db.run("UPDATE return_watch SET since = ?, off = ?, auto = 0, rev = ? WHERE parcel_id = ?", since, off, this.nextRev(), e.id);
        watchFixed++;
      }
      const sig = typeof b.signature === "string" ? b.signature.slice(0, 200) : "";
      this.db.run("INSERT INTO import_state(source, signature, last_run_at) VALUES (?,?,?) ON CONFLICT(source) DO UPDATE SET signature = excluded.signature, last_run_at = excluded.last_run_at",
        source, sig, Date.now());
      this.logImport(source, list.length, added, updated, rejected.length, 0);
    });
    if (added + updated + watchAdded + watchFixed > 0) this.broadcast();
    return json({ added, updated, unchanged, rejected, returnWatchAdded: watchAdded, returnWatchFixed: watchFixed });
  }

  /**
   * NHẬP TỪ GOOGLE SHEET (Apps Script đẩy lên): kiện đã chuyển dòng sẵn (ImportedParcel). Máy chủ đối chiếu với dữ liệu có sẵn bằng
   * CÙNG bộ gộp của app máy tính (cloud/core/src/merge.ts, đạt bộ ca thử C#): khớp đúng một kiện -> cập nhật; dòng cùng mã đơn chưa có mã
   * -> điền mã; đã lưu trữ -> chỉ bổ sung; đã xóa -> bỏ qua; nhập nhằng/khớp kiện của đơn khác -> KHÔNG đổi, ghi vào danh sách cần kiểm tra.
   */
  /**
   * Chỉ chủ cửa hàng. Xóa HẲN các kiện do Sheet tạo trên cloud (id "s_...") mà CHƯA từng có người đụng vào:
   * không quét, không ảnh, không sửa (nhật ký: gồm cả bỏ/khôi phục ở Bảng Hàng Hoàn Về), không lưu trữ/xóa. Dấu Bảng Hàng Hoàn Về TỰ thêm lúc nhập thì xóa theo.
   * Dùng khi Sheet lỡ nạp lên cloud TRƯỚC khi chuyển dữ liệu cũ (tránh tạo bản trùng). Kiện đã bị đụng vào thì giữ nguyên và báo lại.
   * Bắt buộc confirm = "XOA_KIEN_SHEET_CHUA_DUNG"; dryRun = true chỉ đếm.
   */
  /**
   * Chỉ chủ cửa hàng (28/11/2026, ảnh 31). Dọn bản TRÙNG "Chưa có MVĐ": kiện Shopee KHÔNG có mã nào (không mã vận đơn, không mã yêu cầu trả)
   * trong khi cùng mã đơn đã có kiện khác CÓ mã. Chỉ dọn kiện CHƯA ai đụng (không quét, không ảnh, không sửa/nhật ký, chưa nhận, không theo dõi,
   * không khiếu nại, không ghi chú). Xóa MỀM (vào "Đã xóa", khôi phục được), ghi nhật ký "dedupe". Bắt buộc confirm = "DON_KIEN_TRUNG_KHONG_MA";
   * dryRun = true chỉ đếm và trả danh sách mã đơn.
   */
  private async dedupeCodeless(b: Record<string, unknown>, dev: Device): Promise<Response> {
    this.requireOwner(dev);
    if (b.confirm !== "DON_KIEN_TRUNG_KHONG_MA") return fail(422, "invalid", "Thiếu xác nhận.");
    const dryRun = b.dryRun === true;
    const all = this.db.all<Row>("SELECT id, data FROM parcels WHERE is_deleted = 0").map((r) => JSON.parse(r.data as string) as Parcel);
    const hasCode = (p: Parcel) => [p.track, p.returnTrack, p.altTrack, p.forwardTrack, p.returnOrderId, ...(p.trackingCodes ?? [])]
      .some((c) => normalizeForLookup(c ?? "").length > 0);
    const coded = new Set(all.filter(hasCode).map((p) => normalizeForLookup(p.orderId)).filter((k) => k.length > 0));
    const touched = (id: string) => !!this.db.first<Row>(
      "SELECT 1 AS x WHERE EXISTS(SELECT 1 FROM scans WHERE parcel_id = ?) OR EXISTS(SELECT 1 FROM photos WHERE parcel_id = ?) OR EXISTS(SELECT 1 FROM audit_log WHERE parcel_id = ?)",
      id, id, id);
    const targets = all.filter((p) => p.platform === "Shopee" && !hasCode(p) && coded.has(normalizeForLookup(p.orderId))
      && p.status === "Chưa trả" && !p.isWatchlist && !p.userNote && !p.photoId
      && !(p as unknown as { complaintStatus?: string }).complaintStatus && !touched(p.id));
    if (!dryRun && targets.length) {
      this.ctx.storage.transactionSync(() => {
        const at = vnTime(Date.now());
        for (const p of targets) {
          const was = p.isArchived ? "Kho lưu trữ" : "Bảng chính";
          p.isDeleted = true; p.deletedAt = at; p.deletedFrom = was;
          this.writeParcel(p);
          this.audit(dev.deviceId, "dedupe", p.id, {}, { isDeleted: true, reason: "Trùng: đơn đã có kiện có mã vận đơn" });
        }
      });
      this.broadcast();
    }
    return json({ dryRun, removed: dryRun ? 0 : targets.length, wouldRemove: targets.length, orderIds: targets.map((p) => p.orderId).slice(0, 300) });
  }

  /**
   * Chỉ chủ cửa hàng (28/11/2026, ảnh 32). Sửa kiện ghi nhầm sàn "Shopee" nhưng mã đơn là dãy 15–20 chữ số (mã đơn TikTok; mã Shopee có chữ cái)
   * -> sàn "TikTok". Dữ liệu chuyển từ app cũ (nhập 15/11/2026). Ghi nhật ký "fixPlatform". confirm = "SUA_SAN_TIKTOK"; dryRun = true chỉ đếm.
   */
  private async fixTiktokPlatform(b: Record<string, unknown>, dev: Device): Promise<Response> {
    this.requireOwner(dev);
    if (b.confirm !== "SUA_SAN_TIKTOK") return fail(422, "invalid", "Thiếu xác nhận.");
    const dryRun = b.dryRun === true;
    const targets = this.db.all<Row>("SELECT data FROM parcels WHERE is_deleted = 0").map((r) => JSON.parse(r.data as string) as Parcel)
      .filter((p) => p.platform === "Shopee" && /^\d{15,20}$/.test((p.orderId ?? "").trim()));
    if (!dryRun && targets.length) {
      this.ctx.storage.transactionSync(() => {
        for (const p of targets) {
          p.platform = "TikTok";
          this.writeParcel(p);
          this.audit(dev.deviceId, "fixPlatform", p.id, { platform: "Shopee" }, { platform: "TikTok" });
        }
      });
      this.broadcast();
    }
    return json({ dryRun, fixed: dryRun ? 0 : targets.length, wouldFix: targets.length, orderIds: targets.map((p) => p.orderId).slice(0, 300) });
  }

  private async purgeFreshSheet(b: Record<string, unknown>, dev: Device): Promise<Response> {
    this.requireOwner(dev);
    if (b.confirm !== "XOA_KIEN_SHEET_CHUA_DUNG") return fail(422, "invalid", "Thiếu xác nhận.");
    const dryRun = b.dryRun === true;
    const rows = this.db.all<Row>(
      `SELECT p.id AS id,
         (SELECT COUNT(*) FROM scans s WHERE s.parcel_id = p.id) AS sc,
         (SELECT COUNT(*) FROM photos f WHERE f.parcel_id = p.id) AS ph,
         (SELECT COUNT(*) FROM audit_log a WHERE a.parcel_id = p.id) AS au,
         p.is_archived AS ar, p.is_deleted AS de
       FROM parcels p WHERE p.id LIKE 's\\_%' ESCAPE '\\'`);
    const fresh = rows.filter((r) => !Number(r.sc) && !Number(r.ph) && !Number(r.au) && !Number(r.ar) && !Number(r.de)).map((r) => r.id as string);
    const kept = rows.length - fresh.length;
    if (!dryRun && fresh.length) {
      this.ctx.storage.transactionSync(() => {
        for (let i = 0; i < fresh.length; i += 90) {
          const chunk = fresh.slice(i, i + 90), q = chunk.map(() => "?").join(",");
          this.db.run(`DELETE FROM parcel_codes WHERE parcel_id IN (${q})`, ...chunk);
          this.db.run(`DELETE FROM return_watch WHERE parcel_id IN (${q})`, ...chunk);
          this.db.run(`DELETE FROM parcels WHERE id IN (${q})`, ...chunk);
        }
        this.db.run("DELETE FROM import_state WHERE source = 'sheet'");
      });
    }
    return json({ dryRun, purged: dryRun ? 0 : fresh.length, wouldPurge: fresh.length, kept });
  }

  private async importSheet(b: Record<string, unknown>): Promise<Response> {
    return this.importIncoming(b, "sheet", "shopee", null);
  }

  /**
   * ĐIỀN MÀU / SIZE CHO ĐƠN HỦY (26/12/2026, chủ dự án: "đơn hủy vẫn không có màu và size"). Đơn hủy nạp từ Excel/PC chỉ có TÊN sản phẩm đầu tiên, màu/size nằm ở
   * tab "Đơn hàng" của Sheet (mỗi dòng một phân loại). Script Sheet gửi `orders: [{orderId, items:[{product,color,size,qty}]}]`; cloud CHỈ điền cho đơn hủy ĐÃ CÓ
   * mà MỌI dòng đều chưa có màu và size (không tạo đơn mới, không đụng trạng thái / ngày nhận / ảnh / ghi chú, không đè dòng đã có phân loại, không đè dòng
   * người dùng đã sửa tay). Đơn đã nhận kho (hàng đã về) vẫn được điền: đơn hủy cả đơn nên mọi dòng cùng quay về.
   */
  private async importFill(b: Record<string, unknown>, dev: Device | null): Promise<Response> {
    const list = Array.isArray(b.orders) ? b.orders : fail(422, "invalid", "Thiếu danh sách đơn.");
    if (list.length > 100) fail(422, "invalid", "Tối đa 100 đơn mỗi lần.");
    if (this.quotaSnapshot(false).level === "stop") fail(429, "quota_exceeded", "Hết hạn mức hôm nay: nạp đơn tạm dừng tới 07:00 sáng mai (giờ Việt Nam).");
    // Đơn "Shopee Xử Lý" (27/12/2026): script Sheet chính hỏi Shopee, script QLHH gửi mã đơn lên đây
    const fbs = Array.isArray(b.fbs) ? b.fbs : [];
    if (fbs.length > 100) fail(422, "invalid", "Tối đa 100 đơn mỗi lần.");
    let fbsClosed = 0, fbsMarked = 0;
    const fbsMissing: string[] = [];
    let filled = 0, notFound = 0, skipped = 0;
    const missing: string[] = [];   // mã đơn chưa có đơn hủy nào trên cloud (script Sheet thử lại sau, không đánh dấu là xong)
    this.ctx.storage.transactionSync(() => {
      for (const raw of list) {
        const o = (typeof raw === "object" && raw !== null ? raw : {}) as Record<string, unknown>;
        const orderId = typeof o.orderId === "string" ? o.orderId.trim() : "";
        const lines = (Array.isArray(o.items) ? o.items.slice(0, 50) : []).map((x) => {
          const i = (typeof x === "object" && x !== null ? x : {}) as Record<string, unknown>;
          const q = Number(i.qty);
          return { product: typeof i.product === "string" ? i.product.trim().slice(0, 300) : "", color: typeof i.color === "string" ? i.color.trim().slice(0, 100) : "",
            size: typeof i.size === "string" ? i.size.trim().slice(0, 60) : "", qty: Number.isFinite(q) && q > 0 && q <= 100_000 ? Math.floor(q) : 1 };
        }).filter((l) => l.product || l.color || l.size);
        if (!orderId || !lines.some((l) => l.color || l.size)) { skipped++; continue; }
        const found = this.db.all<Row>("SELECT DISTINCT p.data FROM parcel_codes c JOIN parcels p ON p.id = c.parcel_id WHERE c.code = ? AND p.is_deleted = 0", normalizeForLookup(orderId))
          .map((r) => JSON.parse(r.data as string) as Parcel)
          .filter((p) => p.orderId.trim().toUpperCase() === orderId.toUpperCase() && /h[ủu]y/i.test(p.orderType));
        if (found.length === 0) { notFound++; missing.push(orderId); continue; }
        for (const p of found) {
          if (p.items.length === 0 || p.items.some((i) => (i.color ?? "").trim() || (i.size ?? "").trim())) { skipped++; continue; }
          if (this.cloudEditedFields(p.id).has("items")) { skipped++; continue; }
          const before = p.items.map((i) => ({ ...i }));
          const returned = p.items.some((i) => (i.returnedQty ?? 0) > 0);
          const only = p.items.length === 1 && lines.length === 1 ? p.items[0]! : null;
          p.items = lines.map((l) => {
            const it: Parcel["items"][number] = { product: l.product || (only?.product ?? ""), color: l.color, size: l.size, qty: l.qty, returnedQty: returned ? l.qty : 0 };
            if (only?.sku) it.sku = only.sku;
            if (only?.skuId) it.skuId = only.skuId;
            return it;
          });
          this.writeParcel(p, "");
          this.audit(dev?.deviceId ?? "sheet", "fillVariants", p.id, { items: before }, { items: p.items });
          filled++;
        }
      }
      const r = this.markShopeeFulfilled(fbs, dev?.deviceId ?? "sheet");
      fbsClosed = r.closed; fbsMarked = r.marked; fbsMissing.push(...r.missing);
    });
    if (filled + fbsMarked > 0) this.broadcast();
    return json({ filled, notFound, skipped, missing, fbsClosed, fbsMissing });
  }

  /** Đánh dấu đơn Shopee do Shopee giữ kho và giao: đơn còn chờ thành "Không cần nhận". Không đụng đơn đã nhận hay đơn người dùng tự đặt trạng thái. Gọi trong transaction. */
  private markShopeeFulfilled(list: readonly unknown[], by: string): { closed: number; marked: number; found: number; received: number; missing: string[] } {
    let closed = 0, marked = 0, foundN = 0, received = 0;
    const missing: string[] = [];
    for (const raw of list) {
      const o = (typeof raw === "object" && raw !== null ? raw : {}) as Record<string, unknown>;
      const orderId = typeof o.orderId === "string" ? o.orderId.trim() : "";
      if (!orderId) continue;
      const sent = typeof o.carrier === "string" ? o.carrier.trim().slice(0, 100) : "";
      const found = this.db.all<Row>("SELECT DISTINCT p.data FROM parcel_codes c JOIN parcels p ON p.id = c.parcel_id WHERE c.code = ? AND p.is_deleted = 0", normalizeForLookup(orderId))
        .map((r) => JSON.parse(r.data as string) as Parcel)
        .filter((p) => p.platform === "Shopee" && p.orderId.trim().toUpperCase() === orderId.toUpperCase());
      if (found.length === 0) { missing.push(orderId); continue; }
      foundN++;
      for (const p of found) {
        if (p.status === ReceiveStatus.received) received++;
        const known = isShopeeFulfilled(String(p.extra.forwardCarrier ?? ""));
        const waiting = (p.status === ReceiveStatus.notReturned || p.status === ReceiveStatus.notYetArrived) && !this.userSetStatus(p.id);
        if (known && !waiting) continue;
        const before = { status: p.status, forwardCarrier: p.extra.forwardCarrier ?? "" };
        if (!known) p.extra = { ...p.extra, forwardCarrier: isShopeeFulfilled(sent) ? sent : "Shopee Xử Lý" };
        if (waiting) { p.status = ReceiveStatus.notNeeded; closed++; }
        this.writeParcel(p, "");
        this.audit(by, "shopeeFulfilled", p.id, before, { status: p.status, forwardCarrier: p.extra.forwardCarrier });
        marked++;
      }
    }
    return { closed, marked, found: foundN, received, missing };
  }

  /**
   * Kiện đã quét nhận ở APP CŨ sau lúc chuyển dữ liệu (12:33 23/11/2026 tới 16:12 25/11/2026) nên cloud vẫn ghi chờ (chủ dự án duyệt 01/01/2027).
   * Chỉ sửa kiện CÒN CHỜ, đúng cả id + mã đơn + mã vận đơn, chưa ai tự đổi trạng thái; ghi đúng giờ nhận gốc. Trạng thái cũ nằm trong nhật ký.
   */
  private restoreLegacyReceived(b: Record<string, unknown>, by: string): Response {
    const items = Array.isArray(b.items) ? b.items as Record<string, unknown>[] : [], run = b.run === true;
    if (items.length === 0 || items.length > 500) return fail(422, "invalid", "Cần từ 1 tới 500 kiện.");
    const skipped: Record<string, number> = {}; let count = 0;
    const skip = (why: string) => { skipped[why] = (skipped[why] ?? 0) + 1; };
    this.ctx.storage.transactionSync(() => {
      for (const it of items) {
        const recv = String(it.recv ?? ""), m = /^(\d{2})\/(\d{2})\/(\d{4}) \d{2}:\d{2}:\d{2}$/.exec(recv);
        if (!m || Date.UTC(+m[3]!, +m[2]! - 1, +m[1]!) > Date.now()) { skip("giờ nhận sai"); continue; }
        const row = this.db.first<Row>("SELECT data FROM parcels WHERE id = ? AND is_deleted = 0", String(it.id ?? ""));
        if (!row) { skip("không thấy"); continue; }
        const p = JSON.parse(row.data as string) as Parcel, track = normalizeForLookup(String(it.track ?? ""));
        if (!track || p.orderId !== it.order || ![p.returnTrack, p.track, p.altTrack].some((t) => normalizeForLookup(t) === track)) { skip("mã không khớp"); continue; }
        if (p.recvDate || !isPending(p)) { skip("không còn chờ"); continue; }
        if (this.userSetStatus(p.id)) { skip("đã có người sửa"); continue; }
        count++;
        if (!run) continue;
        const before = { status: p.status, recvDate: p.recvDate };
        p.status = ReceiveStatus.received; p.recvDate = recv;
        this.writeParcel(p);
        this.audit(by, "legacyReceived", p.id, before, { status: p.status, recvDate: recv });
      }
    });
    if (run && count > 0) this.broadcast();
    return json({ ok: true, run, count, skipped });
  }

  /** Đơn cũ đang chờ nhận dù yêu cầu trả đã bị huỷ: chuyển "Không cần nhận" một lần, chỉ đơn yêu cầu trả đã QUÁ olderDays ngày (không đọc được ngày thì để nguyên). Mặc định chỉ đếm; run = true mới ghi. */
  private closeCancelledReturns(run: boolean, olderDays: number, by: string): Response {
    const today = Math.floor((Date.now() + 7 * 3_600_000) / 86_400_000);
    const age = (d: string) => { const m = /^(\d{2})\/(\d{2})\/(\d{4})/.exec(d); return m ? today - Date.UTC(+m[3]!, +m[2]! - 1, +m[1]!) / 86_400_000 : -1; };
    const list = this.db.all<Row>("SELECT data FROM parcels WHERE is_deleted = 0 AND is_archived = 0").map((r) => JSON.parse(r.data as string) as Parcel)
      .filter((p) => statusAfterCancel(null, p) !== p.status && age(p.returnDate) > olderDays && !this.userSetStatus(p.id));
    if (run && list.length > 0) {
      this.ctx.storage.transactionSync(() => {
        for (const p of list) {
          const before = { status: p.status };
          p.status = ReceiveStatus.notNeeded;
          this.writeParcel(p, "");
          this.audit(by, "returnCancelled", p.id, before, { status: p.status });
        }
      });
      this.broadcast();
    }
    return json({ ok: true, count: list.length, olderDays, run });
  }

  /** Đơn hủy Shopee đã quét đóng gói trên Salework mà app chưa có. `look` = xem riêng vài đơn. write = false: chỉ tính, không ghi gì. */
  private async saleworkPacked(days: number, look: readonly string[], write = false, datesOnly = false): Promise<Record<string, unknown>> {
    if (this.saleworkBusy) return { ok: false, step: "busy", message: "Đang có một lượt lấy đơn chạy dở." };
    this.saleworkBusy = true;
    const t0 = Date.now();
    try {
      const { SALEWORK_USER: user = "", SALEWORK_PASS: pass = "", SALEWORK_COMPANY: company = "" } = this.env;
      const got = await fetchCancelledPacked((u, i) => fetch(u, i), { company, user, pass }, t0, days);
      const states: Record<string, number> = {};
      for (const o of got.orders) for (const k of new Set(o.states)) states[k] = (states[k] ?? 0) + 1;
      const packed = got.orders.filter((o) => o.packedAt !== "");
      const missing = packed.filter((o) => !this.db.first<Row>("SELECT 1 AS x FROM parcel_codes WHERE code = ? LIMIT 1", normalizeForLookup(o.code)));
      // đủ nhiều đơn mà không đơn nào mang dấu quét: Salework đã đổi cách ghi, phải báo chứ không lặng lẽ thôi lấy
      if (got.orders.length >= 50 && packed.length === 0) return { ok: false, step: "check", message: "Đơn hủy trên Salework không còn dấu quét đóng gói." };
      const { year } = vnToday(t0), sum = { added: 0, skippedDeleted: 0, rejected: 0 };
      const dates = this.fixCancelTimes(got.orders, !write);
      const parcels = datesOnly ? [] : mapCancelledPacked(missing.filter((o) => o.track), t0, year);
      for (let i = 0; i < parcels.length; i += 100) {
        const d = await (await this.importIncoming({ parcels: parcels.slice(i, i + 100), signature: "cloud-" + t0 }, "salework", "shopee", null, undefined, "supplement", !write)).json() as typeof sum;
        for (const k of Object.keys(sum) as (keyof typeof sum)[]) sum[k] += Array.isArray(d[k]) ? (d[k] as unknown as unknown[]).length : Number(d[k]) || 0;
      }
      const pack = this.savePackers(got.orders, "Shopee", !write);
      return { ok: true, dry: !write, ms: Date.now() - t0, ...sum, ...dates, ...pack, read: got.read, pages: got.pages, complete: got.complete, local: got.orders.length, packed: packed.length,
        packedNoTrack: packed.filter((o) => !o.track).length, unpackedWithTrack: got.orders.filter((o) => !o.packedAt && o.track).length,
        missing, states, keys: got.keys, look: got.orders.filter((o) => look.includes(o.code)) };
    } catch (e) {
      if (e instanceof SaleworkError) return { ok: false, step: e.step, message: e.message };
      if (isWriteQuotaError(e)) { this.hardStopDay = this.dayKey(); return { ok: false, step: "quota", message: QUOTA_LOCKED }; }
      if (e instanceof ApiError) return { ok: false, step: "import", message: e.message };
      throw e;
    } finally { this.saleworkBusy = false; }
  }

  /**
   * Đơn hủy Shopee đang mang giờ khách ĐẶT ở ô ngày hủy (Sheet chỉ có giờ đó): thay bằng giờ hủy thật trên Salework (30/12/2026).
   * Chỉ sửa khi ô ngày hủy trống hoặc trùng y giờ đặt; ngày đã khác hay người dùng tự sửa thì để nguyên.
   */
  private fixCancelTimes(orders: readonly CancelledOrder[], dry: boolean): { dated: number; noCancelTime: number; datedSample: { code: string; from: string; to: string }[] } {
    const out = { dated: 0, noCancelTime: orders.filter((o) => !o.cancelledAt).length, datedSample: [] as { code: string; from: string; to: string }[] };
    this.ctx.storage.transactionSync(() => {
      for (const o of orders) {
        const to = vnMinute(o.cancelledAt);
        if (!to) continue;
        const found = this.db.all<Row>("SELECT DISTINCT p.data FROM parcel_codes c JOIN parcels p ON p.id = c.parcel_id WHERE c.code = ? AND p.is_deleted = 0", normalizeForLookup(o.code))
          .map((r) => JSON.parse(r.data as string) as Parcel)
          .filter((p) => p.platform === "Shopee" && p.orderId.trim().toUpperCase() === o.code && /^đơn h(ủy|uỷ)$/i.test(p.orderType.normalize("NFC").trim()));
        for (const p of found) {
          const from = p.returnDate.trim();
          if ((from && from !== p.shipDate.trim()) || from === to || this.cloudEditedFields(p.id).has("returnDate")) continue;
          out.dated++;
          if (out.datedSample.length < 10) out.datedSample.push({ code: o.code, from, to });
          if (dry) continue;
          p.returnDate = to;
          this.writeParcel(p, "");
          this.audit("salework", "fixCancelTime", p.id, { returnDate: from }, { returnDate: to });
        }
      }
    });
    if (out.dated > 0 && !dry) this.broadcast();
    return out;
  }

  /** Ghi người quét đóng gói + giờ quét (giờ Việt Nam) vào mọi kiện của đơn đó. Salework không có dấu quét thì để nguyên, không đoán. */
  private savePackers(orders: readonly { code: string; packedBy: string; packedAt: string }[], platform: string, dry: boolean): { packSet: number; packNone: number; packers: Record<string, number> } {
    const out = { packSet: 0, packNone: 0, packers: {} as Record<string, number> };
    this.ctx.storage.transactionSync(() => {
      for (const o of orders) {
        if (!o.packedBy) { out.packNone++; continue; }
        out.packers[o.packedBy] = (out.packers[o.packedBy] ?? 0) + 1;
        const at = vnMinute(o.packedAt);
        const found = this.db.all<Row>("SELECT DISTINCT p.data FROM parcel_codes c JOIN parcels p ON p.id = c.parcel_id WHERE c.code = ? AND p.is_deleted = 0", normalizeForLookup(o.code))
          .map((r) => JSON.parse(r.data as string) as Parcel).filter((p) => p.platform === platform && p.orderId.trim().toUpperCase() === o.code.toUpperCase());
        for (const p of found) {
          if (p.extra.packedBy === o.packedBy && (p.extra.packedAt ?? "") === at) continue;
          out.packSet++;
          if (dry) continue;
          p.extra = { ...p.extra, packedBy: o.packedBy, packedAt: at };
          this.writeParcel(p, "");
        }
      }
    });
    if (out.packSet > 0 && !dry) this.broadcast();
    return out;
  }

  /** Đọc "Đơn giao bởi Shopee" trên Salework rồi đánh dấu. dry = chỉ tính, không ghi. */
  private async saleworkShopee(dry: boolean, days: number, wantList = false, all = false, cancelled = false): Promise<SaleworkOutcome> {
    if (this.saleworkBusy) return { ok: false, step: "busy", message: "Đang có một lượt lấy đơn chạy dở." };
    this.saleworkBusy = true;
    const t0 = Date.now();
    try {
      const { SALEWORK_USER: user = "", SALEWORK_PASS: pass = "", SALEWORK_COMPANY: company = "" } = this.env;
      const got = cancelled ? await fetchShopeeCancelled((u, i) => fetch(u, i), { company, user, pass }, t0, days, ["XÁC NHẬN HỦY"])
        : await fetchShopeeDelivered((u, i) => fetch(u, i), { company, user, pass }, t0, days, all ? ["ĐANG CHỜ HOÀN", "ĐÃ HOÀN KHO"] : undefined);
      // không đơn nào mang một trong hai dấu quen thuộc: Salework đã đổi cách ghi, phải báo chứ không lặng lẽ thôi đánh dấu
      if (got.read > 0 && !Object.keys(got.flags).some((k) => k.includes("|fulfilled_by_"))) return { ok: false, step: "check", message: "Đơn Shopee trên Salework không còn ghi do ai giao." };
      let r = { closed: 0, marked: 0, found: 0, received: 0, missing: [] as string[] };
      try {
        this.ctx.storage.transactionSync(() => {
          r = this.markShopeeFulfilled(got.codes.map((orderId) => ({ orderId })), "salework");
          if (dry) throw new DryRun();
        });
      } catch (e) { if (!(e instanceof DryRun)) throw e; }
      if (r.marked > 0 && !dry) this.broadcast();
      return { ok: true, dry, ms: Date.now() - t0, read: got.read, odd: got.odd, pages: got.pages, complete: got.complete, orders: got.codes.length,
        found: r.found, closed: r.closed, marked: r.marked, received: r.received, missing: r.missing.length, ...(wantList ? { list: got.codes, flags: got.flags } : {}) };
    } catch (e) {
      if (e instanceof SaleworkError) return { ok: false, step: e.step, message: e.message, refused: e.refused, retry: !e.refused };
      if (isWriteQuotaError(e)) { this.hardStopDay = this.dayKey(); return { ok: false, step: "quota", message: QUOTA_LOCKED }; }
      throw e;
    } finally { this.saleworkBusy = false; }
  }

  /**
   * NẠP SALEWORK TỪ ĐIỆN THOẠI (26/11/2026): điện thoại tự xuất file Salework, đọc + bỏ cột cá nhân + chuyển dòng thành kiện (cùng bộ chuyển với
   * máy tính, kiểm bằng bộ ca thử chung), gửi lên theo lô <= 100 kiện. Cloud gộp bằng nhánh TikTok/Salework rồi thay dòng chờ cũ (supersede).
   * `orderIds`: mã đơn có trong file (để thay dòng chờ cũ chưa có mã vận đơn).
   */
  private async importMapped(b: Record<string, unknown>, dev: Device): Promise<Response> {
    // salework: điện thoại / máy tính tự lấy từ Salework; file / folder: máy tính nạp file Excel/CSV hoặc thư mục theo dõi (26/11/2026)
    const source = typeof b.source === "string" ? b.source : "";
    if (!["salework", "file", "folder"].includes(source)) return fail(422, "invalid", "Nguồn nạp không hợp lệ.");
    const kind = (b.kind ?? "tiktok") as string;
    if (kind !== "tiktok" && kind !== "shopee") return fail(422, "invalid", "Loại file không hợp lệ.");
    const mode = (b.mode ?? "supplement") as string;
    if (mode !== "supplement" && mode !== "replace") return fail(422, "invalid", "Chế độ sản phẩm không hợp lệ.");
    // thay dòng chờ cũ (supersede) CHỈ cho bảng "Đang chờ hoàn" của Salework, giống máy tính
    const ids = source === "salework" && Array.isArray(b.orderIds) ? (b.orderIds as unknown[]).slice(0, 500).filter((v): v is string => typeof v === "string") : [];
    return this.importIncoming(b, source, kind, new Set(ids.map((v) => v.trim().toUpperCase()).filter((v) => v.length > 0)), dev, mode);
  }

  private async importIncoming(b: Record<string, unknown>, source: string, kind: NewRowKind, supersedeIds: Set<string> | null, dev?: Device,
    mode: "supplement" | "replace" = "supplement", dry = false): Promise<Response> {
    const list = Array.isArray(b.parcels) ? b.parcels : fail(422, "invalid", "Thiếu danh sách kiện.");
    if (list.length > 100) fail(422, "invalid", "Tối đa 100 kiện mỗi lần.");
    if (this.quotaSnapshot(false).level === "stop") fail(429, "quota_exceeded", "Hết hạn mức hôm nay: nạp đơn tạm dừng tới 07:00 sáng mai (giờ Việt Nam).");
    const incoming = list.map(parseIncoming);
    const rejected = incoming.filter((x) => x === null).length;
    const parcels = incoming.filter((x): x is NonNullable<typeof x> => x !== null);
    // Salework: đơn đã xác nhận nhập hoàn thì ô "Mã trả hàng" bị ghi bằng chính MÃ ĐƠN (thấy ở đơn thật 28/12/2026). Đó không phải mã vận đơn:
    // để nguyên thì kiện đã nhận bị nạp thêm một kiện "chưa về" không bao giờ tới.
    if (source === "salework") for (const p of parcels) {
      const own = p.orderId.trim().toUpperCase();
      if (!own || p.returnTrack.trim().toUpperCase() !== own) continue;
      p.returnTrack = "";
      p.trackingCodes = p.trackingCodes.filter((c) => c.trim().toUpperCase() !== own);
    }

    // ứng viên: mọi kiện chung mã đơn / mã vận đơn / mã yêu cầu với lô này (theo thứ tự thêm vào kho)
    const keys = [...new Set(parcels.flatMap(lookupKeys))];
    const rows: Row[] = [];
    for (let i = 0; i < keys.length; i += 90) {
      const chunk = keys.slice(i, i + 90);
      rows.push(...this.db.all<Row>(
        `SELECT DISTINCT p.rowid AS rid, p.data FROM parcel_codes c JOIN parcels p ON p.id = c.parcel_id WHERE c.code IN (${chunk.map(() => "?").join(",")})`, ...chunk));
    }
    const seen = new Set<number>();
    const loaded = rows.filter((r) => !seen.has(Number(r.rid)) && seen.add(Number(r.rid))).sort((a, b) => Number(a.rid) - Number(b.rid))
      .map((r) => JSON.parse(r.data as string) as Parcel);
    const base = new Map(loaded.map((p) => [p.id, p]));
    const main: MOrder[] = loaded.filter((p) => !p.isArchived && !p.isDeleted).map(parcelToOrder);
    const others: OtherEntry[] = loaded.filter((p) => p.isArchived || p.isDeleted)
      .map((p) => ({ order: parcelToOrder(p), where: p.isDeleted ? "deleted" as const : "archive" as const }));

    const { today, year } = vnToday(Date.now());
    const res = applyImport(main, others, parcels, mode, today, year, () => (source === "sheet" ? "s_" : "w_") + crypto.randomUUID().replace(/-/g, ""), kind, true);   // Shopee: một mã đơn = một kiện hoàn, lấy dữ liệu mới nhất (06/12/2026)

    const now = Date.now();
    let written = 0, superseded = 0;
    const save = () => this.ctx.storage.transactionSync(() => {
      const touched = new Map<string, MOrder>();
      for (const o of [...res.updated, ...res.enrichedArchived, ...res.added]) touched.set(o.id, o);
      for (const o of touched.values()) {
        const old = base.get(o.id) ?? null;
        const p = orderToParcel(o, old);
        if (old) {
          const byUser = this.userSetStatus(old.id);
          if (!cancelledNowTracked(old, p, byUser) && !shopeeFulfilledNowKnown(old, p, byUser)) p.status = old.status;
          p.recvDate = old.recvDate;
          const oo = old as unknown as Record<string, unknown>, pp = p as unknown as Record<string, unknown>;
          for (const k of this.cloudEditedFields(old.id)) if (k in oo) pp[k] = oo[k];
          if (!byUser) {
            const next = statusAfterCancel(old, p);
            const reopened = "SELECT 1 AS x FROM audit_log WHERE parcel_id = ? AND action = 'returnReopened' LIMIT 1";
            if (next === ReceiveStatus.notReturned && p.status === ReceiveStatus.notNeeded) this.audit("system", "returnReopened", p.id, { status: p.status }, { status: next });
            // khách đã mở lại một lần: Sheet còn giữ dòng yêu cầu cũ và gửi lại mỗi đêm, không được để dòng cũ đó tắt chờ nhận
            if (next === p.status || next !== ReceiveStatus.notNeeded || !this.db.first<Row>(reopened, p.id)) p.status = next;
          }
        } else p.status = statusAfterCancel(null, p);
        if (!old) { p.importedAt = p.importedAt || vnTime(now); this.writeParcel(p, ""); }
        else if (JSON.stringify(old) !== JSON.stringify(p)) this.writeParcel(p, "");   // xóa dấu bản máy tính: bản gửi lại từ máy tính phải được áp dụng lại
        else continue;
        written++;
      }
      // Salework: thay dòng chờ cũ chưa có mã vận đơn của cùng mã đơn (xóa MỀM, chuyển dữ liệu kho sang dòng mới)
      if (supersedeIds && supersedeIds.size > 0) {
        const active = new Map<string, Parcel>();
        for (const oid of supersedeIds)
          for (const r of this.db.all<Row>("SELECT DISTINCT p.data FROM parcel_codes c JOIN parcels p ON p.id = c.parcel_id WHERE c.code = ? AND p.is_archived = 0 AND p.is_deleted = 0", normalizeForLookup(oid))) {
            const p = JSON.parse(r.data as string) as Parcel;
            active.set(p.id, p);
          }
        const sup = applySupersede([...active.values()], supersedeIds);
        const who = dev?.deviceId ?? "system";
        for (const k of sup.keepersChanged) { this.writeParcel(k); this.audit(who, "salework.supersedeKeep", k.id, null, { status: k.status, recvDate: k.recvDate }); }
        for (const o of sup.filled) { this.writeParcel(o); this.audit(who, "salework.fillTrack", o.id, null, { forwardTrack: o.forwardTrack, returnTrack: o.returnTrack }); }
        for (const { stale, keeper } of sup.merged) {
          stale.isDeleted = true; stale.deletedAt = vnTime(now); stale.deletedFrom = "Salework thay thế";
          this.writeParcel(stale);
          this.audit(who, "salework.supersede", stale.id, null, { replacedBy: keeper.id });
        }
        superseded = sup.merged.length;
        written += sup.keepersChanged.length + sup.filled.length + sup.merged.length;
      }
      for (const a of res.ambiguous)
        this.db.run("INSERT INTO import_issues(at, source, data) VALUES (?,?,?)", now, source, JSON.stringify(a));
      this.db.run("DELETE FROM import_issues WHERE id <= (SELECT MAX(id) FROM import_issues) - 500");
      this.logImport(source, list.length, res.added.length, res.updated.length, res.skippedDeleted, res.ambiguous.length);
      const sig = typeof b.signature === "string" ? b.signature.slice(0, 200) : "";
      this.db.run("INSERT INTO import_state(source, signature, last_run_at) VALUES (?,?,?) ON CONFLICT(source) DO UPDATE SET signature = excluded.signature, last_run_at = excluded.last_run_at", source, sig, now);
      if (dry) throw new DryRun();
    });
    try { save(); } catch (e) { if (!(e instanceof DryRun)) throw e; }
    if (written > 0 && !dry) this.broadcast();
    return json({
      added: res.added.length, updated: res.updated.length, enrichedArchived: res.enrichedArchived.length, written, superseded,
      skippedDeleted: res.skippedDeleted, skippedArchivedUnchanged: res.skippedArchivedUnchanged, ambiguous: res.ambiguous, rejected,
    });
  }

  /** Một dòng lịch sử mỗi lô nhập (giữ 2.000 dòng gần nhất). */
  private logImport(source: string, sent: number, added: number, updated: number, skipped: number, ambiguous: number): void {
    this.db.run("INSERT INTO import_log(at, source, sent, added, updated, skipped, ambiguous) VALUES (?,?,?,?,?,?,?)",
      Date.now(), source, sent, added, updated, skipped, ambiguous);
    this.db.run("DELETE FROM import_log WHERE id <= (SELECT MAX(id) FROM import_log) - 2000");
  }

  /** Lịch sử đồng bộ: các lô cùng nguồn cách nhau < 3 phút gộp thành MỘT lượt (Apps Script gửi theo lô 50). Mới nhất trước. */
  private importLog(): Response {
    const rows = this.db.all<Row>("SELECT at, source, sent, added, updated, skipped, ambiguous FROM import_log ORDER BY id ASC");
    const runs: { source: string; start: number; end: number; batches: number; sent: number; added: number; updated: number; skipped: number; ambiguous: number }[] = [];
    const last = new Map<string, (typeof runs)[number]>();
    for (const r of rows) {
      const at = Number(r.at), src = String(r.source);
      let run = last.get(src);
      if (!run || at - run.end > 180_000) {
        run = { source: src, start: at, end: at, batches: 0, sent: 0, added: 0, updated: 0, skipped: 0, ambiguous: 0 };
        runs.push(run); last.set(src, run);
      }
      run.end = at; run.batches++;
      run.sent += Number(r.sent); run.added += Number(r.added); run.updated += Number(r.updated);
      run.skipped += Number(r.skipped); run.ambiguous += Number(r.ambiguous);
    }
    return json(runs.reverse().slice(0, 200));
  }

  private importIssues(): Response {
    const rows = this.db.all<Row>("SELECT at, source, data FROM import_issues ORDER BY id DESC LIMIT 200");
    return json(rows.map((r) => ({ at: Number(r.at), source: r.source, ...JSON.parse(r.data as string) })));
  }

  private importState(source: string): Response {
    const r = this.db.first<Row>("SELECT signature, last_run_at FROM import_state WHERE source = ?", source);
    const n = Number(this.db.first<Row>("SELECT COUNT(*) AS n FROM parcels")?.n ?? 0);
    return json({ signature: r?.signature ?? "", lastRunAt: r ? Number(r.last_run_at) : 0, parcelCount: n });
  }

  // ===================================================== ảnh
  /** Một phần của tệp lớn; chưa gắn vào đơn nào cho tới khi máy khách gọi `PUT /photos/{id}?...&parts=N&size=S`. */
  private async putPart(req: Request, photoId: string, n: number, dev: Device): Promise<Response> {
    if (!PHOTO_ID.test(photoId) || n >= MAX_PARTS) return fail(422, "invalid", "Phần tệp không hợp lệ.");
    const bytes = await req.arrayBuffer();
    if (bytes.byteLength === 0 || bytes.byteLength > MAX_PART_BYTES) return fail(413, "invalid", "Phần tệp rỗng hoặc quá lớn.");
    await this.env.IMAGES.put(partKey(dev.deviceId, photoId, n), bytes);
    return json({ ok: true });
  }

  /** Đọc các phần theo thứ tự, lấy trước vài phần cho nhanh. Gọi sau khi đã kiểm đủ phần. */
  private partStream(keys: string[]): ReadableStream<Uint8Array> {
    const ahead: Promise<ArrayBuffer | null>[] = [];
    let next = 0;
    const load = () => {
      while (ahead.length < 6 && next < keys.length) {
        const p = this.env.IMAGES.get(keys[next++] as string).then((o) => (o ? o.arrayBuffer() : null));
        p.catch(() => {});   // lỗi được ném lại lúc đọc tới phần này
        ahead.push(p);
      }
    };
    return new ReadableStream<Uint8Array>({
      async pull(c) {
        load();
        const p = ahead.shift();
        if (!p) { c.close(); return; }
        const b = await p;
        if (!b) { c.error(new ApiError(409, "parts_missing", "Tệp gửi lên chưa đủ, gửi lại giúp.")); return; }
        c.enqueue(new Uint8Array(b));
      },
    });
  }

  private async putPhoto(req: Request, url: URL, photoId: string, dev: Device): Promise<Response> {
    if (!PHOTO_ID.test(photoId)) return fail(422, "invalid", "Mã ảnh không hợp lệ.");
    const parcelId = url.searchParams.get("parcelId") ?? "";
    const kind = url.searchParams.get("kind") === "thumb" ? "thumb" : "full";
    const mime = (url.searchParams.get("mime") ?? "image/jpeg").toLowerCase();
    const video = photoId.startsWith(VIDEO_PREFIX) && kind === "full";
    if (video) { if (mime !== "video/mp4" && mime !== "video/quicktime") return fail(422, "invalid", "Chỉ nhận video MP4 hoặc MOV."); }
    else if (mime !== "image/jpeg" && mime !== "image/png" && mime !== "image/webp") return fail(422, "invalid", "Chỉ nhận ảnh JPEG, PNG hoặc WebP.");
    // Chuyển ảnh CŨ lên (công cụ nhập dữ liệu, chỉ chủ cửa hàng): không cần vừa quét, giữ giờ chụp gốc nếu còn trong hạn lưu.
    const legacy = url.searchParams.get("legacy") === "1";
    if (legacy && dev.role !== "owner") return fail(403, "forbidden", "Chỉ chủ cửa hàng mới chuyển được ảnh cũ.");
    // ẢNH KHIẾU NẠI (08/12/2026): chụp màn hình sàn trả lời; máy tính và điện thoại đều dán được, cho đơn đang/đã khiếu nại,
    // mã ảnh bắt đầu "kn-", giữ vĩnh viễn, KHÔNG thay ảnh nhận hàng của đơn.
    const complaint = url.searchParams.get("purpose") === "complaint";
    if (complaint && !photoId.startsWith("kn-")) return fail(422, "invalid", "Ảnh khiếu nại phải có mã bắt đầu bằng kn-.");
    if (!complaint && photoId.startsWith("kn-")) return fail(422, "invalid", "Mã kn- chỉ dành cho ảnh khiếu nại.");
    if (!legacy && !complaint && dev.kind === "pc") return fail(403, "forbidden", "Chỉ điện thoại mới được tải ảnh lên.");
    let takenAt = Date.now();
    if (legacy && url.searchParams.has("takenAt")) {
      const t = Number(url.searchParams.get("takenAt"));
      if (!Number.isFinite(t) || t <= 0) return fail(422, "invalid", "Giờ chụp không hợp lệ.");
      takenAt = Math.min(t, Date.now());   // ảnh cũ: giữ giờ chụp gốc, không giới hạn tuổi (giữ vĩnh viễn)
    }
    const parcel = this.loadParcel(parcelId);
    if (!parcel) return fail(404, "not_found", "Không tìm thấy kiện.");
    const existing = this.db.first<Row>("SELECT device_id, parcel_id, size, deleted_at FROM photos WHERE photo_id = ?", photoId);
    if (existing && existing.parcel_id !== parcelId) return fail(409, "conflict", "Mã ảnh đã thuộc kiện khác.");
    if (complaint && !parcel.complaintStatus && !parcel.extra?.defect) return fail(409, "conflict", "Đơn này chưa khiếu nại hoặc chưa đánh dấu có vấn đề.");
    if (!existing && !legacy && !complaint) {
      const scan = this.db.first<Row>(
        "SELECT at FROM scans WHERE parcel_id = ? AND device_id = ? AND outcome IN ('received','alreadyReceived') ORDER BY at DESC LIMIT 1", parcelId, dev.deviceId);
      if (!scan || Date.now() - Number(scan.at) > SCAN_PHOTO_WINDOW_MS)
        return fail(409, "conflict", "Chỉ lưu ảnh cho kiện vừa được quét xác nhận đúng một kiện bởi chính thiết bị này.");
    }
    if (photoId.startsWith(VIDEO_PREFIX) && !video && !existing) return fail(409, "conflict", "Gửi video trước rồi mới gửi ảnh bìa.");
    let body = req.body, size = Number(req.headers.get("Content-Length") ?? 0), keys: string[] = [];
    if (url.searchParams.has("parts")) {
      const n = Number(url.searchParams.get("parts"));
      size = Number(url.searchParams.get("size"));
      if (!Number.isInteger(n) || n < 1 || n > MAX_PARTS || !Number.isInteger(size) || size <= 0 || kind !== "full") return fail(422, "invalid", "Số phần tệp không hợp lệ.");
      if (size > (video ? MAX_VIDEO_BYTES : MAX_PHOTO_BYTES)) return fail(413, "invalid", video ? VIDEO_TOO_BIG : PHOTO_TOO_BIG);
      keys = Array.from({ length: n }, (_, i) => partKey(dev.deviceId, photoId, i));
      const have = new Map((await this.env.IMAGES.list({ prefix: `u/${dev.deviceId}/${photoId}/` })).objects.map((o) => [o.key, o.size]));
      // máy khách không nhận được câu trả lời lần trước nên gọi lại: tệp đã ghép xong và phần tạm đã xóa
      if (!have.size && existing && Number(existing.deleted_at) === 0 && Number(existing.size) === size) return json({ ok: true, photoId });
      if (keys.some((k) => !have.has(k)) || keys.reduce((a, k) => a + (have.get(k) ?? 0), 0) !== size) return fail(409, "parts_missing", "Tệp gửi lên chưa đủ, gửi lại giúp.");
      body = this.partStream(keys);
    }
    if (video) {
      const res = await this.putVideo(body, size, photoId, parcelId, mime, dev, takenAt, !!existing);
      if (keys.length && res.ok) await this.env.IMAGES.delete(keys);
      return res;
    }
    const bytes = keys.length ? await new Response(body).arrayBuffer() : await req.arrayBuffer();
    if (bytes.byteLength === 0) return fail(422, "invalid", "Ảnh rỗng.");
    if (bytes.byteLength > MAX_PHOTO_BYTES) return fail(413, "invalid", PHOTO_TOO_BIG);
    const sha = [...new Uint8Array(await crypto.subtle.digest("SHA-256", bytes))].map((x) => x.toString(16).padStart(2, "0")).join("");
    await this.env.IMAGES.put(`${kind === "thumb" ? "t" : "p"}/${photoId}`, bytes, { httpMetadata: { contentType: mime } });
    let attached = false;
    this.ctx.storage.transactionSync(() => {
      if (!existing) this.db.run("INSERT INTO photos(photo_id, parcel_id, device_id, mime, size, thumb_size, taken_at, keep) VALUES (?,?,?,?,?,?,?,?)",
        photoId, parcelId, dev.deviceId, mime, kind === "full" ? bytes.byteLength : 0, kind === "thumb" ? bytes.byteLength : 0, takenAt, legacy || complaint ? 1 : 0);
      else if (photoId.startsWith(VIDEO_PREFIX)) this.db.run("UPDATE photos SET thumb_size = ? WHERE photo_id = ?", bytes.byteLength, photoId);   // ảnh bìa: giữ loại tệp là video
      else this.db.run(kind === "full" ? "UPDATE photos SET size = ?, mime = ?, deleted_at = 0 WHERE photo_id = ?" : "UPDATE photos SET thumb_size = ?, mime = ?, deleted_at = 0 WHERE photo_id = ?", bytes.byteLength, mime, photoId);
      // ảnh cũ: chỉ gắn khi kiện chưa có ảnh HOẶC đang trỏ mã ảnh của máy tính (không có trên cloud, vd. "ph-..."); không đè ảnh cloud đang gắn
      const fresh = this.loadParcel(parcelId) ?? parcel;
      const attachLegacy = fresh.photoId === "" || !this.db.first<Row>("SELECT 1 AS x FROM photos WHERE photo_id = ? AND deleted_at = 0", fresh.photoId);
      if (kind === "full" && !complaint && fresh.photoId !== photoId && (!legacy || attachLegacy)) {
        const before = fresh.photoId;
        fresh.photoId = photoId;
        this.writeParcel(fresh);
        this.audit(dev.deviceId, "photo.attach", parcelId, { photoId: before }, { photoId });
        attached = true;
      }
    });
    // chỉ báo các máy khi đơn thật sự đổi (ảnh gắn vào đơn); ảnh thêm không đổi đơn thì không báo
    // (chuyển hàng nghìn ảnh cũ từng làm máy tính/điện thoại đồng bộ liên tục, nhấp nháy - 26/11/2026)
    if (complaint && kind === "full" && !existing) this.audit(dev.deviceId, "complaint.photo", parcelId, {}, { photoId });
    if (attached) this.broadcast();
    if (keys.length) await this.env.IMAGES.delete(keys);
    return json({ ok: true, photoId, sha256: sha });
  }

  /** Video khiếu nại: chuyển thẳng vào kho, không đọc hết vào bộ nhớ. */
  private async putVideo(body: ReadableStream | null, size: number, photoId: string, parcelId: string, mime: string, dev: Device, takenAt: number, existing: boolean): Promise<Response> {
    if (!body || !Number.isInteger(size) || size <= 0) return fail(422, "invalid", "Video rỗng.");
    if (size > MAX_VIDEO_BYTES) return fail(413, "invalid", VIDEO_TOO_BIG);
    const fixed = new FixedLengthStream(size);
    const pipe = body.pipeTo(fixed.writable);
    await Promise.all([pipe, this.env.IMAGES.put(`p/${photoId}`, fixed.readable, { httpMetadata: { contentType: mime } })]);
    if (existing) this.db.run("UPDATE photos SET size = ?, mime = ?, deleted_at = 0 WHERE photo_id = ?", size, mime, photoId);
    else {
      this.db.run("INSERT INTO photos(photo_id, parcel_id, device_id, mime, size, thumb_size, taken_at, keep) VALUES (?,?,?,?,?,0,?,0)", photoId, parcelId, dev.deviceId, mime, size, takenAt);
      this.audit(dev.deviceId, "complaint.video", parcelId, {}, { photoId });
    }
    return json({ ok: true, photoId });
  }

  private async getPhoto(url: URL, photoId: string): Promise<Response> {
    const row = this.db.first<Row>("SELECT mime, deleted_at FROM photos WHERE photo_id = ?", photoId);
    if (!row) return fail(404, "not_found", "Không thấy ảnh.");
    if (Number(row.deleted_at) > 0) return fail(410, "gone", photoId.startsWith(VIDEO_PREFIX) ? `Video đã hết hạn lưu (tự xóa sau ${VIDEO_RETENTION_DAYS} ngày).` : "Ảnh đã hết hạn lưu (tự xóa sau 90 ngày).");
    const wantThumb = url.searchParams.get("size") === "thumb";
    let obj = wantThumb ? await this.env.IMAGES.get(`t/${photoId}`) : null;
    if (!obj && wantThumb && photoId.startsWith(VIDEO_PREFIX)) return fail(404, "not_found", "Video này không có ảnh bìa.");   // đừng trả cả video thay ảnh bìa
    if (!obj) obj = await this.env.IMAGES.get(`p/${photoId}`);
    if (!obj) return fail(404, "not_found", "Không thấy tệp ảnh.");
    return new Response(obj.body, { headers: { "Content-Type": wantThumb ? obj.httpMetadata?.contentType ?? "image/jpeg" : String(row.mime), "Cache-Control": "private, max-age=2592000" } });
  }

  /** Bản app cũ không biết video (sẽ mở nhầm thành ảnh), nên chỉ kèm video khi máy gọi xin `video=1`. */
  private parcelPhotos(parcelId: string, withVideo: boolean): Response {
    const rows = this.db.all<Row>(
      `SELECT p.photo_id, p.taken_at, p.deleted_at, d.name FROM photos p LEFT JOIN devices d ON d.device_id = p.device_id
       WHERE p.parcel_id = ? ORDER BY p.taken_at DESC`, parcelId);
    return json(rows.filter((r) => withVideo || !String(r.photo_id).startsWith(VIDEO_PREFIX)).map((r) => ({ photoId: r.photo_id, takenAt: r.taken_at, deviceName: r.name ?? "", expired: Number(r.deleted_at) > 0 })));
  }

  /** Lịch sử sửa của một kiện (nhật ký trước/sau), mới nhất trước, tối đa 200 dòng. */
  private parcelHistory(parcelId: string): Response {
    const rows = this.db.all<Row>(
      `SELECT a.at, a.action, a.before, a.after, COALESCE(d.name, a.device_id) AS who FROM audit_log a
       LEFT JOIN devices d ON d.device_id = a.device_id WHERE a.parcel_id = ? ORDER BY a.id DESC LIMIT 200`, parcelId);
    return json(rows.map((r) => ({ at: r.at, action: r.action, deviceName: r.who, before: JSON.parse(r.before as string), after: JSON.parse(r.after as string) })));
  }

  // ===================================================== cổng AI (khóa Groq/Gemini chỉ nằm trên cloud)
  private aiLimit(): number { return Math.max(1, Number(this.env.AI_DAILY_LIMIT) || 3000); }

  private aiUsedToday(): number {
    return this.meta("ai_day") === this.dayKey() ? Number(this.meta("ai_n") ?? 0) : 0;
  }

  private aiStatus(): Response {
    const cfg = this.aiConfig();
    return json({
      xkiro: !!this.env.XKIRO_API_KEY, groq: !!this.env.GROQ_API_KEY, gemini: !!this.env.GEMINI_API_KEY, nvidia: !!this.env.NVIDIA_API_KEY, cloudflare: !!this.workersAiBinding(),
      usedToday: this.aiUsedToday(), dailyLimit: this.aiLimit(),
      // cấu hình chung: app mới làm theo (thứ tự dự phòng, mô hình, thời gian chờ); app cũ bỏ qua các trường này
      order: cfg.order, models: cfg.models, timeoutSec: cfg.timeoutSec,
    });
  }

  /** Cấu hình AI chung (meta "ai_config"); chưa đặt hoặc hỏng thì dùng mặc định. */
  private aiConfig(): AiConfig {
    const raw = this.meta("ai_config");
    if (!raw) return DEFAULT_AI_CONFIG;
    try { const c = parseAiConfig(JSON.parse(raw)); return typeof c === "string" ? DEFAULT_AI_CONFIG : c; } catch { return DEFAULT_AI_CONFIG; }
  }

  private putAiConfig(b: Record<string, unknown>): Response {
    const c = parseAiConfig(b, this.aiConfig());
    if (typeof c === "string") return fail(422, "invalid", c);
    this.setMeta("ai_config", JSON.stringify(c));
    return json(c);
  }

  /**
   * Chuyển tiếp yêu cầu kiểu OpenAI tới Groq/Gemini bằng khóa của cloud. Máy khách dùng NGUYÊN logic gọi AI hiện có, chỉ đổi địa chỉ gốc
   * sang `/v1/ai/<nhà-cung-cấp>` và dùng token thiết bị thay cho khóa API. Không ghi lại nội dung hỏi/đáp (chỉ đếm số lần gọi trong ngày).
   */
  private async aiProxy(req: Request, provider: AiProvider): Promise<Response> {
    const key = provider === "xkiro" ? this.env.XKIRO_API_KEY : provider === "groq" ? this.env.GROQ_API_KEY : provider === "gemini" ? this.env.GEMINI_API_KEY
      : provider === "nvidia" ? this.env.NVIDIA_API_KEY : (this.workersAiBinding() ? "binding" : undefined);
    if (!key) return fail(503, "ai_not_configured", "Chưa cấu hình khóa AI trên cloud (chủ cửa hàng đặt khóa bằng wrangler secret put).");
    if (this.aiUsedToday() >= this.aiLimit())
      return fail(429, "ai_quota", "Hôm nay đã dùng hết số lượt hỏi AI cho cả cửa hàng. Thử lại sau 07:00 sáng mai (giờ Việt Nam).");
    if (this.quotaSnapshot(false).level === "stop") return fail(429, "quota_exceeded", "Hết hạn mức cloud hôm nay, tạm dừng hỏi AI.");
    const body = await req.arrayBuffer();
    if (body.byteLength === 0 || body.byteLength > 1_000_000) return fail(422, "invalid", "Nội dung gửi AI rỗng hoặc quá lớn.");
    this.setMeta("ai_day", this.dayKey());
    this.setMeta("ai_n", String(this.aiUsedToday() + 1));
    if (provider === "cloudflare") return this.workersAi(body);
    const base = AI_BASE[provider];
    let up: Response;
    try {
      up = await fetch(`${base}/chat/completions`, {
        method: "POST", body, signal: AbortSignal.timeout(90_000),
        headers: { "Content-Type": "application/json", Authorization: `Bearer ${key}` },
      });
    } catch {
      return fail(503, "unavailable", "Không kết nối được tới nhà cung cấp AI. Thử lại sau.");
    }
    const headers = new Headers({ "Content-Type": up.headers.get("Content-Type") ?? "application/json" });
    const ra = up.headers.get("Retry-After");
    if (ra) headers.set("Retry-After", ra);
    return new Response(up.body, { status: up.status, headers });
  }

  /** Binding Workers AI (AI_OFF=1 khi chạy thử cục bộ: không gọi Workers AI thật). */
  private workersAiBinding(): Ai | undefined { return this.env.AI_OFF === "1" ? undefined : this.env.AI; }

  /** Workers AI gắn thẳng vào Worker (binding AI): đổi chuẩn OpenAI <-> Workers AI (src/workersai.ts). */
  private async workersAi(body: ArrayBuffer): Promise<Response> {
    let req: Record<string, unknown>;
    try { req = JSON.parse(new TextDecoder().decode(body)) as Record<string, unknown>; }
    catch { return fail(422, "invalid", "Nội dung gửi AI không phải JSON."); }
    const call = toWorkersAi(req);
    const ai = this.workersAiBinding()!;
    try {
      // mô hình hiểu thẳng chuẩn OpenAI (tin "tool", tool_calls): gửi nguyên văn để không mất ngữ cảnh gọi công cụ
      const native: Record<string, unknown> = { messages: req.messages };
      for (const k of ["tools", "tool_choice", "temperature", "max_tokens"]) if (req[k] !== undefined) native[k] = req[k];
      let out: unknown;
      try { out = await ai.run(call.model as Parameters<Ai["run"]>[0], native as never); }
      catch (e) {
        if (workersAiErrorStatus(e) === 429) throw e;
        out = await ai.run(call.model as Parameters<Ai["run"]>[0], call.input as never);   // mô hình cũ: dạng riêng của Workers AI
      }
      return json(fromWorkersAi(call.model, out));
    } catch (e) {
      const status = workersAiErrorStatus(e);
      return new Response(JSON.stringify({ error: { message: "Workers AI: " + String((e as Error)?.message ?? e).slice(0, 300) } }),
        { status, headers: { "Content-Type": "application/json" } });
    }
  }

  // ===================================================== thời gian thực
  private async upgradeWs(req: Request, url: URL): Promise<Response> {
    if (req.headers.get("Upgrade") !== "websocket") return fail(426, "invalid", "Cần nâng cấp WebSocket.");
    const dev = this.deviceByToken(url.searchParams.get("token") ?? "");
    const pair = new WebSocketPair();
    this.ctx.acceptWebSocket(pair[1], [dev.deviceId]);
    pair[1].send(JSON.stringify({ t: "rev", rev: this.currentRev() }));
    return new Response(null, { status: 101, webSocket: pair[0] });
  }

  webSocketMessage(_ws: WebSocket, _message: string | ArrayBuffer): void { /* ping/pong do auto-response xử lý */ }
  webSocketClose(ws: WebSocket, code: number): void { try { ws.close(code, "bye"); } catch { /* đã đóng */ } }

  private broadcast(): void {
    const msg = JSON.stringify({ t: "rev", rev: this.currentRev() });
    for (const ws of this.ctx.getWebSockets()) { try { ws.send(msg); } catch { /* socket hỏng */ } }
  }

  // ===================================================== hạn mức
  private dayKey(): string { return new Date().toISOString().slice(0, 10); }

  private countRequest(): void {
    this.pendingReq++;
    const now = Date.now();
    if (this.hardStopDay === this.dayKey()) return;   // đang bị chặn ghi: đừng ghi bảng hạn mức
    // cloud ngủ sau khoảng 10 giây rảnh là mất phần chưa ghi: việc đọc nhiều phải ghi ngay (31/12/2026: hụt hơn 1 triệu lượt, app báo 78% mà Cloudflare đã khóa)
    if (this.pendingReq >= 10 || now - this.lastFlush > 60_000 || this.db.rowsRead - this.flushedRead >= 200 || this.db.rowsWritten - this.flushedWritten >= 20) {
      try { this.flushQuota(); } catch (e) { if (isWriteQuotaError(e)) this.hardStopDay = this.dayKey(); else throw e; }
    }
  }

  /** Ghi phần đọc / ghi vừa phát sinh vào tên việc. Hai việc chạy xen kẽ có thể lẫn nhau chút ít, tổng thì luôn đúng. */
  private tally(label: string): void {
    const t = this.usage.get(label) ?? [0, 0, 0];
    this.usage.set(label, [t[0] + 1, t[1] + this.db.rowsRead - this.talliedRead, t[2] + this.db.rowsWritten - this.talliedWritten]);
    this.talliedRead = this.db.rowsRead; this.talliedWritten = this.db.rowsWritten;
  }

  /** Hôm nay việc nào tốn bao nhiêu: tên -> [số lần, lượt đọc, lượt ghi]. */
  private usageToday(): Record<string, [number, number, number]> {
    const saved = JSON.parse(this.meta("usage") ?? "null") as { day: string; by: Record<string, [number, number, number]> } | null;
    const by = saved?.day === this.dayKey() ? saved.by : {};
    for (const [k, v] of this.usage) { const o = by[k] ?? [0, 0, 0]; by[k] = [o[0] + v[0], o[1] + v[1], o[2] + v[2]]; }
    return by;
  }

  private flushQuota(): void {
    const day = this.dayKey();
    if (this.usage.size > 0) {
      this.setMeta("usage", JSON.stringify({ day, by: this.usageToday() }));
      this.usage.clear();
    }
    const w = this.db.rowsWritten - this.flushedWritten, r = this.db.rowsRead - this.flushedRead;
    // ghi chính bảng hạn mức cũng tốn khoảng 2 hàng ghi
    this.db.run(`INSERT INTO quota(day, requests, rows_written, rows_read) VALUES (?,?,?,?)
      ON CONFLICT(day) DO UPDATE SET requests = requests + excluded.requests, rows_written = rows_written + excluded.rows_written, rows_read = rows_read + excluded.rows_read`,
      day, this.pendingReq, w + 2, r);
    this.flushedWritten = this.db.rowsWritten; this.flushedRead = this.db.rowsRead;
    this.pendingReq = 0; this.lastFlush = Date.now();
  }

  private quotaSnapshot(flush: boolean): Record<string, unknown> & { level: string; scanStop: boolean } {
    const day = this.dayKey();
    if (flush && this.hardStopDay !== day) {
      try { this.flushQuota(); } catch (e) { if (isWriteQuotaError(e)) this.hardStopDay = day; else throw e; }
    }
    const row = this.db.first<Row>("SELECT requests, rows_written, rows_read FROM quota WHERE day = ?", day);
    const requests = Number(row?.requests ?? 0) + this.pendingReq;
    const written = Number(row?.rows_written ?? 0) + (this.db.rowsWritten - this.flushedWritten);
    const read = Number(row?.rows_read ?? 0) + (this.db.rowsRead - this.flushedRead);
    const frac = Math.max(requests / LIMITS.requests, written / LIMITS.rowsWritten, read / LIMITS.rowsRead);
    // Bộ đếm của ta THẤP hơn số Cloudflare tính (đo 26/11/2026: ta đếm 88.900 khi Cloudflare đã chặn ở 100.000 — Cloudflare tính cả ghi chỉ mục).
    // Chạm trần thật thì Cloudflare chặn cả ĐỌC tới 07:00 VN => dừng nhập/sửa từ 75%, cảnh báo từ 50%; quét nhận hàng vẫn chạy tới đó.
    const level = this.hardStopDay === day || frac >= 0.75 ? "stop" : frac >= 0.5 ? "warn" : "ok";
    return {
      day, requests: { used: requests, limit: LIMITS.requests }, rowsWritten: { used: written, limit: LIMITS.rowsWritten },
      rowsRead: { used: read, limit: LIMITS.rowsRead }, level, scanStop: this.hardStopDay === day || frac >= 0.9,
      ...(flush && this.hardStopDay !== day ? { byTask: this.usageToday() } : {}),
    };
  }

  // ===================================================== dọn định kỳ (Cron)
  /**
   * Gợi ý AI theo khung giờ làm việc (cron: 8:00, 10:30, 13:30, 16:30, 19:00, 21:00 giờ Việt Nam). Số liệu tổng hợp, không dữ liệu khách.
   * Thứ tự: Workers AI trong Worker -> Groq -> bản viết theo quy tắc. Luôn lưu một bản (không bỏ lượt).
   */
  async runDigest(): Promise<{ id: number; at: number; slot: string; text: string; byAi: boolean }> {
    this.tally("khác");
    try { return await this.makeDigest(); } finally { this.endJob("gợi ý AI"); }
  }

  private async makeDigest(): Promise<{ id: number; at: number; slot: string; text: string; byAi: boolean }> {
    const now = Date.now();
    // đơn đang dùng + đơn ĐÃ LƯU TRỮ còn khiếu nại đang xử lý / đang theo dõi (để nhắc)
    const parcels = this.db.all<Row>(`SELECT data FROM parcels WHERE is_deleted = 0 AND (is_archived = 0
      OR data LIKE '%"complaintStatus":"Đang xử lý"%' OR data LIKE '%"isWatchlist":true%')`).map((r) => JSON.parse(r.data as string) as Parcel);
    const amb = Number(this.db.first<Row>("SELECT COUNT(*) AS n FROM import_issues WHERE at > ?", now - DAY_MS)?.n ?? 0);
    const stats = buildStats(parcels, now, amb);
    let text = "", byAi = false;
    const canAi = this.aiUsedToday() < this.aiLimit() && this.quotaSnapshot(false).level !== "stop";
    if (canAi) {
      const messages = digestMessages(stats);
      const ai = this.workersAiBinding();
      if (ai) {
        try { text = answerText(fromWorkersAi("@cf/openai/gpt-oss-120b", await ai.run("@cf/openai/gpt-oss-120b" as Parameters<Ai["run"]>[0], { messages } as never))); }
        catch { text = ""; }
      }
      if (!text && this.env.GROQ_API_KEY) {
        try {
          const r = await fetch("https://api.groq.com/openai/v1/chat/completions", {
            method: "POST", signal: AbortSignal.timeout(30_000),
            headers: { "Content-Type": "application/json", Authorization: `Bearer ${this.env.GROQ_API_KEY}` },
            body: JSON.stringify({ model: "openai/gpt-oss-120b", messages }),
          });
          if (r.ok) text = answerText(await r.json());
        } catch { text = ""; }
      }
      if (text) { byAi = true; this.setMeta("ai_day", this.dayKey()); this.setMeta("ai_n", String(this.aiUsedToday() + 1)); }
    }
    if (!text) text = ruleText(stats);
    this.db.run("INSERT INTO ai_digest(at, slot, text, by_ai, stats) VALUES (?,?,?,?,?)", now, stats.slot, text, byAi ? 1 : 0, JSON.stringify(stats));
    this.db.run("DELETE FROM ai_digest WHERE id NOT IN (SELECT id FROM ai_digest ORDER BY id DESC LIMIT 200)");
    const id = Number(this.db.first<Row>("SELECT MAX(id) AS id FROM ai_digest")?.id ?? 0);
    return { id, at: now, slot: stats.slot, text, byAi };
  }

  /** Các bản gợi ý gần nhất (mới nhất trước). Máy nào đã ghép cũng xem được. */
  private listDigests(url: URL): Response {
    const limit = Math.min(50, Math.max(1, Number(url.searchParams.get("limit")) || 12));
    const rows = this.db.all<Row>("SELECT id, at, slot, text, by_ai FROM ai_digest ORDER BY id DESC LIMIT ?", limit);
    return json(rows.map((r) => ({ id: Number(r.id), at: Number(r.at), slot: r.slot, text: r.text, byAi: !!r.by_ai })));
  }

  async cleanup(): Promise<{ photosExpired: number; opsPurged: number }> {
    const days = Math.max(1, Number(this.env.PHOTO_RETENTION_DAYS) || 90);
    const cutoff = Date.now() - days * DAY_MS;
    const old = this.db.all<Row>("SELECT photo_id, parcel_id FROM photos WHERE deleted_at = 0 AND keep = 0 AND taken_at < ? LIMIT 200", cutoff);
    const oldVideo = this.db.all<Row>("SELECT photo_id, parcel_id FROM photos WHERE photo_id >= 'kn-video-' AND photo_id < 'kn-video.' AND deleted_at = 0 AND taken_at >= ? AND taken_at < ? LIMIT 50",
      cutoff, Date.now() - VIDEO_RETENTION_DAYS * DAY_MS);
    old.push(...oldVideo);
    let expiredAttached = false;
    for (const p of old) {
      await this.env.IMAGES.delete([`p/${p.photo_id}`, `t/${p.photo_id}`]);
      this.db.run("UPDATE photos SET deleted_at = ? WHERE photo_id = ?", Date.now(), p.photo_id as string);
      this.audit("system", "photo.expire", p.parcel_id as string, { photoId: p.photo_id }, null);
      const parcel = this.loadParcel(p.parcel_id as string);
      if (parcel && parcel.photoId === p.photo_id) { parcel.photoId = ""; this.writeParcel(parcel); expiredAttached = true; }
    }
    if (expiredAttached) this.broadcast();
    const parts = await this.env.IMAGES.list({ prefix: "u/", limit: 1000 });
    const stale = parts.objects.filter((o) => o.uploaded.getTime() < Date.now() - DAY_MS).map((o) => o.key);
    if (stale.length) await this.env.IMAGES.delete(stale);
    const purged = this.db.run("DELETE FROM ops_done WHERE at < ?", Date.now() - 7 * DAY_MS);
    this.flushQuota();
    return { photosExpired: old.length, opsPurged: purged };
  }
}

/** Chuẩn hóa mã để tra bảng `parcel_codes` (giống `normalize` của lõi). */
function normalizeForLookup(code: string): string {
  return code.replace(/[\s​﻿]+/gu, "").toUpperCase();
}

function diffOf(before: Parcel, after: Parcel, side: "before" | "after"): Record<string, unknown> {
  const out: Record<string, unknown> = {};
  const b = before as unknown as Record<string, unknown>, a = after as unknown as Record<string, unknown>;
  for (const k of Object.keys(a)) if (JSON.stringify(b[k]) !== JSON.stringify(a[k])) out[k] = side === "before" ? b[k] : a[k];
  return out;
}

/**
 * Ngoại lệ DUY NHẤT nhập được đổi trạng thái kho (quyết định chủ dự án 26/11/2026: đơn "Hủy sau chuẩn bị" có hàng về):
 * đơn hủy đang "Không cần nhận" chỉ vì lúc nhập chưa có mã vận đơn, nay có mã -> chuyển sang chờ nhận. Người dùng đã tự đặt trạng thái thì không đụng.
 */
function cancelledNowTracked(existing: Parcel, incoming: Parcel, userSetStatus: boolean): boolean {
  return !userSetStatus && existing.status === ReceiveStatus.notNeeded && incoming.orderType === "Đơn hủy" &&
    (incoming.status === "Chưa trả" || incoming.status === "Chưa về") &&
    ((incoming.trackingCodes ?? []).length > 0 || !!incoming.track || !!incoming.returnTrack);
}

/**
 * Đơn trả hàng Shopee mà khách / Shopee đã HUỶ yêu cầu trả, chưa có mã vận đơn hoàn: khách giữ hàng, không có gì để nhận (31/12/2026: 0/198 kiện
 * loại này từng về). Chỉ đúng hai trạng thái này: "Giao không thành công" ghi "Đã huỷ" thì hàng VẪN về; TikTok "Khách đã hủy yêu cầu" cũng có kiện về.
 */
function returnCancelled(p: Parcel): boolean {
  const st = p.platformStatus.normalize("NFC").trim().toLowerCase().replace("hủy", "huỷ");
  return p.platform === "Shopee" && p.orderType === "Trả hàng/Hoàn tiền" && !p.returnTrack.trim() && (st === "khách huỷ" || st === "huỷ trả");
}

/** Trạng thái kho sau khi biết yêu cầu trả bị huỷ; khách mở lại yêu cầu thì chờ nhận lại. Người gọi tự bỏ qua đơn người dùng đã đặt trạng thái. */
function statusAfterCancel(old: Parcel | null, p: Parcel): string {
  if (returnCancelled(p)) return p.status === ReceiveStatus.notReturned || p.status === ReceiveStatus.notYetArrived ? ReceiveStatus.notNeeded : p.status;
  if (old && p.status === ReceiveStatus.notNeeded && returnCancelled(old) && !isShopeeFulfilled(String(p.extra.forwardCarrier ?? ""))) return ReceiveStatus.notReturned;
  return p.status;
}

/** Ngoại lệ thứ hai (chủ dự án 27/12/2026): đơn đang chờ nhận mà lần nhập này cho biết là "Shopee Xử Lý" -> không phải nhận. */
function shopeeFulfilledNowKnown(existing: Parcel, incoming: Parcel, userSetStatus: boolean): boolean {
  return !userSetStatus && (existing.status === ReceiveStatus.notReturned || existing.status === ReceiveStatus.notYetArrived) &&
    incoming.status === ReceiveStatus.notNeeded && isShopeeFulfilled(String(incoming.extra.forwardCarrier ?? ""));
}

function unionCodes(a: string[] | undefined, b: string[] | undefined): string[] {
  const out: string[] = [];
  for (const c of [...(a ?? []), ...(b ?? [])]) if (c && !out.includes(c)) out.push(c);
  return out;
}

/** Trường do người dùng sửa trên cloud không bị nhập đè (cloud/API.md mục 7). */
/**
 * Gộp các dòng sản phẩm thực chất là MỘT món (tên ngắn từ Sheet + tên dài Premium từ Excel, dòng có SKU + dòng không SKU...) bằng bộ gộp chung của lõi.
 * Đơn ngoài sàn bỏ qua (dòng do người nhập, có thể giống hệt nhau mà vẫn là 2 cái); `anyPlatform` dùng cho lệnh dọn tay. Trả true nếu có đổi.
 */
function mergeSameProductItems(p: Parcel, anyPlatform = false): boolean {
  if (p.items.length < 2 || (!anyPlatform && isOffPlatform(p.platform))) return false;
  const merged = mergeDuplicateItems(p.items.map((i) => ({ product: i.product, color: i.color, size: i.size, qty: i.qty, returnedQty: i.returnedQty, sku: i.sku ?? null, skuId: i.skuId ?? null, importPrices: null })));
  if (merged.length >= p.items.length) return false;
  p.items = merged.map((i) => {
    const it: Parcel["items"][number] = { product: i.product, color: i.color, size: i.size, qty: i.qty, returnedQty: i.returnedQty };
    if (i.sku) it.sku = i.sku;
    if (i.skuId) it.skuId = i.skuId;
    return it;
  });
  return true;
}

function mergeImport(existing: Parcel, incoming: Parcel, edited: ReadonlySet<string> = new Set(), userSetStatus = false): Parcel {
  const m: Parcel = { ...incoming };
  const cancelReady = cancelledNowTracked(existing, incoming, userSetStatus);
  // rà lỗi 26/11/2026: trạng thái kho + ngày nhận CHỈ đổi bằng quét / đổi trạng thái trên cloud. Nhập file không bao giờ nhận kiện
  // (từng có kiện thành "Hàng đã trả" không ngày nhận do máy tính gộp theo mã đơn) và không trả kiện đã đổi về trạng thái cũ.
  m.status = cancelReady ? incoming.status : existing.status;
  copyComplaint(existing, m);   // khiếu nại do người dùng đặt: nhập file không bao giờ đổi/xóa
  m.recvDate = existing.recvDate;
  // ô người dùng đã sửa trên cloud: giữ, nhập không đè
  const ex = existing as unknown as Record<string, unknown>, mm = m as unknown as Record<string, unknown>;
  for (const k of edited) if (k in ex) mm[k] = ex[k];
  // mã vận đơn lịch sử: gộp, không thay (quy tắc 4)
  m.trackingCodes = unionCodes(existing.trackingCodes, incoming.trackingCodes);
  m.scanAliases = unionCodes(existing.scanAliases, incoming.scanAliases);
  m.userNote = existing.userNote;
  m.isWatchlist = existing.isWatchlist;
  m.watchlistReason = existing.watchlistReason;
  if (existing.photoId) m.photoId = existing.photoId;
  m.isArchived = existing.isArchived; m.archivedAt = existing.archivedAt;
  m.isDeleted = existing.isDeleted; m.deletedAt = existing.deletedAt; m.deletedFrom = existing.deletedFrom;
  if (existing.status === ReceiveStatus.received) { m.status = existing.status; m.recvDate = existing.recvDate; }
  return m;
}

/** Nhà cung cấp AI của cổng AI (đều theo chuẩn OpenAI). Dự phòng: Groq -> Google -> NVIDIA NIM -> Cloudflare Workers AI (chủ dự án 26/11/2026). */
type AiProvider = "xkiro" | "groq" | "gemini" | "nvidia" | "cloudflare";
const AI_BASE: Record<Exclude<AiProvider, "cloudflare">, string> = {
  xkiro: "https://api.xkiro.com/v1",
  groq: "https://api.groq.com/openai/v1",
  gemini: "https://generativelanguage.googleapis.com/v1beta/openai",
  nvidia: "https://integrate.api.nvidia.com/v1",
};
