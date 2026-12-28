/// <reference types="@cloudflare/vitest-pool-workers/types" />
import { env, runInDurableObject, SELF } from "cloudflare:test";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import worker, { type Env } from "../src/index";

// Cloud tự lấy + nạp đơn chờ hoàn từ Salework: máy chủ Salework GIẢ, dữ liệu GIẢ.
const E = env as unknown as Env;
const BASE = "https://w.example/v1";
let owner = "", phone = "";
const call = async (method: string, path: string, body?: unknown, token = owner) => {
  const r = await SELF.fetch(BASE + path, { method, headers: { Authorization: `Bearer ${token}`, "Content-Type": "application/json" }, body: body === undefined ? undefined : JSON.stringify(body) });
  return { status: r.status, data: await r.json() as any };
};
const inDo = <T>(f: (inst: any, st: DurableObjectState) => T | Promise<T>): Promise<T> => (runInDurableObject as any)(E.SHOP.get(E.SHOP.idFromName("main")), f);
const parcels = async () => ((await call("GET", "/sync?since=0")).data.changes as any[]).filter((c) => c.type === "parcel").map((c) => c.parcel);
const digests = async () => (await call("GET", "/ai/digests")).data as { text: string }[];

const code = (n: number) => `58${String(n).padStart(16, "0")}`;
const order = (n: number, o: object = {}) => ({
  code: code(n), channel: "Tiktok", state: "HOÀN", tiktokShopId: "s1", createdAt: "2026-12-20T03:00:00.000Z", totalPrice: 100, tiktok_return: true,
  customer: { name: "NGUOI MUA GIA", phone: "0900000000" }, delivery: { id: `84000000${1000 + n}`, tracking_return: `84100000${1000 + n}`, logistic: "J&T" },
  tiktok: { items: [{ item_name: "Áo giả", model_name: "Đen, L", amount: 1, price: 100 }] }, swItems: [{ productCode: "A", amount: 1, price: 90 }], ...o,
});

let shopee: any[] = [];
let orders: any[] = [], mode: "ok" | "down" | "badpass" = "ok", logins = 0;
const cron = () => worker.scheduled({ cron: "0 3,6,10,15 * * *", scheduledTime: Date.now(), noRetry() {} } as ScheduledController, E);

beforeEach(async () => {
  shopee = []; orders = [order(1), order(2)]; mode = "ok"; logins = 0;
  await inDo((inst, st) => {
    for (const t of ["import_issues", "import_log", "ai_digest", "return_watch", "devices", "pair_codes", "parcels", "parcel_codes", "ops_done", "audit_log", "scans", "import_state", "quota"]) st.storage.sql.exec(`DELETE FROM ${t}`);
    st.storage.sql.exec("DELETE FROM meta WHERE k <> 'rev'");
    inst.env = { ...inst.env, SALEWORK_USER: "nv1", SALEWORK_PASS: "matkhaugia", SALEWORK_COMPANY: "shopgia" };
    return st.storage.deleteAlarm();
  });
  owner = (await call("POST", "/pair/bootstrap", { bootstrapKey: "test-bootstrap-key", deviceName: "Máy chủ", kind: "pc" }, "x")).data.token;
  const c = (await call("POST", "/pair/start", {})).data.code;
  phone = (await call("POST", "/pair/complete", { code: c, deviceName: "Điện thoại", kind: "phone" }, "x")).data.token;
  vi.stubGlobal("fetch", async (url: string, init: RequestInit = {}) => {
    if (mode === "down") throw new TypeError("mất mạng");
    const html = (s: string, h: Record<string, string> = {}) => new Response(s, { headers: { "Content-Type": "text/html", ...h } });
    if (url.startsWith("https://salework.net/login") && init.method === "POST") {
      logins++;
      return mode === "badpass" ? html('<div id="message">Sai mật khẩu</div><input name="password">') : html("ok", { "Set-Cookie": "SID=1; Domain=.salework.net" });
    }
    if (url.endsWith("/api/verify")) return Response.json({ token: "tok" });
    if (url.endsWith("/api/getInitData")) return Response.json({ company_id: "c1", companyInfo: { tiktokShopId: [] } });
    if (url.endsWith("/api/checkpayment")) { const p = JSON.parse(String(init.body)).params; if (p.channel === "Shopee") { expect(p.shopeeFulfilled).toEqual([1]); return Response.json({ orders: shopee.filter((o) => o.returned === p.returned).slice(p.start, p.start + p.pageSize) }); } return Response.json({ orders: orders.slice(p.start, p.start + p.pageSize) }); }
    return html("trang");
  });
});
afterEach(() => vi.unstubAllGlobals());

describe("cloud tự lấy đơn Salework theo giờ", () => {
  it("chạy khô: báo sẽ thêm bao nhiêu nhưng không ghi gì; điện thoại không được gọi", async () => {
    const r = await call("POST", "/admin/salework", {});
    expect(r.data).toMatchObject({ ok: true, dry: true, orders: 2, parcels: 2, added: 2, updated: 0 });
    expect(await parcels()).toEqual([]);
    expect((await call("GET", "/import/log")).data).toEqual([]);
    expect((await call("POST", "/admin/salework", {}, phone)).status).toBe(403);
  });

  it("đến giờ thì nạp thật; nạp lại không tạo trùng; đơn đã nhận vẫn là đã nhận; không lưu người mua", async () => {
    await cron();
    const first = await parcels();
    expect(first.map((p) => p.orderId).sort()).toEqual([code(1), code(2)]);
    expect(first[0]).toMatchObject({ platform: "TikTok", platformStatus: "Đang về", items: [{ product: "Áo giả", color: "Đen", size: "L", qty: 1 }] });
    expect(JSON.stringify(first)).not.toMatch(/NGUOI MUA|0900000000/);
    const scanned = await call("POST", "/ops", { ops: [{ opId: crypto.randomUUID(), type: "scan", code: "841000001001" }] }, phone);
    expect(scanned.data.results[0].ok).not.toBe(false);
    const received = (await parcels()).find((p) => p.orderId === code(1));
    expect(received.recvDate).not.toBe("");

    orders = [order(1, { returnedDate: "2026-12-27T03:00:00.000Z" }), order(2), order(3)];
    await cron();
    const again = await parcels();
    expect(again).toHaveLength(3);
    expect(again.find((p) => p.orderId === code(1))).toMatchObject({ id: received.id, status: received.status, recvDate: received.recvDate, platformStatus: "Đã về" });
    expect((await call("GET", "/salework")).data).toMatchObject({ ok: true, orders: 3, added: 1, retry: 0 });
    expect(await digests()).toEqual([]);
  });

  it("đơn đã nhận, Salework ghi MÃ ĐƠN vào ô mã trả hàng (sau khi nhập hoàn): không sinh kiện thứ hai, giữ mã cũ", async () => {
    await cron();
    await call("POST", "/ops", { ops: [{ opId: crypto.randomUUID(), type: "scan", code: "841000001001" }] }, phone);
    const before = (await parcels()).find((p) => p.orderId === code(1));
    orders = [order(1, { delivery: { id: "840000001001", tracking_return: code(1), logistic: "J&T" } }), order(2)];
    await cron();
    const mine = (await parcels()).filter((p) => p.orderId === code(1));
    expect(mine).toHaveLength(1);
    expect(mine[0]).toMatchObject({ id: before.id, returnTrack: "841000001001", status: before.status, recvDate: before.recvDate, platformStatus: "Đang về" });
    // kiện mới tinh cũng không được mang mã đơn làm mã vận đơn hoàn
    orders = [order(5, { delivery: { id: "840000001005", tracking_return: code(5), logistic: "J&T" } })];
    await cron();
    const fresh = (await parcels()).find((p) => p.orderId === code(5));
    expect(fresh).toMatchObject({ returnTrack: "", forwardTrack: "840000001005" });
    expect(fresh.trackingCodes).toEqual(["840000001005"]);
  });

  it("có đơn không phải TikTok, hoặc 0 đơn: không nạp gì, báo trong mục gợi ý", async () => {
    orders = [order(1), order(2, { code: "261228ABCDEF12" })];
    await cron();
    expect(await parcels()).toEqual([]);
    expect((await digests())[0]!.text).toContain("1/2 đơn không phải đơn TikTok");
    orders = [];
    await cron();
    expect((await digests())[0]!.text).toContain("0 đơn");
  });

  it("mất mạng: hẹn thử lại 5 phút, tối đa 3 lần rồi mới báo; có mạng lại thì nạp được", async () => {
    mode = "down";
    const alarmIn = () => inDo(async (_i, st) => { const a = await st.storage.getAlarm(); return a === null ? null : Math.round((a - Date.now()) / 60_000); });
    const fire = () => inDo(async (i, st) => { await st.storage.deleteAlarm(); await i.alarm(); });
    await cron();
    expect(await alarmIn()).toBe(5);
    expect(await digests()).toEqual([]);
    await fire();
    expect(await alarmIn()).toBe(5);
    await fire();
    expect(await alarmIn()).toBeNull();
    expect(await digests()).toHaveLength(1);
    await fire();                       // chuông cũ kêu lại: không chạy thêm
    expect(await digests()).toHaveLength(1);

    await cron();
    mode = "ok";
    await fire();
    expect(await parcels()).toHaveLength(2);
    expect(await alarmIn()).toBeNull();
  });

  it("sai mật khẩu: không thử lại, 3 lượt liền thì tự ngừng tới khi chạy lại bằng tay", async () => {
    mode = "badpass";
    for (let i = 0; i < 5; i++) await cron();
    expect(logins).toBe(3);
    expect(await inDo((_i, st) => st.storage.getAlarm())).toBeNull();
    expect((await digests())[0]!.text).toContain("tạm ngừng tự lấy");
    mode = "ok";
    expect((await call("POST", "/admin/salework", { run: true })).status).toBe(409);
    expect((await call("POST", "/admin/salework", { run: true, force: true })).data).toMatchObject({ ok: true, added: 2 });
    await cron();
    expect(logins).toBe(6);   // lượt theo lịch chạy được thì đăng nhập thêm một lần cho phần Shopee
  });
});

describe("đơn Shopee do Shopee giao (lọc trên Salework)", () => {
  const sp = (id: string, o: object = {}) => ({ code: id, channel: "Shopee", returned: "ĐANG CHỜ HOÀN", fulfillment_flag: "fulfilled_by_shopee", customer: { name: "NGUOI MUA GIA" }, ...o });
  const parcel = (id: string, orderId: string, o: object = {}) => ({ id, orderId, track: "SPXVN" + id, platform: "Shopee", orderType: "Trả hàng", status: "Chưa trả", price: 1,
    items: [{ product: "Áo", color: "Đen", size: "M", qty: 1, returnedQty: 0 }], ...o });
  const status = async () => Object.fromEntries((await parcels()).map((p) => [p.id, p.status]));

  it("chạy khô không ghi; chạy thật chỉ đóng đơn còn chờ có dấu Giao bởi Shopee; đơn đã nhận và đơn shop tự giao giữ nguyên", async () => {
    const im = await SELF.fetch(BASE + "/import", { method: "POST", headers: { "Content-Type": "application/json", "X-Import-Key": "test-import-key" }, body: JSON.stringify({ source: "sheet", signature: "s", parcels: [
      parcel("a", "2612280000AAAA"), parcel("b", "2612280000BBBB"), parcel("c", "2612280000CCCC"), parcel("d", "2612280000DDDD")] }) });
    expect(im.status).toBe(200);
    await call("POST", "/ops", { ops: [{ opId: crypto.randomUUID(), type: "scan", code: "SPXVNb" }] }, phone);
    const before = await status();
    expect(before.b).toBe("Hàng đã trả");
    shopee = [sp("2612280000AAAA"), sp("2612280000BBBB", { returned: "ĐÃ HOÀN KHO" }), sp("2612280000CCCC", { fulfillment_flag: "fulfilled_by_local_seller" }), sp("2612280000ZZZZ")];
    const dry = (await call("POST", "/admin/salework", { shopee: true, all: true })).data;
    expect(dry).toMatchObject({ ok: true, dry: true, read: 4, odd: 1, complete: true, orders: 3, found: 2, closed: 1, received: 1, missing: 1 });
    expect(await status()).toEqual(before);
    expect((await call("POST", "/admin/salework", { shopee: true, run: true })).data).toMatchObject({ ok: true, closed: 1 });
    expect(await status()).toEqual({ ...before, a: "Không cần nhận" });
    expect(JSON.stringify(await parcels())).not.toContain("NGUOI MUA");
    expect((await call("POST", "/admin/salework", { shopee: true, run: true })).data).toMatchObject({ closed: 0, marked: 0 });
  });

  it("theo lịch: tự đánh dấu sau lượt TikTok; Salework bỏ dấu 2 lượt liền thì báo một lần và không sửa đơn", async () => {
    await SELF.fetch(BASE + "/import", { method: "POST", headers: { "Content-Type": "application/json", "X-Import-Key": "test-import-key" }, body: JSON.stringify({ source: "sheet", signature: "s", parcels: [
      parcel("a", "2612280000AAAA"), parcel("b", "2612280000BBBB")] }) });
    shopee = [sp("2612280000AAAA"), sp("2612280000BBBB", { fulfillment_flag: "fulfilled_by_local_seller" })];
    await cron();
    expect(await status()).toMatchObject({ a: "Không cần nhận", b: "Chưa trả" });
    expect((await call("GET", "/salework")).data).toMatchObject({ ok: true, shopee: { ok: true, closed: 1, fails: 0 } });
    shopee = [sp("2612280000BBBB", { fulfillment_flag: undefined })];
    await cron();
    expect(await digests()).toEqual([]);
    await cron(); await cron();
    expect(await digests()).toHaveLength(1);
    expect((await digests())[0]!.text).toContain("Đơn TikTok vẫn lấy bình thường");
    expect((await status()).b).toBe("Chưa trả");
  });
});
