/**
 * Lấy danh sách đơn "Đang chờ hoàn" kênh Tiktok từ Salework khi máy tính tắt (chủ dự án duyệt 28/12/2026).
 *
 * Nút "Xuất excel > Theo bộ lọc" trên trang Đơn hoàn chỉ gọi MỘT lệnh đọc (`getOrdersReturn`) rồi tự dựng file trong trình duyệt,
 * nên cloud gọi thẳng lệnh đó, không cần trình duyệt. Chỉ dùng đúng các lệnh ĐỌC dưới đây: không bao giờ gọi lệnh cập nhật / nhập hoàn kho.
 * Dữ liệu người mua (tên, số điện thoại, địa chỉ, ghi chú giao hàng) bị bỏ ngay khi đọc xong, không trả ra và không lưu.
 */
export interface SaleworkCreds { company: string; user: string; pass: string }

export interface SaleworkItem { name: string; qty: number; price: number }
export interface SaleworkOrder {
  code: string; channel: string; state: string; track: string; returnTrack: string; carrier: string; shop: string; reason: string;
  createdAt: string; returnedDate: string; returnSuccess: string; total: number | null; paid: number | null;
  /** Cột "Loại đơn hoàn": Trả hàng hoàn tiền / Trả hàng hoàn tiền - Một phần / Bom hàng. */
  kind: string; partial: boolean;
  packedBy: string; packedAt: string;
  items: SaleworkItem[]; swItems: { code: string; qty: number; price: number }[];
}
/** `requests`: đơn hoàn MỘT PHẦN -> các yêu cầu hoàn của đơn đó (món khách thật sự trả). Tra không được thì không có khóa. */
export interface SaleworkResult { orders: SaleworkOrder[]; pages: number; complete: boolean; requests: Record<string, TiktokRequest[]> }

/** Lỗi có tên bước, để biết hỏng ở đâu. `refused` = Salework từ chối tài khoản/mật khẩu: KHÔNG được tự thử lại (tránh khóa tài khoản). */
export class SaleworkError extends Error {
  constructor(readonly step: "login" | "session" | "company" | "orders", message: string, readonly refused = false) { super(message); }
}

type Fetch = (url: string, init?: RequestInit) => Promise<Response>;
const LOGIN = "https://salework.net/login";
const STOCK = "https://stock.salework.net";
const PAGE = 100, MAX_PAGES = 20, MAX_PARTIAL = 12, DAYS = 25, TIMEOUT_MS = 40_000;

/** Chỉ gửi cookie đăng nhập tới salework.net qua https. */
function trusted(url: URL): boolean {
  return url.protocol === "https:" && (url.hostname === "salework.net" || url.hostname.endsWith(".salework.net"));
}

class Jar {
  private items: { name: string; value: string; domain: string; hostOnly: boolean }[] = [];
  take(res: Response, url: URL): void {
    for (const line of res.headers.getSetCookie()) {
      const [pair = "", ...attrs] = line.split(";");
      const eq = pair.indexOf("=");
      if (eq < 1) continue;
      const name = pair.slice(0, eq).trim(), value = pair.slice(eq + 1).trim();
      const attr = (k: string) => attrs.map((a) => a.trim()).find((a) => a.toLowerCase().startsWith(k + "="))?.slice(k.length + 1);
      const wanted = attr("domain")?.replace(/^\./, "").toLowerCase();
      const domain = wanted && (url.hostname === wanted || url.hostname.endsWith("." + wanted)) ? wanted : url.hostname;
      this.items = this.items.filter((c) => !(c.name === name && c.domain === domain));
      const expires = attr("expires");
      if (attr("max-age") === "0" || (expires && Date.parse(expires) < Date.now())) continue;
      this.items.push({ name, value, domain, hostOnly: !wanted });
    }
  }
  header(url: URL): string {
    return this.items.filter((c) => url.hostname === c.domain || (!c.hostOnly && url.hostname.endsWith("." + c.domain)))
      .map((c) => `${c.name}=${c.value}`).join("; ");
  }
}

const str = (v: unknown): string => (typeof v === "string" ? v : typeof v === "number" ? String(v) : "").trim();
const num = (v: unknown): number => { const n = Number(v); return Number.isFinite(n) ? n : 0; };
const money = (v: unknown): number | null => (v === null || v === undefined || v === "" || !Number.isFinite(Number(v)) ? null : Number(v));
const obj = (v: unknown): Record<string, unknown> => (v && typeof v === "object" && !Array.isArray(v) ? v as Record<string, unknown> : {});
const list = (v: unknown): Record<string, unknown>[] => (Array.isArray(v) ? v.map(obj) : []);

/**
 * Người quét xác nhận đóng gói (chủ dự án yêu cầu 30/12/2026). Quét đóng gói đổi đơn sang "CHỜ GỬI HÀNG", ghi chú "Đóng xong hàng", `userId` = tài khoản người quét.
 * Quét lại nhiều lần thì lấy lần cuối. Tên dạng "cửa hàng/nhân viên" hoặc email chỉ giữ phần tên.
 */
export function packScan(raw: unknown): { packedBy: string; packedAt: string } {
  const scans = list(obj(raw).historyState).filter((h) => str(h.state).normalize("NFC") === "CHỜ GỬI HÀNG" && str(h.note).normalize("NFC").startsWith("Đóng xong hàng"));
  const last = scans.reduce<Record<string, unknown> | null>((a, b) => (a && (Date.parse(str(a.updatedAt)) || 0) > (Date.parse(str(b.updatedAt)) || 0) ? a : b), null);
  if (!last) return { packedBy: "", packedAt: "" };
  return { packedBy: (str(last.userId).split("/").pop() ?? "").split("@")[0]!.trim().slice(0, 60), packedAt: str(last.updatedAt) || "?" };
}

/** Chỉ chép các ô cần cho đơn hoàn; mọi ô khác (kể cả người mua) không đi tiếp. */
export function pickOrder(raw: unknown, shopName: (id: string) => string): SaleworkOrder {
  const o = obj(raw), d = obj(o.delivery);
  return {
    code: str(o.code), channel: str(o.channel), state: str(o.state),
    track: str(d.id), returnTrack: str(d.tracking_return), carrier: str(d.logistic),
    shop: shopName(str(o.tiktokShopId)), reason: str(o.returnReason),
    createdAt: str(o.createdAt), returnedDate: str(o.returnedDate), returnSuccess: str(o.returnSuccess),
    total: money(o.totalPrice), paid: money(o.paid),
    kind: o.tiktok_return ? (o.partial_return ? "Trả hàng hoàn tiền - Một phần" : "Trả hàng hoàn tiền") : "Bom hàng",
    partial: !!o.partial_return, ...packScan(o),
    items: list(obj(o.tiktok).items).map((i) => ({
      name: [str(i.item_name), str(i.model_name)].filter(Boolean).join(" - "), qty: num(i.amount), price: num(i.price),
    })),
    swItems: list(o.swItems).map((i) => ({ code: str(i.productCode), qty: num(i.amount), price: num(i.price) })),
  };
}

/** Câu Salework hiện trên trang đăng nhập khi từ chối (bỏ thẻ HTML, che tên đăng nhập). */
export function loginMessage(page: string, user: string): string {
  const html = page.replace(/<!--[\s\S]*?-->/g, "").replace(/<(script|style)\b[\s\S]*?<\/\1>/gi, "");
  const hit = /<(\w+)[^>]*\b(?:id="message"|class="[^"]*\b(?:alert|text-danger)\b[^"]*")[^>]*>([\s\S]*?)<\/\1>/i.exec(html);
  const text = (hit?.[2] ?? "").replace(/<[^>]*>/g, " ").replace(/\s+/g, " ").trim();
  return (user ? text.split(user).join("***") : text).slice(0, 200);
}

/** Sai nhiều lần thì Salework tạm chặn và để giờ mở lại (mili giây) trong biến countDownDate của trang. */
export function lockNote(page: string, now: number): string {
  const until = Number(/countDownDate\s*=\s*"?(\d{10,13})/.exec(page)?.[1] ?? 0);
  return until > now ? ` (Salework tạm chặn thêm ${Math.ceil((until - now) / 1000)} giây)` : "";
}

type Api = (step: SaleworkError["step"], path: string, body: Record<string, unknown>) => Promise<Record<string, unknown>>;
interface Session { api: Api; token: string; companyId: string; shops: Map<string, string> }

/** Đăng nhập + lấy phiên làm việc của trang kho. */
async function openSession(fetcher: Fetch, creds: SaleworkCreds, now: number): Promise<Session> {
  const jar = new Jar();
  const send = async (step: SaleworkError["step"], url: URL, init: RequestInit): Promise<Response> => {
    if (!trusted(url)) throw new SaleworkError(step, `Salework chuyển sang địa chỉ lạ (${url.hostname}), đã dừng.`);
    const headers = new Headers(init.headers);
    const cookie = jar.header(url);
    if (cookie) headers.set("Cookie", cookie);
    let res: Response;
    try { res = await fetcher(url.href, { ...init, headers, redirect: "manual", signal: AbortSignal.timeout(TIMEOUT_MS) }); }
    catch (e) { throw new SaleworkError(step, `Không gọi được ${url.hostname}: ${(e as Error)?.name ?? "lỗi mạng"}.`); }
    jar.take(res, url);
    return res;
  };
  /** GET/POST rồi đi theo chuyển trang; sau chuyển trang luôn là GET (không gửi lại mật khẩu). */
  const browse = async (step: SaleworkError["step"], start: string, init: RequestInit): Promise<{ res: Response; url: URL }> => {
    let url = new URL(start), res = await send(step, url, init);
    for (let i = 0; i < 6 && res.status >= 300 && res.status < 400; i++) {
      const to = res.headers.get("Location");
      if (!to) break;
      await res.body?.cancel();
      url = new URL(to, url);
      res = await send(step, url, { method: "GET" });
    }
    return { res, url };
  };

  // 1. đăng nhập. Salework có hai trang, gửi đúng các ô của từng trang:
  //    - có "@" (email chủ cửa hàng): trang chung https://salework.net/login
  //    - còn lại (tên nhân viên): trang của cửa hàng https://salework.net/login/<cửa hàng>, tên gửi đi là <cửa hàng>/<tên>
  const byEmail = creds.user.includes("@");
  await (await browse("login", byEmail ? LOGIN : `${LOGIN}/${encodeURIComponent(creds.company)}`, { method: "GET" })).res.body?.cancel();
  const username = byEmail || creds.user.includes("/") ? creds.user : `${creds.company}/${creds.user}`;
  const form: Record<string, string> = byEmail ? { username, password: creds.pass }
    : { staffUsername: creds.user, username, companyAlias: creds.company, password: creds.pass };
  const signed = await browse("login", LOGIN, {
    method: "POST", headers: { "Content-Type": "application/x-www-form-urlencoded" },
    body: new URLSearchParams(form).toString(),
  });
  const page = signed.res.headers.get("Content-Type")?.includes("text/html") ? await signed.res.text() : "";
  if (signed.res.status >= 500) throw new SaleworkError("login", `Salework đang lỗi (mã ${signed.res.status}).`);
  if (!signed.res.ok || /name="password"/i.test(page)) {
    const said = loginMessage(page, creds.user);
    throw new SaleworkError("login", `Salework không cho đăng nhập (kiểu ${byEmail ? "email" : "tên nhân viên"}, mã ${signed.res.status})${said ? `: ${said}` : ", không kèm lời báo."}${lockNote(page, now)}`, true);
  }

  const api: Api = async (step, path, body) => {
    const res = await send(step, new URL(path, STOCK), {
      method: "POST", headers: { "Content-Type": "application/json", frontend_version: "1", platform: "stock_webapp" }, body: JSON.stringify(body),
    });
    let data: Record<string, unknown>;
    try { data = obj(await res.json()); } catch { throw new SaleworkError(step, `Salework trả lời lạ (mã ${res.status}).`); }
    if (data.error) throw new SaleworkError(step, `Salework báo: ${str(data.error).slice(0, 160) || "lỗi không rõ chữ"}`);
    if (!res.ok) throw new SaleworkError(step, `Salework trả mã ${res.status}.`);
    return data;
  };

  // 2. phiên làm việc của trang kho + mã cửa hàng
  await (await browse("session", `${STOCK}/`, { method: "GET" })).res.body?.cancel();
  const token = str((await api("session", "/api/verify", {})).token);
  if (!token) throw new SaleworkError("session", "Đã gửi đăng nhập nhưng Salework không cấp phiên làm việc.");
  const init = await api("company", "/api/getInitData", { token });
  const companyId = str(init.company_id);
  if (!companyId) throw new SaleworkError("company", "Salework không trả mã cửa hàng.");
  const shops = new Map(list(obj(init.companyInfo).tiktokShopId).map((s) => [str(s.shopId), str(s.shopName)]));
  return { api, token, companyId, shops };
}

/** Đọc hết các trang của một bộ lọc trên trang Đơn hoàn (giờ Việt Nam). `complete` = false: còn trang chưa đọc. */
async function readReturns(s: Session, now: number, days: number, filter: Record<string, unknown>, each: (raw: unknown) => void, method: "getOrdersReturn" | "getOrdersCancel" = "getOrdersReturn"): Promise<{ pages: number; complete: boolean }> {
  const vnMidnight = Math.floor((now + 7 * 3_600_000) / 86_400_000) * 86_400_000 - 7 * 3_600_000;
  const params = {
    pageSize: PAGE,
    timestart: new Date(vnMidnight - days * 86_400_000).toISOString(), timeend: new Date(vnMidnight + 86_400_000 - 1).toISOString(),
    search: "", searchType: "phrase", typeCreated: "createdAt", company_id: s.companyId, selectedLogistic: "all", typeReturned: "all",
    checkHandle: "", shopeeId: "", tiktokId: "", lazadaAccount: "", tikiAccount: "", shopId: "", ...filter,
  };
  let pages = 0, complete = false;
  while (pages < MAX_PAGES && !complete) {
    const data = await s.api("orders", "/api/checkpayment", { method, params: { ...params, start: pages * PAGE }, token: s.token });
    if (!Array.isArray(data.orders)) throw new SaleworkError("orders", "Salework không trả danh sách đơn.");
    pages++;
    data.orders.forEach(each);
    complete = data.orders.length < PAGE;
  }
  return { pages, complete };
}

/** Bộ lọc mặc định của trang Đơn hoàn: Tiktok, ĐANG CHỜ HOÀN, 25 ngày gần nhất. */
export async function fetchWaitingReturns(fetcher: Fetch, creds: SaleworkCreds, now: number): Promise<SaleworkResult> {
  const s = await openSession(fetcher, creds, now);
  const orders: SaleworkOrder[] = [];
  const r = await readReturns(s, now, DAYS, { channel: "Tiktok", returned: "ĐANG CHỜ HOÀN" }, (o) => orders.push(pickOrder(o, (id) => s.shops.get(id) ?? "")));
  // danh sách trên liệt kê MỌI món đã mua; đơn hoàn một phần phải hỏi thêm món nào được trả
  const requests: Record<string, TiktokRequest[]> = {};
  for (const o of orders.filter((x) => isPartialOrder(x) && isTikTokCode(x.code)).slice(0, MAX_PARTIAL)) {
    try { const found = await findRequests(s, now, o.code); if (found.length > 0) requests[o.code] = found; }
    catch (e) { if (!(e instanceof SaleworkError)) throw e; }   // không tra được: vẫn nạp đơn, lượt sau tra lại
  }
  return { orders, ...r, requests };
}

export interface TiktokRequest { order: string; request: string; status: string; track: string; updated: number; steps: { event: string; at: number }[]; items: { name: string; model: string; sku: string; qty: number }[] }
/** Giờ của Salework: số giây, số mili giây hoặc chuỗi ISO -> mili giây; không đọc được = 0. */
export function saleworkTime(v: unknown): number {
  const n = typeof v === "number" || (typeof v === "string" && /^\d{10,13}$/.test(v)) ? Number(v) : typeof v === "string" ? Date.parse(v) : NaN;
  return Number.isFinite(n) && n > 0 ? Math.floor(n < 1e11 ? n * 1000 : n) : 0;
}
function pickRequest(raw: unknown): TiktokRequest {
  const o = obj(raw);
  return { order: str(o.ordersn), request: str(o.returnsn), status: str(o.status), track: str(o.return_tracking_id), updated: saleworkTime(o.update_time),
    steps: list(o.reverse_record_list).map((r) => ({ event: str(r.event), at: saleworkTime(r.create_time) })),   // chỉ mã bước + giờ, KHÔNG lấy lời nhắn hay ảnh của khách
    items: list(o.return_item_list).map((i) => ({ name: str(i.item_name), model: str(i.model_name), sku: str(i.sku_id), qty: num(i.amount) })) };
}
export interface ReturnProgress { accepted: number; shipped: number; refunded: number; claimFrom: number; claimTo: number; why: "" | "delivered" | "late" | "reviewed" }
/**
 * Đọc lịch sử từng bước của một yêu cầu trả hàng TikTok ra các mốc giờ và hạn khiếu nại (quy định TikTok Shop VN cập nhật 30/12/2026, khớp 2.703 yêu cầu thật 01/01/2027):
 * - "hoàn tiền nhanh" mà sàn báo ĐÃ GIAO, kho không có hàng: khiếu nại 7 ngày từ lúc giao. Sàn không ghi giờ giao, nhưng tự duyệt đúng 2 ngày sau khi giao nên lùi lại 2 ngày
 *   (so 3.156 kiện với giờ kho quét: chỉ 3 kiện quét sớm hơn mốc này quá nửa ngày).
 * - đơn cần shop duyệt mà đã giao: shop chỉ có 2 ngày để từ chối, thấy bước này là đã quá hạn ("reviewed"); quy định KHÔNG cho thêm 7 ngày nên không ghi hạn.
 * - "hoàn tiền nhanh" (hoàn tiền ngay lúc khách gửi), quá 5 ngày chưa giao: khiếu nại ngày 6 tới hết ngày 12.
 * - đơn cần shop duyệt, quá 14 ngày chưa giao (sàn tự hoàn tiền đúng giờ đó): khiếu nại ngày 15 tới hết ngày 21.
 */
export function returnProgress(steps: TiktokRequest["steps"]): ReturnProgress {
  const DAY = 86_400_000, last = (...events: string[]) => steps.reduce((t, s) => (events.includes(s.event) && s.at > t ? s.at : t), 0);
  const accepted = last("SELLER_AGGREE_RETURN", "SELLER_REJECT_APPLICATION_TIMEOUT_RETURN"), shipped = last("BUYER_SHIPPED"), refunded = last("REFUND_SUCCESS");
  const reviewed = last("SELLER_REJECT_RECEIVE_DELIVERED_TIMEOUT"), r = { accepted, shipped, refunded };
  if (!shipped) return { ...r, claimFrom: 0, claimTo: 0, why: "" };
  const early = refunded > 0 && refunded < reviewed - 3_600_000;   // tiền đã trả khách trước lúc hết hạn từ chối = hoàn tiền nhanh
  if (reviewed && !early) return { ...r, claimFrom: 0, claimTo: 0, why: "reviewed" };
  if (reviewed) return { ...r, claimFrom: reviewed - 2 * DAY, claimTo: reviewed + 5 * DAY, why: "delivered" };
  const quick = refunded > 0 && refunded - shipped < 5 * DAY, wait = quick ? 5 : 14;
  return { ...r, claimFrom: shipped + wait * DAY, claimTo: shipped + (wait + 7) * DAY, why: "late" };
}

/** Tra yêu cầu hoàn của ĐÚNG một đơn TikTok (ô tìm kiếm của trang). Chỉ nhận dòng đúng mã đơn. */
async function findRequests(s: Session, now: number, code: string): Promise<TiktokRequest[]> {
  const params = { start: 0, pageSize: PAGE, timestart: new Date(now - 90 * 86_400_000).toISOString(), timeend: new Date(now + 86_400_000).toISOString(),
    search: code, searchType: "phrase", company_id: s.companyId, reverseType: 3 };
  const data = await s.api("orders", "/api/tiktok", { method: "getTiktokReturns", params, token: s.token });
  if (!Array.isArray(data.tiktokReturns)) throw new SaleworkError("orders", "Salework không trả danh sách yêu cầu hoàn.");
  return data.tiktokReturns.map(pickRequest).filter((r) => r.order === code);
}

/** Tra yêu cầu hoàn của từng mã đơn (mỗi mã một lần gọi). `failed` = số mã không tra được; hỏng hết thì ném lỗi. */
export async function fetchRequestsFor(fetcher: Fetch, creds: SaleworkCreds, now: number, codes: readonly string[]): Promise<{ requests: Map<string, TiktokRequest[]>; failed: number }> {
  const s = await openSession(fetcher, creds, now);
  const requests = new Map<string, TiktokRequest[]>();
  let failed = 0, last: SaleworkError | null = null;
  for (const code of codes) {
    try { requests.set(code, await findRequests(s, now, code)); }
    catch (e) { if (!(e instanceof SaleworkError)) throw e; failed++; last = e; if (failed >= 3 && requests.size === 0) break; }
  }
  if (last && requests.size === 0) throw last;
  return { requests, failed };
}

/**
 * Trang Đơn hoàn > YÊU CẦU HOÀN, kênh Tiktok: ĐÚNG các món khách trả (trang "Đang chờ hoàn" thì liệt kê mọi món đã mua). Lệnh đọc.
 * `keys` / `itemKeys`: chỉ TÊN các ô Salework trả, để biết dữ liệu có gì. `waiting`: đếm đơn chờ hoàn theo trạng thái và dấu hoàn một phần.
 */
export async function fetchTiktokRequests(fetcher: Fetch, creds: SaleworkCreds, now: number, days: number, withWaiting = false, skip = 0):
  Promise<{ requests: TiktokRequest[]; keys: string[]; itemKeys: string[]; waiting: Record<string, number>; partial: string[]; pages: number; complete: boolean }> {
  const s = await openSession(fetcher, creds, now);
  const vnMidnight = Math.floor((now + 7 * 3_600_000) / 86_400_000) * 86_400_000 - 7 * 3_600_000;
  const params = {
    pageSize: PAGE, timestart: new Date(vnMidnight - days * 86_400_000).toISOString(), timeend: new Date(vnMidnight - skip * 86_400_000 + 86_400_000 - 1).toISOString(),
    search: "", searchType: "phrase", company_id: s.companyId, reverseType: 3,
  };
  const requests: TiktokRequest[] = [], keys = new Set<string>(), itemKeys = new Set<string>();
  let pages = 0, complete = false;
  while (pages < MAX_PAGES && !complete) {
    const data = await s.api("orders", "/api/tiktok", { method: "getTiktokReturns", params: { ...params, start: pages * PAGE }, token: s.token });
    if (!Array.isArray(data.tiktokReturns)) throw new SaleworkError("orders", "Salework không trả danh sách yêu cầu hoàn.");
    pages++;
    for (const raw of data.tiktokReturns) {
      const o = obj(raw), items = list(o.return_item_list);
      Object.keys(o).forEach((k) => keys.add(k));
      items.forEach((i) => Object.keys(i).forEach((k) => itemKeys.add(k)));
      requests.push(pickRequest(o));
    }
    complete = data.tiktokReturns.length < PAGE;
  }
  const waiting: Record<string, number> = {}, partial: string[] = [];
  if (withWaiting) await readReturns(s, now, DAYS, { channel: "Tiktok", returned: "ĐANG CHỜ HOÀN" }, (raw) => {
    const o = obj(raw), k = `${str(o.state)}|${o.partial_return ? "một phần" : "-"}|${list(obj(o.tiktok).items).length > 1 ? "nhiều món" : "1 món"}`;
    waiting[k] = (waiting[k] ?? 0) + 1;
    if (o.partial_return) partial.push(str(o.code));
  });
  return { requests, keys: [...keys], itemKeys: [...itemKeys], waiting, partial, pages, complete };
}

/** Trang "Đơn hủy" kênh Shopee: chỉ mã đơn, kèm số đếm dấu ai giao. Lệnh đọc, không đổi gì trên Salework. */
export async function fetchShopeeCancelled(fetcher: Fetch, creds: SaleworkCreds, now: number, days: number, states: readonly string[]): Promise<ShopeeDelivered> {
  const s = await openSession(fetcher, creds, now);
  const codes = new Set<string>(), flags: Record<string, number> = {};
  let read = 0, odd = 0, pages = 0, complete = true;
  for (const state of states) {
    const r = await readReturns(s, now, days, { channel: "Shopee", inCancelled: state }, (raw) => {
      const o = obj(raw), code = str(o.code).toUpperCase(), flag = str(o.fulfillment_flag);
      read++;
      const k = `${state}|${flag || "(không có dấu)"}`;
      flags[k] = (flags[k] ?? 0) + 1;
      if (flag === "fulfilled_by_shopee" && /^[0-9A-Z]{10,20}$/.test(code)) codes.add(code); else odd++;
    }, "getOrdersCancel");
    pages += r.pages; complete &&= r.complete;
  }
  return { codes: [...codes], read, odd, flags, pages, complete };
}

/** Đơn Shopee đã hủy, đọc từ Salework. `packedAt` = lúc nhân viên quét xác nhận đóng gói ("" = chưa quét). `cancelledAt` = lúc hủy ("" = Salework không ghi). */
export interface CancelledOrder { code: string; track: string; createdAt: string; cancelledAt: string; total: number; packedBy: string; packedAt: string; states: string[]; items: { name: string; model: string; qty: number }[] }
/**
 * Quét đóng gói trên Salework đổi đơn sang "CHỜ GỬI HÀNG" với ghi chú "Đóng xong hàng" (đọc từ mã trang quét của Salework 29/12/2026).
 * Phải đúng cả hai: sàn cũng có thể tự đổi trạng thái đơn mà không ai quét.
 */
export function pickCancelled(raw: unknown): CancelledOrder {
  const o = obj(raw), history = list(o.historyState);
  // mốc "HỦY" đầu tiên trong lịch sử đơn (30/12/2026: trước đó app ghi nhầm giờ khách đặt làm giờ hủy)
  const cancel = history.find((h) => str(h.state).normalize("NFC") === "HỦY" && Number.isFinite(Date.parse(str(h.updatedAt))));
  return {
    code: str(o.code).toUpperCase(), track: str(obj(o.delivery).id), createdAt: str(o.createdAt), cancelledAt: cancel ? str(cancel.updatedAt) : "", total: num(o.totalPrice), ...packScan(o),
    // chỉ đếm: tên trạng thái + có đúng ghi chú quét đóng gói không; không chép ghi chú
    states: history.map((h) => `${str(h.state)}${str(h.note).normalize("NFC").startsWith("Đóng xong hàng") ? "|quét đóng gói" : ""}`),
    items: list(obj(o.shopee).items).map((i) => ({ name: str(i.item_name), model: str(i.model_name), qty: num(i.amount) })),
  };
}
/** Đơn hủy Shopee do shop tự giao trong `days` ngày (tính theo ngày tạo đơn). Lệnh đọc. */
export async function fetchCancelledPacked(fetcher: Fetch, creds: SaleworkCreds, now: number, days: number): Promise<{ orders: CancelledOrder[]; keys: string[]; read: number; pages: number; complete: boolean }> {
  const s = await openSession(fetcher, creds, now);
  const orders: CancelledOrder[] = [], keys = new Set<string>();
  let read = 0;
  const r = await readReturns(s, now, days, { channel: "Shopee", inCancelled: "XÁC NHẬN HỦY" }, (raw) => {
    const o = obj(raw); read++;
    Object.keys(o).forEach((k) => keys.add(k));
    Object.keys(obj(o.shopee)).forEach((k) => keys.add("shopee." + k));
    if (str(o.fulfillment_flag) !== "fulfilled_by_shopee") orders.push(pickCancelled(o));
  }, "getOrdersCancel");
  return { orders, keys: [...keys], read, ...r };
}

export interface ShopeeDelivered { codes: string[]; read: number; odd: number; flags: Record<string, number>; pages: number; complete: boolean }
/**
 * Đơn hoàn kênh Shopee, bộ lọc "Đơn giao bởi Shopee" (chủ dự án chỉ ra 28/12/2026). Chỉ giữ MÃ ĐƠN.
 * Salework không áp bộ lọc này khi gọi từ cloud (trả cả đơn shop tự giao), nên từng đơn phải mang dấu fulfillment_flag = "fulfilled_by_shopee"; đơn không mang dấu thì đếm vào `odd` và bỏ.
 */
export async function fetchShopeeDelivered(fetcher: Fetch, creds: SaleworkCreds, now: number, days: number, states: readonly string[] = ["ĐANG CHỜ HOÀN"]): Promise<ShopeeDelivered> {
  const s = await openSession(fetcher, creds, now);
  const codes = new Set<string>();
  let read = 0, odd = 0, pages = 0, complete = true;
  const flags: Record<string, number> = {};   // đếm để đối chiếu khi Salework đổi cách ghi dấu
  for (const returned of states) {
    const r = await readReturns(s, now, days, { channel: "Shopee", returned, shopeeFulfilled: [1] }, (raw) => {
      const o = obj(raw), code = str(o.code).toUpperCase();
      read++;
      const k = `${returned}|${str(o.fulfillment_flag) || "(không có dấu)"}|${str(obj(o.delivery).logistic) || "(trống)"}`;
      flags[k] = (flags[k] ?? 0) + 1;
      if (str(o.fulfillment_flag) === "fulfilled_by_shopee" && /^[0-9A-Z]{10,20}$/.test(code)) codes.add(code); else odd++;
    });
    pages += r.pages; complete &&= r.complete;
  }
  return { codes: [...codes], read, odd, flags, pages, complete };
}

/** Kiểm tra trước khi nạp: thiếu hoặc lạ dù một đơn cũng KHÔNG nạp lượt đó. Trả câu báo, "" = dùng được. */
export function checkSaleworkOrders(r: SaleworkResult): string {
  if (!r.complete) return "Danh sách Salework dài quá mức đọc được nên có thể thiếu đơn.";
  if (r.orders.length === 0) return "Salework trả về 0 đơn chờ hoàn, khác thường.";
  const odd = r.orders.filter((o) => !isTikTokCode(o.code) || (o.channel && o.channel.toLowerCase() !== "tiktok")).length;
  return odd > 0 ? `Có ${odd}/${r.orders.length} đơn không phải đơn TikTok.` : "";
}

/** Khách mua từ 2 cái và Salework ghi "Một phần". */
export const unitsOf = (o: SaleworkOrder): number => o.items.reduce((n, i) => n + i.qty, 0);
export const isPartialOrder = (o: SaleworkOrder): boolean => o.partial && unitsOf(o) > 1;

/** Mã đơn TikTok là dãy 17-19 chữ số; mã Shopee có chữ và ngắn hơn. */
export const isTikTokCode = (code: string): boolean => /^\d{17,19}$/.test(code);
