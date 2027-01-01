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

let shopee: any[] = [], requests: any[] = [], cancels: any[] = [];
let byDay = false;   // true: máy chủ giả chỉ trả yêu cầu có ngày yêu cầu (created) nằm trong khoảng được hỏi
let orders: any[] = [], mode: "ok" | "down" | "badpass" = "ok", logins = 0;
const cron = () => worker.scheduled({ cron: "0 3,6,10,15 * * *", scheduledTime: Date.now(), noRetry() {} } as ScheduledController, E);

beforeEach(async () => {
  shopee = []; requests = []; cancels = []; orders = [order(1), order(2)]; mode = "ok"; logins = 0;
  await inDo((inst, st) => {
    for (const t of ["import_issues", "import_log", "ai_digest", "return_watch", "devices", "pair_codes", "parcels", "parcel_codes", "ops_done", "audit_log", "scans", "import_state", "quota"]) st.storage.sql.exec(`DELETE FROM ${t}`);
    st.storage.sql.exec("DELETE FROM meta WHERE k <> 'rev'");
    byDay = false;
    inst.isEvening = () => false;   // test không phụ thuộc giờ chạy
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
    if (url.endsWith("/api/checkpayment")) { const p = JSON.parse(String(init.body)).params; if (JSON.parse(String(init.body)).method === "getOrdersCancel") { expect([p.channel, p.inCancelled]).toEqual(["Shopee", "XÁC NHẬN HỦY"]); return Response.json({ orders: cancels.slice(p.start, p.start + p.pageSize) }); } if (p.channel === "Shopee") { expect(p.shopeeFulfilled).toEqual([1]); return Response.json({ orders: shopee.filter((o) => o.returned === p.returned).slice(p.start, p.start + p.pageSize) }); } return Response.json({ orders: orders.slice(p.start, p.start + p.pageSize) }); }
    if (url.endsWith("/api/tiktok")) { const p = JSON.parse(String(init.body)).params; if (requests.length === 0) return Response.json({ error: "Server busy" }); return Response.json({ tiktokReturns: requests.filter((r) => r.ordersn.includes(p.search) && (!byDay || p.search || (r.created >= Date.parse(p.timestart) && r.created <= Date.parse(p.timeend)))) }); }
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
    expect(await alarmIn()).toBe(1);   // không thử lại nữa, chỉ còn hẹn phần đơn hủy Shopee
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

describe("đơn TikTok mua nhiều món, khách trả một phần", () => {
  const two = { tiktok: { items: [{ item_name: "Áo giả", model_name: "Đen, L - Premium Cao Cấp", amount: 1, price: 100 }, { item_name: "Quần giả", model_name: "Be, M", amount: 1, price: 50 }] } };
  const req = (n: number, name: string, model: string, status = "ĐANG GỬI TRẢ HÀNG", o: object = {}) =>
    ({ ordersn: code(n), returnsn: "R" + n + name, status, customer: { name: "NGUOI MUA GIA" }, return_item_list: [{ item_name: name, model_name: model, amount: 1 }], ...o });
  const mine = async (n: number) => (await parcels()).find((p) => p.orderId === code(n));

  it("chỉ món khách trả được tính, kể cả khi Salework ghi THẤT THU; bỏ yêu cầu đã hủy; chạy lại không đổi", async () => {
    orders = [order(1, { ...two, state: "THẤT THU", partial_return: true }), order(2, two)];
    requests = [req(1, "Quần giả", "Be, M"), req(1, "Áo giả", "Đen, L - Premium Cao Cấp", "HUỶ YÊU CẦU HOÀN")];
    await cron();
    const p = await mine(1);
    expect(p).toMatchObject({ orderType: "THẤT THOÁT", isPartialReturn: true });
    expect(p.items.map((i: any) => i.returnedQty)).toEqual([0, 1]);
    expect((await mine(2)).items.map((i: any) => i.returnedQty)).toEqual([1, 1]);   // trả cả đơn: giữ đủ 2
    expect(JSON.stringify(await parcels())).not.toMatch(/NGUOI MUA/);
    const rev = await call("GET", "/sync?since=0");
    await cron();
    expect((await call("GET", "/sync?since=" + rev.data.rev)).data.changes).toEqual([]);
    expect((await call("GET", "/salework")).data).toMatchObject({ ok: true, partialOrders: 1, partialFixed: 0, partialUnknown: [] });
  });

  it("không tra được hoặc món không khớp: báo chưa rõ món nào, không đoán; tra được lượt sau thì sửa", async () => {
    orders = [order(1, { ...two, partial_return: true })];
    await cron();
    expect((await mine(1)).items.map((i: any) => i.returnedQty)).toEqual([0, 0]);
    expect((await mine(1)).isPartialReturn).toBe(true);
    requests = [req(1, "Quần giả", "Đỏ, M")];
    await cron();
    expect((await mine(1)).items.map((i: any) => i.returnedQty)).toEqual([0, 0]);
    requests = [req(1, "Quần giả", "Be, M")];
    await cron();
    expect((await mine(1)).items.map((i: any) => i.returnedQty)).toEqual([0, 1]);
    requests = [];                       // Salework lỗi: giữ kết quả đã rõ
    await cron();
    expect((await mine(1)).items.map((i: any) => i.returnedQty)).toEqual([0, 1]);
    orders = [order(1, two)];            // khách đổi thành trả cả đơn
    requests = [req(1, "Quần giả", "Be, M"), req(1, "Áo giả", "Đen, L")];
    await cron(); await rounds();
    expect(await mine(1)).toMatchObject({ isPartialReturn: false });
    expect((await mine(1)).items.map((i: any) => i.returnedQty)).toEqual([1, 1]);
  });

  const rounds = () => inDo(async (i, st) => { let n = 0; while (await st.storage.getAlarm() !== null && n < 10) { await st.storage.deleteAlarm(); await i.alarm(); n++; } return n; });
  const qty = async (n: number) => (await mine(n)).items.map((i: any) => i.returnedQty);

  it("tra MỌI đơn từ 2 món còn chờ, kể cả đơn Salework không gắn cờ và đơn không còn trong danh sách: trả 1 ghi 1, trả 2 ghi 2", async () => {
    const wait = { ...two, delivery: { id: "840000009001", logistic: "J&T" } };   // chưa có mã vận đơn hoàn: chưa có số trả
    orders = [order(1, wait), order(2, { ...wait, delivery: { id: "840000009002", logistic: "J&T" } }), order(3, { ...wait, delivery: { id: "840000009003", logistic: "J&T" } }), order(4)];
    await cron();
    expect([await qty(1), await qty(2), await qty(3)]).toEqual([[0, 0], [0, 0], [0, 0]]);
    orders = [order(4)];                 // đơn 1, 2, 3 quá 25 ngày, Salework không liệt kê nữa
    requests = [req(1, "Quần giả", "Be, M"), req(2, "Quần giả", "Be, M"), req(2, "Áo giả", "Đen, L")];
    const dry = await call("POST", "/admin/salework", { items: true });
    expect(dry.data).toMatchObject({ ok: true, dry: true, checked: 3, fixed: 2, none: [code(3)], next: "" });
    expect(await qty(1)).toEqual([0, 0]);
    await cron(); await rounds();
    expect([await qty(1), await qty(2), await qty(3)]).toEqual([[0, 1], [1, 1], [0, 0]]);   // không có yêu cầu: để nguyên, không đoán
    expect((await call("GET", "/salework")).data).toMatchObject({ items: { ok: true, checked: 3, fixed: 2, fails: 0 } });
    const rev = (await call("GET", "/sync?since=0")).data.rev;
    await cron(); await rounds();
    expect((await call("GET", "/sync?since=" + rev)).data.changes).toEqual([]);
    requests = [];                       // Salework lỗi: giữ nguyên, hỏng 2 lượt liền mới báo một lần
    await cron(); await rounds();
    expect(await digests()).toEqual([]);
    await cron(); await rounds(); await cron(); await rounds();
    expect(await digests()).toHaveLength(1);
    expect(await qty(1)).toEqual([0, 1]);
  });

  it("khách trả 2 món bằng 2 KIỆN: mỗi mã kiện một dòng, mỗi dòng 1 món; quét kiện này không nhận kiện kia; nạp lại không sinh thêm", async () => {
    const A = "841000001001", B = "854000000002";
    orders = [order(1, two)];
    await cron();
    requests = [req(1, "Quần giả", "Be, M", "ĐANG GỬI TRẢ HÀNG", { return_tracking_id: A }), req(1, "Áo giả", "Đen, L", "ĐANG GỬI TRẢ HÀNG", { return_tracking_id: B })];
    const dry = await call("POST", "/admin/salework", { items: true });
    expect(dry.data).toMatchObject({ dry: true, fixed: 1, split: [{ order: code(1), track: B, qty: [1, 0] }] });
    expect(await parcels()).toHaveLength(1);
    const told = await inDo(async (i) => { let n = 0; const old = i.broadcast; i.broadcast = () => { n++; }; await i.saleworkItems(false, ""); i.broadcast = old; return n; });
    expect(told).toBe(1);                // có đổi thì báo máy tính, điện thoại tải lại ngay
    await cron(); await rounds();
    const row = async (t: string) => (await parcels()).find((p) => p.returnTrack === t);
    expect((await row(A)).items.map((i: any) => i.returnedQty)).toEqual([0, 1]);
    expect(await row(B)).toMatchObject({ status: "Chưa về", recvDate: "", photoId: "", orderId: code(1), platform: "TikTok" });
    expect((await row(B)).items.map((i: any) => i.returnedQty)).toEqual([1, 0]);
    await call("POST", "/ops", { ops: [{ opId: crypto.randomUUID(), type: "scan", code: B }] }, phone);
    expect((await row(B)).recvDate).not.toBe("");
    expect((await row(A)).recvDate).toBe("");
    const rev = (await call("GET", "/sync?since=0")).data.rev;
    await cron(); await rounds();
    expect(await parcels()).toHaveLength(2);
    expect((await call("GET", "/sync?since=" + rev)).data.changes).toEqual([]);
  });

  it("đã nhận đủ 2 món nhưng khách gửi 2 kiện: sửa về đúng món của kiện đã nhận, thêm kiện kia Chưa về; đơn một kiện và kiện người dùng đã xóa thì không đụng", async () => {
    const A = "841000001001", B = "854000000002";
    orders = [order(1, two), order(2, two)];
    await cron();
    for (const t of [A, "841000001002"]) await call("POST", "/ops", { ops: [{ opId: crypto.randomUUID(), type: "scan", code: t }] }, phone);
    const before = await mine(1);
    requests = [req(1, "Quần giả", "Be, M", "TRẢ HÀNG HOÀN TIỀN THÀNH CÔNG", { return_tracking_id: A }), req(1, "Áo giả", "Đen, L", "TRẢ HÀNG HOÀN TIỀN THÀNH CÔNG", { return_tracking_id: B }), req(2, "Áo giả", "Đen, L")];
    expect((await call("POST", "/admin/salework", { items: true, run: true })).data).toMatchObject({ checked: 0 });
    expect((await call("POST", "/admin/salework", { items: true, days: 30, orders: [code(2)] })).data).toMatchObject({ checked: 1, split: [] });
    expect((await call("POST", "/admin/salework", { items: true, run: true, days: 30 })).data).toMatchObject({ checked: 2, fixed: 1, split: [{ track: B }] });
    const [a, b] = [(await parcels()).find((p) => p.returnTrack === A), (await parcels()).find((p) => p.returnTrack === B)];
    expect(a).toMatchObject({ id: before.id, status: before.status, recvDate: before.recvDate });
    expect(a.items.map((i: any) => i.returnedQty)).toEqual([0, 1]);
    expect(b).toMatchObject({ status: "Chưa về", recvDate: "" });
    expect(await qty(2)).toEqual([1, 1]);
    await call("POST", "/ops", { ops: [{ opId: crypto.randomUUID(), type: "delete", id: b.id }] });
    expect((await parcels()).find((p) => p.id === b.id).isDeleted).toBe(true);
    expect((await call("POST", "/admin/salework", { items: true, run: true, days: 30 })).data).toMatchObject({ fixed: 0, split: [] });
  });

  it("nhiều đơn thì chia đợt, đợt nào cũng dưới 50 lần gọi ra ngoài; tra đủ hết rồi thôi", async () => {
    orders = Array.from({ length: 30 }, (_, i) => order(i + 1, { ...two, delivery: { id: `8400000${90000 + i}`, logistic: "J&T" } }));
    requests = orders.map((_, i) => req(i + 1, "Quần giả", "Be, M"));
    await cron();
    const real = globalThis.fetch; let calls = 0; const most: number[] = [];
    vi.stubGlobal("fetch", (u: any, i: any) => { calls++; return (real as any)(u, i); });
    await inDo(async (i, st) => { while (await st.storage.getAlarm() !== null) { calls = 0; await st.storage.deleteAlarm(); await i.alarm(); most.push(calls); } });
    expect(Math.max(...most)).toBeLessThan(45);
    expect((await parcels()).every((p) => p.items.map((x: any) => x.returnedQty).join() === "0,1")).toBe(true);
    expect((await call("GET", "/salework")).data.items).toMatchObject({ checked: 30, fixed: 30 });
  });

  it("kiện đã nhận không bị đụng; chạy khô không ghi", async () => {
    orders = [order(1, two)];
    await cron();
    orders = [order(1, { ...two, partial_return: true })]; requests = [req(1, "Quần giả", "Be, M")];
    const dry = await call("POST", "/admin/salework", { list: true });
    expect(dry.data).toMatchObject({ dry: true, partialFixed: 1, partialChanges: [{ order: code(1), before: [1, 1], after: [0, 1] }] });
    expect((await mine(1)).items.map((i: any) => i.returnedQty)).toEqual([1, 1]);
    await call("POST", "/ops", { ops: [{ opId: crypto.randomUUID(), type: "scan", code: "841000001001" }] }, phone);
    await cron();
    expect((await mine(1)).items.map((i: any) => i.returnedQty)).toEqual([1, 1]);
  });
});

describe("khôi phục lượt nhận ở app cũ (chủ dự án duyệt 01/01/2027)", () => {
  it("chạy thử không ghi; chỉ sửa kiện còn chờ, đúng mã, chưa ai sửa; giữ giờ nhận gốc; chạy lại không đổi gì", async () => {
    orders = [1, 2, 3, 4, 5].map((n) => order(n));
    await cron();
    const ps = await parcels(), of = (n: number) => ps.find((p) => p.orderId === code(n));
    await call("POST", "/ops", { ops: [{ opId: crypto.randomUUID(), type: "scan", code: "841000001002" }] }, phone);
    await call("POST", "/ops", { ops: [{ opId: crypto.randomUUID(), type: "setStatus", id: of(3).id, status: "Bị mất" }, { opId: crypto.randomUUID(), type: "setStatus", id: of(3).id, status: "Chưa trả" }] });
    const recv = "25/11/2026 16:12:35", it1 = (n: number, o: object = {}) => ({ id: of(n).id, order: code(n), track: `84100000${1000 + n}`, recv, ...o });
    const items = [it1(1), it1(2), it1(3), it1(4, { track: "841000009999" }), it1(5, { recv: "25/11" }), { ...it1(1), id: "khongco" }];
    const skipped = { "không còn chờ": 1, "đã có người sửa": 1, "mã không khớp": 1, "giờ nhận sai": 1, "không thấy": 1 };
    const before = await parcels();
    expect((await call("POST", "/admin/legacy-received", { items })).data).toMatchObject({ run: false, count: 1, skipped });
    expect(await parcels()).toEqual(before);
    expect((await call("POST", "/admin/legacy-received", { items, run: true }, phone)).status).toBe(403);
    expect((await call("POST", "/admin/legacy-received", { items, run: true })).data).toMatchObject({ run: true, count: 1, skipped });
    const after = await parcels();
    expect(after.find((p) => p.orderId === code(1))).toMatchObject({ id: of(1).id, status: "Hàng đã trả", recvDate: recv });
    for (const n of [2, 3, 4, 5]) expect(after.find((p) => p.orderId === code(n))).toEqual(before.find((p) => p.orderId === code(n)));
    expect((await call("POST", "/admin/legacy-received", { items, run: true })).data.count).toBe(0);
    await cron();
    expect((await parcels()).find((p) => p.orderId === code(1))).toMatchObject({ status: "Hàng đã trả", recvDate: recv });
  });
});

describe("TikTok đã hoàn tiền cho khách mà kho chưa nhận (chủ dự án duyệt 31/12/2026)", () => {
  const DAY = 86_400_000, DONE = "TRẢ HÀNG HOÀN TIỀN THÀNH CÔNG";
  const rq = (n: number, daysAgo: number, o: object = {}) => ({ ordersn: code(n), returnsn: "R" + n, status: DONE, return_tracking_id: `84100000${1000 + n}`,
    update_time: Math.floor((Date.now() - daysAgo * DAY) / 1000), return_item_list: [], buyer: "NGUOI MUA GIA", ...o });
  const extra = async (n: number) => (await parcels()).find((p) => p.orderId === code(n)).extra?.refundedAt ?? "";
  const mark = async (run: boolean, more: object = {}) => (await call("POST", "/admin/salework", { refunded: true, run, ...more })).data;

  it("chỉ ghi kiện còn chờ, đúng mã vận đơn hoàn, đã hoàn tiền đủ lâu; không đổi trạng thái; chạy khô không ghi; nạp lại không mất", async () => {
    orders = [1, 2, 3, 4, 5, 6].map((n) => order(n));
    await cron();
    await call("POST", "/ops", { ops: [{ opId: crypto.randomUUID(), type: "scan", code: "841000001002" }] }, phone);
    requests = [rq(1, 12), rq(2, 12), rq(3, 9), rq(4, 12, { status: "ĐANG XỬ LÝ" }), rq(5, 12, { return_tracking_id: "841000009999" }), rq(6, 12, { update_time: null })];
    const before = (await parcels()).find((p) => p.orderId === code(1));
    expect(await mark(false)).toMatchObject({ ok: true, dry: true, refunded: 4, marked: 1 });
    expect(await extra(1)).toBe("");
    expect(await mark(true)).toMatchObject({ ok: true, marked: 1 });
    expect(await extra(1)).toMatch(/^\d{2}\/\d{2}\/\d{4} \d{2}:\d{2}$/);
    for (const n of [2, 3, 4, 5, 6]) expect(await extra(n), "đơn " + n).toBe("");
    const after = (await parcels()).find((p) => p.orderId === code(1));
    expect(after).toMatchObject({ status: before.status, platformStatus: before.platformStatus, recvDate: "", returnedAt: before.returnedAt });
    const kept = await extra(1);
    expect(await mark(true)).toMatchObject({ marked: 0 });
    await cron();
    expect(await extra(1)).toBe(kept);
    expect(JSON.stringify(await parcels())).not.toContain("NGUOI MUA");
    // hàng về thật thì quét nhận bình thường
    await call("POST", "/ops", { ops: [{ opId: crypto.randomUUID(), type: "scan", code: "841000001001" }] }, phone);
    expect((await parcels()).find((p) => p.orderId === code(1)).status).toBe("Hàng đã trả");
  });

  it("danh sách chạy khô có mã đơn, mã vận đơn, giờ hoàn tiền; điện thoại không được gọi", async () => {
    await cron();
    requests = [rq(1, 12)];
    const r = await mark(false, { list: true });
    expect(r.list).toMatchObject([{ order: code(1), track: "841000001001" }]);
    expect((await call("POST", "/admin/salework", { refunded: true }, phone)).status).toBe(403);
  });

  it("lượt tối: yêu cầu từ 11 tới 59 ngày trước đều được soát, không sót ở chỗ giáp hai khoảng", async () => {
    const asked = [11, 20, 28, 29, 35, 44, 45, 58];
    orders = asked.map((_, i) => order(i + 1));
    await cron();
    await inDo(async (i, st) => { await st.storage.deleteAlarm(); st.storage.sql.exec("DELETE FROM meta WHERE k LIKE 'salework%due'"); });
    requests = asked.map((d, i) => rq(i + 1, 10.5, { created: Date.now() - d * DAY }));
    byDay = true;
    await inDo(async (i, st) => {
      st.storage.sql.exec("INSERT INTO meta(k, v) VALUES ('salework_refund_due', '1') ON CONFLICT(k) DO UPDATE SET v = '1'");
      await i.alarm();
      let n = 0; while (await st.storage.getAlarm() !== null && n++ < 5) { await st.storage.deleteAlarm(); await i.alarm(); }
    });
    for (let n = 1; n <= asked.length; n++) expect(await extra(n), "yêu cầu " + asked[n - 1] + " ngày trước").not.toBe("");
    expect((await call("GET", "/salework")).data.refunded).toMatchObject({ ok: true, part: 3, marked: 8, fails: 0 });
  });

  it("lượt tối: tự chạy một lần sau các bước khác; lượt ngày không chạy; hỏng 2 tối liền mới báo", async () => {
    const drain = () => inDo(async (i, st) => { let n = 0; while (await st.storage.getAlarm() !== null && n++ < 12) { await st.storage.deleteAlarm(); await i.alarm(); } });
    const evening = (on: boolean) => inDo((i) => { i.isEvening = () => on; });
    requests = [rq(1, 12)];
    await evening(false); await cron(); await drain();
    expect(await extra(1)).toBe("");
    await evening(true); await cron(); await drain();
    expect(await extra(1)).not.toBe("");
    expect((await call("GET", "/salework")).data.refunded).toMatchObject({ ok: true, marked: 1, fails: 0 });
    requests = [];
    await cron(); await drain();
    expect((await digests()).some((d) => d.text.includes("hoàn tiền"))).toBe(false);
    await cron(); await drain();
    expect((await digests()).filter((d) => d.text.includes("hoàn tiền"))).toHaveLength(1);

  });
});

describe("đường đi của kiện TikTok khách trả + hạn khiếu nại (chủ dự án duyệt 01/01/2027)", () => {
  const DAY = 86_400_000, ago = (d: number) => Math.floor((Date.now() - d * DAY) / 1000);
  const step = (event: string, d: number) => ({ event, create_time: ago(d), description: "x", role: "BUYER", note: "NGUOI MUA GIA nhắn", images: ["http://anh"] });
  const rq = (n: number, status: string, steps: object[], o: object = {}) => ({ ordersn: code(n), returnsn: "R" + n, status, return_tracking_id: `84100000${1000 + n}`, update_time: ago(0), return_item_list: [], reverse_record_list: steps, ...o });
  const A = "SELLER_AGGREE_RETURN", S = "BUYER_SHIPPED", R = "REFUND_SUCCESS", D = "SELLER_REJECT_RECEIVE_DELIVERED_TIMEOUT", U = "SELLER_REJECT_RECEIVE_TIMEOUT";
  const SENDING = "ĐANG GỬI TRẢ HÀNG", OK = "CHẤP NHẬN HOÀN", DONE = "TRẢ HÀNG HOÀN TIỀN THÀNH CÔNG", OFF = "HUỶ YÊU CẦU HOÀN";
  const extra = async (n: number) => (await parcels()).find((p) => p.orderId === code(n)).extra ?? {};
  const run = async (real = true, more: object = {}) => (await call("POST", "/admin/salework", { track: true, run: real, ...more })).data;
  const days = (e: any, k: string) => { const [, d, m, y, h, i] = /(\d+)\/(\d+)\/(\d+) (\d+):(\d+)/.exec(e[k])!; return Math.round((Date.UTC(+y!, +m! - 1, +d!, +h! - 7, +i!) - Date.now()) / DAY * 10) / 10; };

  it("phân đúng ba loại hạn, bỏ kiện đã nhận; không đổi trạng thái; chạy khô không ghi; chạy lại không ghi thêm; nạp lại không mất", async () => {
    orders = [1, 2, 3, 4, 5].map((n) => order(n));
    await cron();
    await call("POST", "/ops", { ops: [{ opId: crypto.randomUUID(), type: "scan", code: "841000001005" }] }, phone);
    requests = [rq(1, DONE, [step(A, 7), step(S, 6), step(R, 6)]), rq(2, SENDING, [step(A, 7), step(S, 6)]), rq(3, DONE, [step(A, 9), step(S, 8), step(R, 8), step(D, 3)]),
      rq(4, DONE, [step(A, 17), step(S, 16), step(U, 2), step(R, 2)]), rq(5, SENDING, [step(A, 7), step(S, 6)])];
    const before = await parcels();
    expect(await run(false, { list: true })).toMatchObject({ ok: true, dry: true, shipped: 4, open: 3, marked: 4 });
    expect(await parcels()).toEqual(before);
    expect(await run()).toMatchObject({ marked: 4 });
    const [e1, e2, e3, e4] = [await extra(1), await extra(2), await extra(3), await extra(4)];
    expect([days(e1, "claimFrom"), days(e1, "claimTo"), e1.claimWhy]).toEqual([-1, 6, "late"]);       // hoàn tiền nhanh: ngày 6 tới 12
    expect([days(e2, "claimFrom"), days(e2, "claimTo"), e2.claimWhy, e2.rtRefunded]).toEqual([8, 15, "late", undefined]);   // cần shop duyệt: ngày 15 tới 21
    expect([days(e3, "claimFrom"), days(e3, "claimTo"), e3.claimWhy]).toEqual([-5, 2, "delivered"]);   // sàn báo đã giao: 7 ngày từ lúc giao
    expect([days(e4, "claimFrom"), days(e4, "claimTo"), e4.claimWhy]).toEqual([-2, 5, "late"]);
    expect((await extra(5)).rtShipped).toBeUndefined();
    const after = await parcels();
    for (const n of [1, 2, 3, 4]) expect(after.find((p) => p.orderId === code(n))).toMatchObject({ status: before.find((p) => p.orderId === code(n)).status, returnedAt: "", recvDate: "" });
    expect(await run()).toMatchObject({ marked: 0 });
    await cron();
    expect(await extra(1)).toEqual(e1);
    expect(JSON.stringify(await parcels())).not.toContain("NGUOI MUA");
  });

  it("đơn cần shop duyệt đã giao, quá 2 ngày không từ chối: không bịa hạn 7 ngày", async () => {
    orders = [order(1), order(2)];
    await cron();
    requests = [rq(1, DONE, [step(A, 9), step(S, 6), step(D, 1), step(R, 1)]), rq(2, SENDING, [step(A, 9), step(S, 6), step(D, 1)])];
    expect(await run()).toMatchObject({ marked: 2, open: 0 });
    for (const n of [1, 2]) { const e = await extra(n); expect([e.claimWhy, e.claimFrom, e.claimTo]).toEqual(["reviewed", undefined, undefined]); }
  });

  it("khách chưa gửi: khớp theo mã đơn khi chỉ có một kiện; gửi rồi thì ghi tiếp; khách huỷ thì bỏ các mốc", async () => {
    const none = { delivery: { id: "840000001001", tracking_return: "", logistic: "J&T" } };
    orders = [order(1, none), order(2)];
    await cron();
    requests = [rq(1, OK, [step(A, 2)], { return_tracking_id: "" }), rq(2, OK, [step(A, 2)], { return_tracking_id: "" })];
    expect(await run()).toMatchObject({ accepted: 1, marked: 1 });
    expect(Object.keys(await extra(1))).toContain("rtAccepted");
    expect((await extra(1)).claimTo).toBeUndefined();
    orders = [order(1), order(2)];
    await cron();
    requests = [rq(1, SENDING, [step(A, 2), step(S, 1)])];
    await run();
    expect(days(await extra(1), "rtShipped")).toBe(-1);
    requests = [rq(1, OFF, [step(A, 2), step(S, 1)])];
    expect(await run()).toMatchObject({ cancelled: 1, marked: 1 });
    expect((await extra(1)).rtAccepted).toBeUndefined();
    // huỷ rồi xin lại cùng mã: theo yêu cầu còn hiệu lực, chạy lại không ghi qua ghi lại
    requests = [rq(1, SENDING, [step(A, 2), step(S, 1)], { update_time: ago(1) }), rq(1, OFF, [step(A, 4)], { returnsn: "R0" })];
    expect(await run()).toMatchObject({ marked: 1 });
    expect(await run()).toMatchObject({ marked: 0 });
  });

  it("yêu cầu cũ đã huỷ nằm ở đợt quét sau không xoá mốc của yêu cầu mới", async () => {
    orders = [order(1, { delivery: { id: "840000001001", tracking_return: "", logistic: "J&T" } })];
    await cron();
    requests = [rq(1, OK, [step(A, 3)], { return_tracking_id: "", update_time: ago(3) })];
    expect(await run()).toMatchObject({ marked: 1 });
    const kept = await extra(1);
    requests = [rq(1, OFF, [step(A, 15)], { returnsn: "R0", return_tracking_id: "", update_time: ago(5) })];
    expect(await run()).toMatchObject({ cancelled: 0, marked: 0 });
    expect(await extra(1)).toEqual(kept);
    requests = [rq(1, OFF, [step(A, 3)], { return_tracking_id: "", update_time: ago(1) })];   // huỷ đúng yêu cầu đang theo: bỏ mốc
    expect(await run()).toMatchObject({ cancelled: 1, marked: 1 });
  });

  it("tự chạy sau mỗi lượt lấy đơn; hỏng 2 lượt liền mới báo một lần; điện thoại không được gọi", async () => {
    const drain = () => inDo(async (i, st) => { let n = 0; while (await st.storage.getAlarm() !== null && n++ < 12) { await st.storage.deleteAlarm(); await i.alarm(); } });
    requests = [rq(1, SENDING, [step(A, 3), step(S, 2)])];
    await cron(); await drain();
    expect((await extra(1)).rtShipped).toBeTruthy();
    expect((await call("GET", "/salework")).data.track).toMatchObject({ ok: true, part: 1, fails: 0 });
    requests = [];
    await cron(); await drain();
    expect((await digests()).filter((d) => d.text.includes("Hạn khiếu nại"))).toHaveLength(0);
    await cron(); await drain(); await cron(); await drain();
    expect((await digests()).filter((d) => d.text.includes("Hạn khiếu nại"))).toHaveLength(1);
    expect((await call("POST", "/admin/salework", { track: true }, phone)).status).toBe(403);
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

  it("đơn hủy do Shopee giao: chạy khô không ghi; theo lịch chạy riêng sau phần đơn hoàn; hỏng 2 lượt liền mới báo", async () => {
    await SELF.fetch(BASE + "/import", { method: "POST", headers: { "Content-Type": "application/json", "X-Import-Key": "test-import-key" }, body: JSON.stringify({ source: "sheet", signature: "s", parcels: [
      parcel("a", "2612280000AAAA", { orderType: "Đơn hủy" }), parcel("b", "2612280000BBBB", { orderType: "Đơn hủy" }), parcel("c", "2612280000CCCC", { orderType: "Đơn hủy" })] }) });
    await call("POST", "/ops", { ops: [{ opId: crypto.randomUUID(), type: "scan", code: "SPXVNc" }] }, phone);
    cancels = [sp("2612280000AAAA"), sp("2612280000BBBB", { fulfillment_flag: "fulfilled_by_local_seller" }), sp("2612280000CCCC")];
    const before = await status();
    expect((await call("POST", "/admin/salework", { cancelled: true })).data).toMatchObject({ ok: true, dry: true, read: 3, orders: 2, found: 2, closed: 1, received: 1 });
    expect(await status()).toEqual(before);
    const fire = () => inDo(async (i, st) => { const at = await st.storage.getAlarm(); await st.storage.deleteAlarm(); if (at !== null) await i.alarm(); return at !== null; });
    await cron();
    expect(await status()).toMatchObject(before);
    expect(await fire()).toBe(true);
    expect(await status()).toMatchObject({ ...before, a: "Không cần nhận" });
    expect((await call("GET", "/salework")).data).toMatchObject({ ok: true, cancelled: { ok: true, closed: 1, fails: 0 } });
    expect(await fire()).toBe(true);    // phần tra món trả của đơn TikTok
    expect(await fire()).toBe(true);    // đường đi của kiện khách trả
    expect(await fire()).toBe(false);   // xong thì không hẹn thêm
    cancels = [sp("2612280000BBBB", { fulfillment_flag: undefined })];
    await cron(); await fire();
    expect(await digests()).toEqual([]);
    await cron(); await fire(); await cron(); await fire();
    expect(await digests()).toHaveLength(1);
    expect((await digests())[0]!.text).toContain("đơn hủy Shopee");
    expect((await status()).b).toBe("Chưa trả");
  });

  it("đơn hủy Shopee: chỉ tính đơn đã quét xác nhận đóng gói, chạy thử không ghi gì", async () => {
    const c = (n: number, history: object[], o: object = {}) => ({ code: `261229FAKE00${n}`, channel: "Shopee", fulfillment_flag: "fulfilled_by_local_seller", customer: { name: "NGUOI MUA GIA" },
      delivery: { id: `SPXVN0000000${n}` }, shopee: { items: [{ item_name: "Áo giả", model_name: "Đen,L", amount: 1 }] }, historyState: history, ...o });
    const scan = { state: "CHỜ GỬI HÀNG", note: "Đóng xong hàng", userId: "NHAN VIEN GIA", updatedAt: "2026-12-29T02:00:00.000Z" };
    cancels = [c(1, [{ state: "ĐANG ĐÓNG GÓI", note: "Chuyển trạng thái" }, scan, { state: "HỦY" }]),
      c(2, [{ state: "ĐANG ĐÓNG GÓI" }, { state: "HỦY" }]),                                  // in đơn rồi nhưng chưa quét đóng gói
      c(3, [{ state: "CHỜ GỬI HÀNG", note: "Shopee cập nhật" }]),                            // sàn tự đổi, không ai quét
      c(4, [scan], { fulfillment_flag: "fulfilled_by_shopee" })];
    const r = (await call("POST", "/admin/salework", { packed: true, orders: ["261229fake002"] })).data;
    expect(r).toMatchObject({ ok: true, dry: true, read: 4, local: 3, packed: 1, unpackedWithTrack: 2 });
    expect(r.missing).toEqual([expect.objectContaining({ code: "261229FAKE001", track: "SPXVN00000001", packedAt: "2026-12-29T02:00:00.000Z" })]);
    expect(r.look).toEqual([expect.objectContaining({ code: "261229FAKE002", packedAt: "" })]);
    expect(JSON.stringify(r)).not.toMatch(/NGUOI MUA/);
    expect(await parcels()).toEqual([]);
  });

  it("người đóng gói: đơn hủy Shopee và đơn hoàn TikTok ghi đúng người quét + giờ; không quét thì để trống; nhập lại không mất", async () => {
    const scan = (userId: string, updatedAt: string) => ({ state: "CHỜ GỬI HÀNG", note: "Đóng xong hàng", userId, updatedAt });
    const other = { state: "ĐANG ĐÓNG GÓI", note: "In đơn", userId: "shopgia/nguoi-in", updatedAt: "2026-12-29T01:00:00.000Z" };
    const c = (n: number, history: object[]) => ({ code: `261229DGOI00${n}`, channel: "Shopee", fulfillment_flag: "fulfilled_by_local_seller", createdAt: "2026-12-28T11:59:00.000Z", totalPrice: 1000,
      delivery: { id: `SPXVN3000000${n}` }, shopee: { items: [{ item_name: "Áo giả", model_name: "Đen,L", amount: 1 }] }, historyState: history });
    cancels = [c(1, [other, scan("shopgia/lan", "2026-12-29T02:00:00.000Z"), scan("shopgia/hoa", "2026-12-29T03:30:00.000Z")])];
    orders = [order(1, { historyState: [other, scan("minh@example.com", "2026-12-20T09:05:00.000Z")] }), order(2, { historyState: [other] })];
    expect((await call("POST", "/admin/salework", { packed: true, run: true })).data).toMatchObject({ ok: true, added: 1, packSet: 1, packers: { hoa: 1 } });
    await cron();
    const pack = async () => Object.fromEntries((await parcels()).map((p: any) => [p.orderId, [p.extra.packedBy, p.extra.packedAt]]));
    const right = { "261229DGOI001": ["hoa", "29/12/2026 10:30"], [code(1)]: ["minh", "20/12/2026 16:05"], [code(2)]: [undefined, undefined] };
    expect(await pack()).toEqual(right);
    const rev = (await call("GET", "/sync?since=0")).data.rev;
    orders = orders.map((o) => ({ ...o, historyState: [] }));   // lượt sau Salework không còn trả lịch sử: giữ tên đã ghi
    await cron();
    expect(await pack()).toEqual(right);
    expect((await call("POST", "/admin/salework", { packed: true, run: true })).data).toMatchObject({ packSet: 0 });
    expect((await call("GET", "/sync?since=0")).data.rev).toBe(rev);
  });

  it("đơn hủy Shopee đã đóng gói: ghi đủ mã, tên, màu, size; chạy lại, Sheet gửi lại đều không trùng; đơn đã xóa không sống lại", async () => {
    const scan = { state: "CHỜ GỬI HÀNG", note: "Đóng xong hàng", updatedAt: "2026-12-29T02:00:00.000Z" };
    const c = (n: number, items: object[], history: object[] = [scan]) => ({ code: `261229FAKE00${n}`, channel: "Shopee", fulfillment_flag: "fulfilled_by_local_seller", createdAt: "2026-12-28T11:59:00.000Z", totalPrice: 250000,
      customer: { name: "NGUOI MUA GIA" }, delivery: { id: `SPXVN0000000${n}` }, shopee: { items }, historyState: history });
    cancels = [c(1, [{ item_name: "Áo giả A", model_name: "Tiêu Đậm,L", amount: 1 }]),
      c(2, [{ item_name: "Áo giả A", model_name: "Nâu,M", amount: 1 }, { item_name: "Quần giả B", model_name: "Đen,XL", amount: 2 }]),
      c(3, [{ item_name: "Áo giả A", model_name: "Đen,L", amount: 1 }], [])];
    expect((await call("POST", "/admin/salework", { packed: true })).data).toMatchObject({ ok: true, dry: true, added: 2 });
    expect(await parcels()).toEqual([]);
    expect((await call("POST", "/admin/salework", { packed: true, run: true })).data).toMatchObject({ ok: true, dry: false, added: 2 });
    const by = async () => Object.fromEntries((await parcels()).map((p: any) => [p.orderId, p]));
    const one = (await by())["261229FAKE001"], two = (await by())["261229FAKE002"];
    expect(Object.keys(await by())).toHaveLength(2);
    expect(one).toMatchObject({ platform: "Shopee", orderType: "Đơn hủy", status: "Chưa trả", price: 250000 });
    expect(one.trackingCodes).toContain("SPXVN00000001");
    expect(one.items).toEqual([expect.objectContaining({ product: "Áo giả A", color: "Tiêu Đậm", size: "L", qty: 1 })]);
    expect(two.items.map((i: any) => [i.product, i.color, i.size, i.qty])).toEqual([["Áo giả A", "Nâu", "M", 1], ["Quần giả B", "Đen", "XL", 2]]);
    expect(JSON.stringify(await parcels())).not.toContain("NGUOI MUA");
    expect((await call("POST", "/admin/salework", { packed: true, run: true })).data).toMatchObject({ ok: true, added: 0 });
    // Sheet gửi chính đơn đó sau (chưa có màu, size, mã vận đơn): cập nhật, không thêm dòng, không mất dữ liệu
    const { id: _id, ...again } = one;
    await SELF.fetch(BASE + "/import/sheet", { method: "POST", headers: { "X-Import-Key": "test-import-key", Authorization: "Bearer test-import-key", "Content-Type": "application/json" },
      body: JSON.stringify({ parcels: [{ ...again, track: "", forwardTrack: "", returnTrack: "", trackingCodes: [], items: [{ product: "Áo giả A", color: "", size: "", qty: 1, returnedQty: 1 }] }] }) }).then(async (r) => expect([r.status, ((await r.json()) as any).added]).toEqual([200, 0]));
    expect(Object.keys(await by())).toHaveLength(2);
    expect((await parcels())).toHaveLength(2);
    expect((await by())["261229FAKE001"]).toMatchObject({ trackingCodes: ["SPXVN00000001"], items: [expect.objectContaining({ color: "Tiêu Đậm", size: "L" })] });
    await call("POST", "/ops", { ops: [{ opId: crypto.randomUUID(), type: "delete", id: two.id }] });
    expect((await call("POST", "/admin/salework", { packed: true, run: true })).data).toMatchObject({ ok: true, added: 0 });
  });

  it("đơn hủy Shopee: giờ hủy lấy từ mốc HỦY của Salework chứ không phải giờ đặt; sửa cả đơn cũ, Sheet gửi lại không ghi đè", async () => {
    const at = (state: string, updatedAt: string, note = "") => ({ state, note, updatedAt });
    const scan = at("CHỜ GỬI HÀNG", "2026-12-28T09:00:00.000Z", "Đóng xong hàng"), cancel = at("HỦY", "2026-12-29T03:25:10.000Z");
    const c = (n: number, history: object[]) => ({ code: `261228GIO00${n}`, channel: "Shopee", fulfillment_flag: "fulfilled_by_local_seller", createdAt: "2026-12-28T07:07:00.000Z", totalPrice: 1000,
      delivery: { id: `SPXVN2000000${n}` }, shopee: { items: [{ item_name: "Áo giả", model_name: "Đen,L", amount: 1 }] }, historyState: history });
    const sheet = (list: object[]) => SELF.fetch(BASE + "/import/sheet", { method: "POST", headers: { "X-Import-Key": "test-import-key", Authorization: "Bearer test-import-key", "Content-Type": "application/json" }, body: JSON.stringify({ parcels: list }) });
    const row = (n: number, returnDate = "28/12/2026 14:07") => ({ orderId: `261228GIO00${n}`, platform: "Shopee", orderType: "Đơn hủy", status: "Chưa trả", shipDate: "28/12/2026 14:07", returnDate, track: `SPXVN2000000${n}`,
      items: [{ product: "Áo giả", color: "Đen", size: "L", qty: 1, returnedQty: 1 }] });
    // 2: chưa đóng gói, giờ sai; 3: giờ đã có sẵn và khác giờ đặt; 4: Salework không ghi mốc hủy
    expect((await sheet([row(2), row(3, "29/12/2026 08:00"), row(4)])).status).toBe(200);
    cancels = [c(1, [scan, cancel]), c(2, [cancel]), c(3, [cancel]), c(4, [scan])];
    const dates = async () => Object.fromEntries((await parcels()).map((p: any) => [p.orderId.slice(-1), p.returnDate]));
    expect((await call("POST", "/admin/salework", { packed: true })).data).toMatchObject({ ok: true, dry: true, added: 1, dated: 1, noCancelTime: 1 });
    expect(await dates()).toEqual({ 2: "28/12/2026 14:07", 3: "29/12/2026 08:00", 4: "28/12/2026 14:07" });
    expect((await call("POST", "/admin/salework", { packed: true, run: true })).data).toMatchObject({ ok: true, added: 1, dated: 1 });
    const right = { 1: "29/12/2026 10:25", 2: "29/12/2026 10:25", 3: "29/12/2026 08:00", 4: "28/12/2026 14:07" };
    expect(await dates()).toEqual(right);
    expect((await parcels()).find((p: any) => p.orderId.endsWith("1")).shipDate).toBe("28/12/2026 14:07");
    expect((await sheet([row(1), row(2), row(3)])).status).toBe(200);
    expect(await dates()).toEqual(right);
    expect(await parcels()).toHaveLength(4);
    expect((await call("POST", "/admin/salework", { packed: true, run: true })).data).toMatchObject({ added: 0, dated: 0 });
  });

  it("theo lịch: sau lượt đơn hủy thì tự thêm đơn đã đóng gói còn thiếu; Salework đổi dấu quét thì báo lỗi chứ không im", async () => {
    const scan = { state: "CHỜ GỬI HÀNG", note: "Đóng xong hàng", updatedAt: "2026-12-29T02:00:00.000Z" };
    const c = (n: number, history: object[]) => ({ code: `261229GIA${String(n).padStart(4, "0")}`, channel: "Shopee", fulfillment_flag: "fulfilled_by_local_seller", createdAt: "2026-12-28T11:59:00.000Z", totalPrice: 1000,
      delivery: { id: `SPXVN1000${String(n).padStart(4, "0")}` }, shopee: { items: [{ item_name: "Áo giả", model_name: "Đen,L", amount: 1 }] }, historyState: history });
    cancels = [c(1, [scan])];
    await inDo(async (inst, st) => { st.storage.sql.exec("INSERT INTO meta(k, v) VALUES ('salework_cancel_due', '1') ON CONFLICT(k) DO UPDATE SET v = '1'"); await inst.alarm(); });
    expect((await parcels()).map((p: any) => p.orderId)).toEqual(["261229GIA0001"]);
    expect((await call("GET", "/salework")).data.packed).toMatchObject({ ok: true, added: 1, fails: 0 });
    cancels = Array.from({ length: 50 }, (_, i) => c(i + 1, [{ state: "CHỜ GỬI HÀNG", note: "Cách ghi mới" }]));
    for (let i = 0; i < 2; i++) await inDo((inst) => inst.saleworkPackedStep());
    expect((await digests()).filter((d) => d.text.includes("đơn hủy Shopee đã đóng gói"))).toHaveLength(1);
  });
});
