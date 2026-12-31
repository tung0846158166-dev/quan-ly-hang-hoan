/// <reference types="@cloudflare/vitest-pool-workers/types" />
// Tách khỏi api.test.ts: vitest-pool-workers bọc lại lớp Durable Object thêm một lớp Proxy mỗi lần dựng; chạy quá ~90 test trong một tệp thì tràn ngăn xếp (RangeError). Mỗi tệp một môi trường riêng nên không bị.
import { env, runInDurableObject, SELF } from "cloudflare:test";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import worker, { type Env } from "../src/index";
import type { ShopDO } from "../src/shop";

const E = env as unknown as Env;

const BASE = "https://w.example/v1";

async function call(method: string, path: string, body?: unknown, token?: string, extraHeaders: Record<string, string> = {}) {
  const headers: Record<string, string> = { ...extraHeaders };
  if (token) headers["Authorization"] = `Bearer ${token}`;
  if (body !== undefined) headers["Content-Type"] = "application/json";
  const res = await SELF.fetch(BASE + path, { method, headers, body: body === undefined ? undefined : JSON.stringify(body) });
  const text = await res.text();
  let data: any = null;
  try { data = text ? JSON.parse(text) : null; } catch { data = text; }
  return { status: res.status, data };
}

const parcel = (id: string, over: Record<string, unknown> = {}) => ({
  id, orderId: "O-" + id, track: "TRK-" + id, platform: "Shopee", orderType: "Trả hàng", status: "Chưa trả", price: 100000,
  items: [{ product: "Áo thun", color: "Đen", size: "M", qty: 1, returnedQty: 0 }], ...over,
});

let owner: string, phoneA: string, phoneB: string, pc: string;

async function pair(ownerToken: string, name: string, kind: "phone" | "pc"): Promise<string> {
  const start = await call("POST", "/pair/start", {}, ownerToken);
  expect(start.status).toBe(200);
  const done = await call("POST", "/pair/complete", { code: start.data.code, deviceName: name, kind });
  expect(done.status).toBe(200);
  return done.data.token as string;
}

async function importParcels(parcels: unknown[], key = "test-import-key") {
  return call("POST", "/import", { source: "sheet", signature: "sig1", parcels }, undefined, { "X-Import-Key": key });
}

const scan = (token: string, code: string, opId = crypto.randomUUID()) =>
  call("POST", "/ops", { ops: [{ opId, type: "scan", code }] }, token).then((r) => ({ ...r, res: r.data?.results?.[0] }));

async function stub() {
  return E.SHOP.get(E.SHOP.idFromName("main"));
}

const TABLES = ["import_issues", "import_log", "ai_digest", "return_watch", "devices","pair_codes", "parcels", "parcel_codes", "ops_done", "audit_log", "scans", "photos", "import_state", "quota"];

// Trạng thái Durable Object được giữ giữa các test: xóa sạch bảng + ảnh trước mỗi test rồi tạo lại thiết bị.
beforeEach(async () => {
  const s = await stub();
  await runInDurableObject(s, (_i: ShopDO, state: DurableObjectState) => {
    for (const t of TABLES) state.storage.sql.exec(`DELETE FROM ${t}`);
    state.storage.sql.exec("UPDATE meta SET v = '0' WHERE k = 'rev'");
    state.storage.sql.exec("DELETE FROM meta WHERE k <> 'rev'");
  });
  const listed = await E.IMAGES.list();
  if (listed.objects.length) await E.IMAGES.delete(listed.objects.map((o: { key: string }) => o.key));
  const b = await call("POST", "/pair/bootstrap", { bootstrapKey: "test-bootstrap-key", deviceName: "Máy chủ", kind: "pc" });
  expect(b.status).toBe(200);
  owner = b.data.token;
  phoneA = await pair(owner, "Điện thoại A", "phone");
  phoneB = await pair(owner, "Điện thoại B", "phone");
  pc = await pair(owner, "Máy tính 1", "pc");
});

describe("cổng AI (khóa chỉ nằm trên cloud)", () => {
  const realFetch = globalThis.fetch;
  let seen: { url: string; auth: string | null; body: string }[] = [];
  const stubUpstream = (status = 200, body: unknown = { choices: [{ message: { role: "assistant", content: "xin chào" } }] }, headers: Record<string, string> = {}) => {
    seen = [];
    vi.stubGlobal("fetch", async (input: RequestInfo | URL, init?: RequestInit) => {
      const url = typeof input === "string" ? input : input instanceof URL ? input.href : input.url;
      if (!url.startsWith("https://api.groq.com") && !url.startsWith("https://generativelanguage.googleapis.com") && !url.startsWith("https://integrate.api.nvidia.com") && !url.startsWith("https://api.cloudflare.com")) return realFetch(input, init);
      seen.push({ url, auth: new Headers(init?.headers).get("Authorization"), body: new TextDecoder().decode(init?.body as ArrayBuffer) });
      return new Response(JSON.stringify(body), { status, headers: { "Content-Type": "application/json", ...headers } });
    });
  };
  afterEach(() => vi.unstubAllGlobals());

  const ask = (token: string | undefined, provider = "groq", body: unknown = { model: "m", messages: [{ role: "user", content: "hi" }] }) =>
    SELF.fetch(`${BASE}/ai/${provider}/chat/completions`, {
      method: "POST", headers: { "Content-Type": "application/json", ...(token ? { Authorization: `Bearer ${token}` } : {}) }, body: JSON.stringify(body),
    });

  it("chuyển tiếp tới Groq bằng khóa của cloud; khóa không bao giờ lộ cho máy khách", async () => {
    stubUpstream();
    const res = await ask(phoneA);
    expect(res.status).toBe(200);
    const text = await res.text();
    expect(text).toContain("xin chào");
    expect(text).not.toContain("test-groq-key");
    expect(seen).toHaveLength(1);
    expect(seen[0]!.url).toBe("https://api.groq.com/openai/v1/chat/completions");
    expect(seen[0]!.auth).toBe("Bearer test-groq-key");     // khóa của cloud, KHÔNG phải token thiết bị
    expect(seen[0]!.auth).not.toContain(phoneA);
    expect(JSON.parse(seen[0]!.body).messages[0].content).toBe("hi");
  });

  it("NVIDIA NIM (tuyến dự phòng cuối): chuyển tiếp tới integrate.api.nvidia.com bằng khóa NVIDIA của cloud", async () => {
    stubUpstream();
    const res = await ask(phoneA, "nvidia");
    expect(res.status).toBe(200);
    expect(seen[0]!.url).toBe("https://integrate.api.nvidia.com/v1/chat/completions");
    expect(seen[0]!.auth).toBe("Bearer test-nvidia-key");
    expect(await res.text()).not.toContain("test-nvidia-key");
    expect((await ask(phoneA, "openai")).status).toBe(404);   // nhà cung cấp lạ: không chuyển tiếp
  });

  it("Cloudflare Workers AI: không có binding AI (máy thử) thì báo chưa cấu hình, không gọi mạng", async () => {
    stubUpstream();
    const res = await ask(phoneA, "cloudflare");
    expect(res.status).toBe(503);
    expect(seen).toHaveLength(0);
  });

  it("cần token thiết bị; chưa cấu hình khóa nhà cung cấp thì báo rõ", async () => {
    stubUpstream();
    expect((await ask(undefined)).status).toBe(401);
    const noKey = await ask(phoneA, "gemini");
    expect(noKey.status).toBe(503);
    expect((await noKey.json() as any).error.code).toBe("ai_not_configured");
    expect(seen).toHaveLength(0);
  });

  it("giữ nguyên mã lỗi và Retry-After của nhà cung cấp để máy khách tự chuyển mô hình/chờ", async () => {
    stubUpstream(429, { error: { message: "Rate limit. Please try again in 659ms." } }, { "Retry-After": "1" });
    const res = await ask(phoneA);
    expect(res.status).toBe(429);
    expect(res.headers.get("Retry-After")).toBe("1");
    expect(JSON.stringify(await res.json())).toContain("659ms");
  });

  it("giới hạn số lượt hỏi AI mỗi ngày cho cả cửa hàng (5 trong thử nghiệm), rồi trả 429", async () => {
    stubUpstream();
    for (let i = 0; i < 5; i++) expect((await ask(phoneA)).status).toBe(200);
    const over = await ask(phoneB);
    expect(over.status).toBe(429);
    expect((await over.json() as any).error.code).toBe("ai_quota");
    const st = (await call("GET", "/ai/status", undefined, owner)).data;
    expect(st).toMatchObject({ groq: true, gemini: false, nvidia: true, cloudflare: false, usedToday: 5, dailyLimit: 5 });
  });

  it("cấu hình AI chung trên cloud: mặc định Gemini cuối; chủ sửa được, mọi máy đọc được; nhân viên không sửa", async () => {
    const st = (await call("GET", "/ai/status", undefined, phoneA)).data;
    expect(st.order).toEqual(["xkiro", "groq", "nvidia", "cloudflare", "gemini"]);
    expect(st.models.gemini).toContain("gemini");
    expect(st.timeoutSec).toBe(25);
    expect((await call("PUT", "/admin/ai-config", { order: ["nvidia"] }, phoneA)).status).toBe(403);
    expect((await call("PUT", "/admin/ai-config", { order: ["openai"] }, owner)).status).toBe(422);
    const ok = await call("PUT", "/admin/ai-config", { order: ["nvidia", "groq"], models: { nvidia: "nvidia/x" }, timeoutSec: 30 }, owner);
    expect(ok.status).toBe(200);
    const after = (await call("GET", "/ai/status", undefined, phoneB)).data;
    expect(after.order).toEqual(["nvidia", "groq", "xkiro", "cloudflare", "gemini"]);   // thiếu thì nối theo mặc định
    expect(after.models.nvidia).toBe("nvidia/x");
    expect(after.models.groq).toContain("gpt-oss");
    expect(after.timeoutSec).toBe(30);
  });

  it("từ chối nội dung rỗng", async () => {
    stubUpstream();
    const res = await SELF.fetch(`${BASE}/ai/groq/chat/completions`, { method: "POST", headers: { Authorization: `Bearer ${phoneA}` }, body: "" });
    expect(res.status).toBe(422);
  });
});

describe("xóa vĩnh viễn từ mục Đã xóa (28/11/2026)", () => {
  it("chỉ chủ shop, chỉ đơn đã xóa; sau đó không khôi phục được, mã không còn khớp, tạo lại được", async () => {
    await importParcels([parcel("x1", { track: "SPXVN000000771" })]);
    const op = (type: string, token = owner) => call("POST", "/ops", { ops: [{ opId: crypto.randomUUID(), type, id: "x1" }] }, token);
    expect((await op("purge")).data.results[0].ok).toBe(false);                    // chưa ở mục Đã xóa
    await op("delete");
    expect((await op("purge", phoneA)).data.results[0].ok).toBe(false);          // nhân viên không được
    expect((await op("purge")).data.results[0].ok).toBe(true);
    expect((await op("restore")).data.results[0].ok).toBe(false);
    const p = ((await call("GET", "/sync?since=0", undefined, owner)).data.changes as any[]).find((c) => c.type === "parcel" && c.parcel.id === "x1").parcel;
    expect(p.extra.purged).toBeTruthy();
    const nw = await call("POST", "/ops", { ops: [{ opId: crypto.randomUUID(), type: "newOrder", code: "SPXVN000000771" }] }, owner);
    expect(nw.data.results[0].result.outcome).toBe("success");                     // mã không còn bị coi là "đã có ở mục Đã xóa"
  });
});

describe("sửa sàn ghi nhầm (28/11/2026, ảnh 32)", () => {
  it("kiện Shopee có mã đơn dạng TikTok (dãy số) đổi sang TikTok; chỉ chủ shop; mã Shopee giữ nguyên", async () => {
    await importParcels([parcel("t1", { orderId: "586975967229543726", platform: "Shopee" }), parcel("s1", { orderId: "2611110XFUC9UB", platform: "Shopee" })]);
    const body = { confirm: "SUA_SAN_TIKTOK" };
    expect((await call("POST", "/admin/fix-tiktok-platform", body, phoneA)).status).toBe(403);
    expect((await call("POST", "/admin/fix-tiktok-platform", { ...body, dryRun: true }, owner)).data).toMatchObject({ wouldFix: 1, fixed: 0 });
    expect((await call("POST", "/admin/fix-tiktok-platform", body, owner)).data).toMatchObject({ fixed: 1 });
    const ps = ((await call("GET", "/sync?since=0", undefined, owner)).data.changes as any[]).filter((c) => c.type === "parcel").map((c) => c.parcel);
    expect(ps.find((p) => p.id === "t1").platform).toBe("TikTok");
    expect(ps.find((p) => p.id === "s1").platform).toBe("Shopee");
  });
});

describe("đổi trạng thái nhận kho (28/11/2026)", () => {
  it("đánh dấu đã nhận ghi ngày nhận; đổi về Chưa trả thì bỏ ngày nhận", async () => {
    await importParcels([parcel("r1")]);
    const set = (status: string) => call("POST", "/ops", { ops: [{ opId: crypto.randomUUID(), type: "setStatus", id: "r1", status }] }, owner);
    const get = async () => ((await call("GET", "/sync?since=0", undefined, owner)).data.changes as any[]).find((c) => c.type === "parcel" && c.parcel.id === "r1").parcel;
    await set("Hàng đã trả");
    expect((await get()).recvDate).not.toBe("");
    await set("Chưa trả");
    expect(await get()).toMatchObject({ status: "Chưa trả", recvDate: "" });
  });
});

describe("tạo đơn mới qua cloud (máy tính nhập tay, điện thoại quét Đơn mới)", () => {
  const op = (token: string, o: Record<string, unknown>) => call("POST", "/ops", { ops: [{ opId: crypto.randomUUID(), type: "newOrder", ...o }] }, token);

  it("tạo đơn mới theo đúng hình dạng máy tính; mọi máy thấy qua /sync", async () => {
    const r = await op(phoneA, { code: " spxvn0000009991 ", origin: "phone" });
    const res = r.data.results[0].result;
    expect(res.outcome).toBe("success");
    expect(res.platform).toBe("Shopee");
    expect(res.parcel).toMatchObject({ track: "SPXVN0000009991", orderId: "SPXVN0000009991", status: "Chưa trả", carrier: "SPX Express",
      orderType: "Trả hàng/Hoàn tiền", platformStatus: "Đang chuyển hoàn", importWeek: "Đơn mới tạo", note: "Đơn mới tạo từ máy quét điện thoại" });
    expect(res.parcel.items[0].product).toBe("Sản phẩm mới (Quét điện thoại)");
    const sync = await call("GET", "/sync?since=0", undefined, pc);
    expect(JSON.stringify(sync.data)).toContain("SPXVN0000009991");
    // quét nhận được ngay
    const scan = await call("POST", "/ops", { ops: [{ opId: crypto.randomUUID(), type: "scan", code: "SPXVN0000009991" }] }, phoneB);
    expect(scan.data.results[0].result.outcome).toBe("received");
  });

  it("mã đã có ở bảng chính / lưu trữ / đã xóa thì KHÔNG tạo lại, báo đúng nơi", async () => {
    const a = (await op(owner, { code: "840000000001", product: "Áo", qty: 2 })).data.results[0].result;
    expect(a.outcome).toBe("success");
    expect(a.parcel.carrier).toBe("J&T Express");
    expect(a.parcel.note).toBe("Đơn tạo tay trên máy tính");
    expect((await op(phoneA, { code: "840000000001" })).data.results[0].result).toMatchObject({ outcome: "duplicate", where: "Bảng chính" });
    await call("POST", "/ops", { ops: [{ opId: crypto.randomUUID(), type: "delete", id: a.parcel.id }] }, owner);
    expect((await op(phoneA, { code: "840000000001" })).data.results[0].result).toMatchObject({ outcome: "duplicate", where: "mục Đã xóa" });
    expect((await op(phoneA, { code: "  " })).data.results[0].result.outcome).toBe("invalid");
  });

  // chủ dự án 27/11/2026: bảng Đơn ngoài sàn — nhiều sản phẩm, giá trị, kênh bán, loại đơn; không có mã thì cloud tự sinh mã NS...
  it("đơn ngoài sàn: nhiều sản phẩm + tự sinh mã khi để trống, quét nhận được bằng mã đó", async () => {
    const r = (await op(owner, { code: "", platform: "Ngoài sàn", channel: "Facebook", orderType: "Đổi hàng", price: 350000.4, note: "khách đổi size",
      items: [{ product: "Áo thun", color: "Đen", size: "L", qty: 2 }, { product: "Quần jean", color: "", size: "30", qty: "1" }, { product: "", color: "", size: "" }] })).data.results[0].result;
    expect(r.outcome).toBe("success");
    expect(r.code).toMatch(/^NS\d{6}[2-9A-HJ-NP-Z]{4}$/);
    expect(r.parcel).toMatchObject({ platform: "Ngoài sàn", orderType: "Đổi hàng", platformStatus: "Kênh: Facebook", price: 350000, carrier: "",
      importWeek: "Đơn ngoài sàn", note: "khách đổi size", track: r.code, orderId: r.code });
    expect(r.parcel.items).toEqual([
      { product: "Áo thun", color: "Đen", size: "L", qty: 2, returnedQty: 0 },
      { product: "Quần jean", color: "", size: "30", qty: 1, returnedQty: 0 }]);
    const scan = await call("POST", "/ops", { ops: [{ opId: crypto.randomUUID(), type: "scan", code: r.code.toLowerCase() }] }, phoneB);
    expect(scan.data.results[0].result.outcome).toBe("received");
    // có mã thật thì dùng mã đó; loại đơn lạ -> mặc định "Trả hàng/Hoàn tiền"; kênh trống -> "Khác"
    const b = (await op(phoneA, { code: "GHN12345AB", platform: "Ngoài sàn", orderType: "linh tinh", product: "Váy" })).data.results[0].result;
    expect(b.parcel).toMatchObject({ track: "GHN12345AB", platform: "Ngoài sàn", orderType: "Trả hàng/Hoàn tiền", platformStatus: "Kênh: Khác" });
    // sàn thường không tự sinh mã
    expect((await op(owner, { code: "", platform: "Shopee" })).data.results[0].result.outcome).toBe("invalid");
  });
});

describe("gợi ý AI theo khung giờ", () => {
  it("chủ chạy thử được; AI không dùng được thì vẫn lưu bản viết theo quy tắc; mọi máy đọc được; nhân viên không tự chạy", async () => {
    vi.stubGlobal("fetch", async () => new Response("{}", { status: 500 }));   // Groq lỗi -> dùng bản quy tắc
    const r = await call("POST", "/admin/ai-digest", {}, owner);
    vi.unstubAllGlobals();
    expect(r.status).toBe(200);
    expect(r.data.byAi).toBe(false);
    expect(r.data.text).toContain("Đang chờ nhận");
    expect((await call("POST", "/admin/ai-digest", {}, phoneA)).status).toBe(403);
    const list = await call("GET", "/ai/digests", undefined, phoneA);
    expect(list.data).toHaveLength(1);
    expect(list.data[0]).toMatchObject({ id: r.data.id, text: r.data.text, byAi: false });
    expect((await call("GET", "/ai/digests", undefined, undefined)).status).toBe(401);
  });
});

describe("hết lượt ghi của Cloudflare (gói miễn phí)", () => {
  it("lỗi chặn ghi thành 429 'hết hạn mức', đọc vẫn được, hạn mức báo stop; ngày sau hết chặn", async () => {
    await importParcels([parcel("p1")]);
    const s: any = await stub();   // any: tránh lỗi "Type instantiation is excessively deep" của kiểu stub
    await (runInDurableObject as any)(s, (inst: any) => {
      const db = inst.db;
      inst.__origRun = db.run.bind(db);
      db.run = (q: string, ...b: unknown[]) => {
        if (/^\s*(INSERT|UPDATE|DELETE)/i.test(q)) throw new Error("Exceeded allowed rows written in Durable Objects free tier.");
        return inst.__origRun(q, ...b);
      };
    });
    const w = await call("POST", "/ops", { ops: [{ opId: crypto.randomUUID(), type: "editNote", id: "p1", userNote: "x" }] }, phoneA);
    expect(w.status).toBe(429);
    expect(w.data.error.code).toBe("quota_exceeded");
    // máy lâu không thấy (sẽ cần ghi "lần cuối thấy máy") vẫn đọc được
    await (runInDurableObject as any)(s, (inst: any) => { inst.__origRun("UPDATE devices SET last_seen_at = 0"); });
    const r = await call("GET", "/sync?since=0", undefined, phoneA);
    expect(r.status).toBe(200);
    expect((await call("GET", "/me", undefined, phoneB)).status).toBe(200);
    expect(r.data.changes.some((c: any) => c.type === "parcel" && c.parcel.id === "p1")).toBe(true);
    const q = await call("GET", "/quota", undefined, owner);
    expect(q.status).toBe(200);
    expect(q.data.level).toBe("stop");
    await (runInDurableObject as any)(s, (inst: any) => { inst.db.run = inst.__origRun; inst.hardStopDay = "2000-01-01"; });
    expect((await call("GET", "/quota", undefined, owner)).data.level).not.toBe("stop");
  });
});

describe("hết lượt ĐỌC và nâng cấp bảng (27/12/2026)", () => {
  it("hết lượt đọc thì báo rõ hết hạn mức, không báo 'Lỗi máy chủ'", async () => {
    const s: any = await stub();
    await (runInDurableObject as any)(s, (inst: any) => {
      inst.__origAll = inst.db.all.bind(inst.db);
      inst.db.all = () => { throw new Error("Exceeded allowed rows read in Durable Objects free tier."); };
    });
    const r = await call("GET", "/me", undefined, phoneA);
    await (runInDurableObject as any)(s, (inst: any) => { inst.db.all = inst.__origAll; inst.hardStopDay = "2000-01-01"; });
    expect(r.status).toBe(429);
    expect(r.data.error).toMatchObject({ code: "quota_exceeded" });
    expect(r.data.error.message).toContain("07:00");
    expect((await call("GET", "/me", undefined, phoneA)).status).toBe(200);
  });

  it("Cloudflare chặn ngay từ cửa vì hết hạn mức: vẫn trả câu báo rõ, lỗi khác thì không che", async () => {
    const door = (message: string) => ({ SHOP: { idFromName: () => "x", get: () => ({ fetch: async () => { throw new Error(message); } }) } }) as unknown as Env;
    const r = await worker.fetch(new Request(BASE + "/me"), door("Exceeded allowed rows read or written in Durable Objects free tier."));
    expect(r.status).toBe(429);
    expect(((await r.json()) as any).error).toMatchObject({ code: "quota_exceeded" });
    await expect(worker.fetch(new Request(BASE + "/me"), door("lỗi khác"))).rejects.toThrow("lỗi khác");
  });

  it("cloud đang chạy bản cũ: bảng mới được tạo, kể cả khi lúc khởi động đang bị khóa hạn mức", async () => {
    const s: any = await stub();
    await (runInDurableObject as any)(s, (inst: any, state: DurableObjectState) => {
      state.storage.sql.exec("DROP TABLE stock_docs");
      state.storage.sql.exec("UPDATE meta SET v = '2026-11-26.5-stock' WHERE k = 'schema'");   // số phiên bản đang nằm trên cloud thật
      inst.schemaReady = false; inst.hardStopDay = new Date().toISOString().slice(0, 10);        // khởi động lúc bị khóa
    });
    expect((await call("GET", "/me", undefined, owner)).status).toBe(200);                       // còn khóa: vẫn đọc được, chưa đụng tới bảng
    await (runInDurableObject as any)(s, (inst: any) => { inst.hardStopDay = "2000-01-01"; });   // sang ngày mới
    const r = await call("GET", "/stock/decisions?since=0", undefined, owner);
    expect(r.status).toBe(200);
    expect(Array.isArray(r.data.docs)).toBe(true);
  });
});

describe("hạn mức và thời gian thực", () => {
  it("đếm yêu cầu và hàng ghi trong ngày, mức 'ok' khi dùng ít", async () => {
    await importParcels([parcel("p1"), parcel("p2")]);
    const q = (await call("GET", "/quota", undefined, owner)).data;
    expect(q.requests.used).toBeGreaterThan(5);
    expect(q.rowsWritten.used).toBeGreaterThan(0);
    expect(q.requests.limit).toBe(100000);
    expect(q.level).toBe("ok");
  });

  it("khi gần hết hạn mức: chặn thao tác ghi thường nhưng VẪN cho quét", async () => {
    await importParcels([parcel("p1"), parcel("p2")]);
    const s = await stub();
    await runInDurableObject(s, (_i: ShopDO, state: DurableObjectState) => {
      const day = new Date().toISOString().slice(0, 10);
      state.storage.sql.exec("INSERT OR REPLACE INTO quota(day, requests, rows_written, rows_read) VALUES (?, 0, 80000, 0)", day);
    });
    const edit = await call("POST", "/ops", { ops: [{ opId: crypto.randomUUID(), type: "editNote", id: "p1", userNote: "x" }] }, owner);
    expect(edit.data.results[0]).toMatchObject({ ok: false, error: { code: "quota_exceeded" } });
    const sc = await scan(phoneA, "TRK-p1");
    expect(sc.res.result.outcome).toBe("received");
    const imp = await importParcels([parcel("p3")]);
    expect(imp.status).toBe(429);
    // 91%: dừng cả quét để không bao giờ chạm trần thật (Cloudflare khóa cả đọc tới 07:00)
    await runInDurableObject(s, (_i: ShopDO, state: DurableObjectState) => {
      const day = new Date().toISOString().slice(0, 10);
      state.storage.sql.exec("UPDATE quota SET rows_written = 91000 WHERE day = ?", day);
    });
    const sc2 = await scan(phoneA, "TRK-p2");
    expect(sc2.res).toMatchObject({ ok: false, error: { code: "quota_exceeded" } });
  });

  it("ngưỡng: dưới 50% ok, từ 50% cảnh báo", async () => {
    const s = await stub();
    const set = (n: number) => runInDurableObject(s, (_i: ShopDO, state: DurableObjectState) => {
      state.storage.sql.exec("INSERT OR REPLACE INTO quota(day, requests, rows_written, rows_read) VALUES (?, 0, ?, 0)", new Date().toISOString().slice(0, 10), n);
    });
    await set(49000);
    expect((await call("GET", "/quota", undefined, owner)).data.level).toBe("ok");
    await set(51000);
    expect((await call("GET", "/quota", undefined, owner)).data.level).toBe("warn");
    await set(76000);
    expect((await call("GET", "/quota", undefined, owner)).data).toMatchObject({ level: "stop", scanStop: false });
  });

  it("WebSocket: nhận rev khi kết nối và khi có thay đổi", async () => {
    await importParcels([parcel("p1")]);
    const res = await SELF.fetch(`${BASE}/ws?token=${phoneB}`, { headers: { Upgrade: "websocket" } });
    expect(res.status).toBe(101);
    const ws = res.webSocket!;
    ws.accept();
    const msgs: any[] = [];
    ws.addEventListener("message", (e: MessageEvent) => msgs.push(JSON.parse(e.data as string)));
    await scan(phoneA, "TRK-p1");
    for (let i = 0; i < 50 && msgs.length < 2; i++) await new Promise((r) => setTimeout(r, 20));
    expect(msgs[0].t).toBe("rev");
    expect(msgs.length).toBeGreaterThanOrEqual(2);
    expect(msgs[msgs.length - 1].rev).toBeGreaterThan(msgs[0].rev);
    ws.close();
  });

  it("WebSocket với token sai thì bị từ chối", async () => {
    const res = await SELF.fetch(`${BASE}/ws?token=sai`, { headers: { Upgrade: "websocket" } });
    expect(res.status).toBe(401);
  });
});

// ---------------------------------------------------------------- rà lỗi 26/11/2026
describe("nhập đơn không được làm sai dữ liệu kho (rà lỗi 26/11/2026)", () => {
  const ops = (token: string, ...list: Record<string, unknown>[]) =>
    call("POST", "/ops", { ops: list.map((o) => ({ opId: crypto.randomUUID(), ...o })) }, token);
  const get = async (id: string) => {
    const s = await call("GET", "/sync?since=0&limit=1000", undefined, owner);
    return s.data.changes.find((c: any) => c.type === "parcel" && c.parcel.id === id)?.parcel;
  };

  it("nhập từ máy tính KHÔNG đặt được 'Hàng đã trả' (không ai quét) và không xóa ngày nhận", async () => {
    await importParcels([parcel("p1")]);
    await importParcels([parcel("p1", { status: "Hàng đã trả", recvDate: "", platformStatus: "Đã về shop" })]);
    let p = await get("p1");
    expect(p.status).toBe("Chưa trả");             // chỉ quét / đổi trạng thái trên cloud mới nhận được kiện
    expect(p.platformStatus).toBe("Đã về shop");   // trường của sàn vẫn cập nhật
    await scan(phoneA, "TRK-p1");
    const recv = (await get("p1")).recvDate;
    await importParcels([parcel("p1", { status: "Chưa trả", recvDate: "" })]);
    p = await get("p1");
    expect(p.status).toBe("Hàng đã trả");
    expect(p.recvDate).toBe(recv);
  });

  it("nhập lại bản cũ không đè trạng thái điện thoại vừa đổi (vd. Bị mất)", async () => {
    await importParcels([parcel("p1")]);
    await ops(owner, { type: "setStatus", id: "p1", status: "Bị mất", expectedStatus: "Chưa trả" });
    await importParcels([parcel("p1", { platformStatus: "Đang về" })]);
    expect((await get("p1")).status).toBe("Bị mất");
  });

  it("ô đã sửa trên cloud không bị nhập đè; mã vận đơn lịch sử được giữ (gộp, không thay)", async () => {
    await importParcels([parcel("p1", { carrier: "SPX", note: "sàn", trackingCodes: ["OLD-1"] })]);
    await ops(owner, { type: "editCell", id: "p1", field: "carrier", value: "GHN" }, { type: "editNote", id: "p1", note: "tôi sửa" });
    await importParcels([parcel("p1", { carrier: "SPX Express", note: "sàn mới", price: 5, trackingCodes: ["NEW-2"] })]);
    const p = await get("p1");
    expect(p.carrier).toBe("GHN");
    expect(p.note).toBe("tôi sửa");
    expect(p.price).toBe(5);                        // ô chưa ai sửa thì vẫn cập nhật theo sàn
    expect(p.trackingCodes).toEqual(expect.arrayContaining(["OLD-1", "NEW-2"]));
    expect((await scan(phoneA, "OLD-1")).res.result.outcome).toBe("received");
  });

  it("lỗi hết hạn mức không bị nhớ: gửi lại cùng opId sau khi có hạn mức thì chạy được", async () => {
    await importParcels([parcel("p1")]);
    const s = await stub();
    const day = new Date().toISOString().slice(0, 10);
    await runInDurableObject(s, (_i: ShopDO, st: DurableObjectState) => { st.storage.sql.exec("INSERT OR REPLACE INTO quota(day, requests, rows_written, rows_read) VALUES (?, 0, 95000, 0)", day); });
    const opId = crypto.randomUUID();
    expect((await scan(phoneA, "TRK-p1", opId)).res).toMatchObject({ ok: false, error: { code: "quota_exceeded" } });
    await runInDurableObject(s, (_i: ShopDO, st: DurableObjectState) => { st.storage.sql.exec("UPDATE quota SET rows_written = 0 WHERE day = ?", day); });
    await (runInDurableObject as any)(s, (inst: any) => { inst.hardStopDay = "2000-01-01"; });
    expect((await scan(phoneA, "TRK-p1", opId)).res.result.outcome).toBe("received");
  });

  it("quét mã đơn gốc: kiện cùng đơn đang ở Kho lưu trữ vẫn tính là ứng viên -> cần kiểm tra, không nhận bừa", async () => {
    await importParcels([parcel("a", { orderId: "ORD-1", track: "TRK-A" }), parcel("b", { orderId: "ORD-1", track: "TRK-B" })]);
    await ops(owner, { type: "archive", id: "b" });
    expect((await scan(phoneA, "ORD-1")).res.result.outcome).toBe("ambiguous");
    expect((await get("a")).status).toBe("Chưa trả");
    expect((await scan(phoneA, "TRK-A")).res.result.outcome).toBe("received");   // mã riêng của kiện vẫn nhận bình thường
  });

  it("ảnh hết hạn thì kiện thôi trỏ tới ảnh đó", async () => {
    await importParcels([parcel("p1")]);
    await scan(phoneA, "TRK-p1");
    const up = await SELF.fetch(`${BASE}/photos/ph_exp?parcelId=p1&mime=image/jpeg`, { method: "PUT", headers: { Authorization: `Bearer ${phoneA}` }, body: new Uint8Array([0xff, 0xd8, 1]) });
    expect(up.status).toBe(200);
    expect((await get("p1")).photoId).toBe("ph_exp");
    const s = await stub();
    await runInDurableObject(s, (_i: ShopDO, st: DurableObjectState) => { st.storage.sql.exec("UPDATE photos SET taken_at = 1 WHERE photo_id = 'ph_exp'"); });
    await runInDurableObject(s, (inst: ShopDO) => inst.cleanup());
    const p = await get("p1");
    expect(p.photoId).toBe("");
    expect(p.status).toBe("Hàng đã trả");
  });
});

describe("đơn hủy sau chuẩn bị (quyết định 26/11/2026: có hàng về)", () => {
  const get = async (id: string) => {
    const s = await call("GET", "/sync?since=0&limit=1000", undefined, owner);
    return s.data.changes.find((c: any) => c.type === "parcel" && c.parcel.id === id)?.parcel;
  };

  it("đơn hủy chưa có mã -> 'Không cần nhận'; nhập lại có mã vận đơn -> chuyển sang chờ nhận", async () => {
    await importParcels([parcel("h1", { orderType: "Đơn hủy", track: "", status: "Không cần nhận" })]);
    expect((await get("h1")).status).toBe("Không cần nhận");
    await importParcels([parcel("h1", { orderType: "Đơn hủy", track: "SPXH1", trackingCodes: ["SPXH1"], status: "Chưa trả" })]);
    expect((await get("h1")).status).toBe("Chưa trả");
    expect((await scan(phoneA, "SPXH1")).res.result.outcome).toBe("received");
  });

  it("người dùng tự đặt 'Không cần nhận' thì nhập lại không đổi", async () => {
    await importParcels([parcel("h2", { orderType: "Đơn hủy", track: "SPXH2", trackingCodes: ["SPXH2"], status: "Chưa trả" })]);
    await call("POST", "/ops", { ops: [{ opId: crypto.randomUUID(), type: "setStatus", id: "h2", status: "Không cần nhận" }] }, owner);
    await importParcels([parcel("h2", { orderType: "Đơn hủy", track: "SPXH2", trackingCodes: ["SPXH2"], status: "Chưa trả", note: "x" })]);
    expect((await get("h2")).status).toBe("Không cần nhận");
  });

  it("đơn thường: nhập vẫn không đổi được trạng thái", async () => {
    await importParcels([parcel("h3", { status: "Không cần nhận" })]);
    await importParcels([parcel("h3", { status: "Chưa trả", note: "y" })]);
    expect((await get("h3")).status).toBe("Không cần nhận");
  });
});

describe("nạp Salework từ điện thoại (/import/mapped, 26/11/2026)", () => {
  const get = async (id: string) => {
    const s = await call("GET", "/sync?since=0&limit=1000", undefined, owner);
    return s.data.changes.filter((c: any) => c.type === "parcel").map((c: any) => c.parcel).find((p: any) => p.id === id);
  };
  const all = async () => (await call("GET", "/sync?since=0&limit=1000", undefined, owner)).data.changes.filter((c: any) => c.type === "parcel").map((c: any) => c.parcel);
  const tk = (over: Record<string, unknown> = {}) => ({ platform: "TikTok Shop", orderId: "SW1", returnOrderId: "C1", orderType: "Trả hàng/Hoàn tiền",
    items: [{ product: "Áo", color: "Đen", size: "M", qty: 1, returnedQty: 1 }], ...over });
  const post = (token: string | undefined, body: unknown) => call("POST", "/import/mapped", body, token);

  it("điện thoại đã ghép gửi kiện đã chuyển sẵn: thêm dòng mới theo mặc định TikTok/Salework", async () => {
    const r = await post(phoneA, { source: "salework", parcels: [tk({ returnTrack: "RT1" })], orderIds: ["SW1"] });
    expect(r.status).toBe(200);
    expect(r.data.added).toBe(1);
    const p = (await all()).find((x: any) => x.orderId === "SW1");
    expect(p.status).toBe("Chưa về");
    expect(p.carrier).toBe("J&T Express");
    expect(p.trackingCodes).toContain("RT1");
    expect((await call("GET", "/import/log", undefined, owner)).data[0].source).toBe("salework");
  });

  it("nạp lại cùng kiện thì cập nhật, không nhân đôi; không đụng trạng thái kho", async () => {
    await post(phoneA, { source: "salework", parcels: [tk({ returnTrack: "RT1" })], orderIds: ["SW1"] });
    await scan(phoneA, "RT1");
    const r = await post(phoneA, { source: "salework", parcels: [tk({ returnTrack: "RT1", platformStatus: "Đã hoàn tiền", status: "Chưa về" })], orderIds: ["SW1"] });
    expect(r.data.added).toBe(0);
    const rows = (await all()).filter((x: any) => x.orderId === "SW1");
    expect(rows).toHaveLength(1);
    expect(rows[0].status).toBe("Hàng đã trả");
    expect(rows[0].platformStatus).toBe("Đã hoàn tiền");
  });

  it("dòng chờ cũ chưa có mã (cùng mã đơn) được thay bằng dòng Salework có mã: chuyển dữ liệu kho, dòng cũ xóa MỀM", async () => {
    await importParcels([parcel("old1", { orderId: "SW1", track: "", platform: "TikTok", status: "Chưa về", userNote: "kho ghi" })]);
    const r = await post(phoneA, { source: "salework", parcels: [tk({ returnOrderId: "C2", returnTrack: "RT7" })], orderIds: ["SW1"] });
    expect(r.data.superseded).toBe(1);
    const old = await get("old1");
    expect(old.isDeleted).toBe(true);
    expect(old.deletedFrom).toBe("Salework thay thế");
    const keep = (await all()).find((x: any) => x.returnTrack === "RT7");
    expect(keep.isDeleted).toBe(false);
  });

  it("chưa ghép / quá 100 kiện / nguồn lạ bị từ chối", async () => {
    expect((await post(undefined, { source: "salework", parcels: [tk()] })).status).toBe(401);
    expect((await post(phoneA, { source: "salework", parcels: Array.from({ length: 101 }, (_, i) => tk({ orderId: "X" + i })) })).status).toBe(422);
    expect((await post(phoneA, { source: "bay", parcels: [tk()] })).status).toBe(422);
  });
});

describe("máy tính nạp file qua cloud (/import/mapped, nguồn file/folder, 26/11/2026)", () => {
  const all = async () => (await call("GET", "/sync?since=0&limit=1000", undefined, owner)).data.changes.filter((c: any) => c.type === "parcel").map((c: any) => c.parcel);
  const post = (body: unknown) => call("POST", "/import/mapped", body, pc);

  it("file Shopee: dòng mới theo mặc định Shopee (Chưa trả, SPX Express); không thay dòng chờ cũ", async () => {
    const r = await post({ source: "file", kind: "shopee", parcels: [{ platform: "Shopee", orderId: "SPF1", track: "SPXF1", orderType: "Trả hàng/Hoàn tiền", items: [{ product: "Áo", qty: 1 }] }], orderIds: ["SPF1"] });
    expect(r.status).toBe(200);
    const p = (await all()).find((x: any) => x.orderId === "SPF1");
    expect(p.status).toBe("Chưa trả");
    expect(p.carrier).toBe("SPX Express");
    expect(r.data.superseded).toBe(0);
    expect((await call("GET", "/import/log", undefined, owner)).data[0].source).toBe("file");
  });

  it("chế độ thay sản phẩm (replace) được áp dụng; mặc định bổ sung", async () => {
    const base = { platform: "TikTok Shop", orderId: "TF1", returnTrack: "RTF1", orderType: "Trả hàng/Hoàn tiền" };
    await post({ source: "file", kind: "tiktok", parcels: [{ ...base, items: [{ product: "Áo", qty: 1 }] }] });
    await post({ source: "file", kind: "tiktok", mode: "replace", parcels: [{ ...base, items: [{ product: "Quần", qty: 2 }] }] });
    const p = (await all()).find((x: any) => x.orderId === "TF1");
    expect(p.items.map((i: any) => i.product)).toEqual(["Quần"]);
  });

  it("hai máy nạp cùng một đơn mới gần như cùng lúc: chỉ MỘT dòng (lô sau cập nhật, không nhân đôi)", async () => {
    const one = { platform: "TikTok Shop", orderId: "RACE1", returnOrderId: "C9", returnTrack: "RTR1", orderType: "Trả hàng/Hoàn tiền", items: [{ product: "Áo", qty: 1 }] };
    const [a, b] = await Promise.all([
      call("POST", "/import/mapped", { source: "salework", parcels: [one], orderIds: ["RACE1"] }, phoneA),
      post({ source: "salework", parcels: [one], orderIds: ["RACE1"] }),
    ]);
    expect(a.status).toBe(200); expect(b.status).toBe(200);
    expect((await all()).filter((x: any) => x.orderId === "RACE1")).toHaveLength(1);
  });

  it("kind / mode lạ bị từ chối", async () => {
    expect((await post({ source: "file", kind: "lazada", parcels: [] })).status).toBe(422);
    expect((await post({ source: "file", kind: "shopee", mode: "xoa", parcels: [] })).status).toBe(422);
  });
});

describe("khiếu nại (26/11/2026)", () => {
  const get = async (id: string) => {
    const s = await call("GET", "/sync?since=0&limit=1000", undefined, owner);
    return s.data.changes.find((c: any) => c.type === "parcel" && c.parcel.id === id)?.parcel;
  };
  const edit = (id: string, field: string, value: string) =>
    call("POST", "/ops", { ops: [{ opId: crypto.randomUUID(), type: "editCell", id, field, value }] }, pc).then((r) => r.data.results[0]);

  it("hàng bẩn / rách (08/12/2026): đánh dấu cả đơn, nhập lại Sheet không xóa, bỏ đánh dấu được", async () => {
    await importParcels([parcel("d1")]);
    const set = (value: string) => call("POST", "/ops", { ops: [{ opId: crypto.randomUUID(), type: "setDefect", id: "d1", value }] }, pc).then((r) => r.data.results[0]);
    expect((await set("Thủng")).ok).toBeFalsy();
    expect((await set("Rách")).ok).toBe(true);
    let p = await get("d1");
    expect(p.extra.defect).toBe("Rách");
    expect(p.extra.defectAt).toMatch(/\d{2}\/\d{2}\/\d{4}/);
    await call("POST", "/import", { source: "sheet", signature: "sig-d2", parcels: [parcel("d1", { price: 222 })] }, undefined, { "X-Import-Key": "test-import-key" });
    p = await get("d1");
    expect(p.price).toBe(222);
    expect(p.extra.defect).toBe("Rách");                 // nhập lại không xóa
    expect((await set("")).ok).toBe(true);
    expect((await get("d1")).extra.defect).toBeUndefined();
  }, 30_000);

  it("hàng có vấn đề (27/12/2026): nhận thêm Sai hàng / Thiếu hàng / Túi rỗng", async () => {
    await importParcels([parcel("d2")]);
    for (const value of ["Sai hàng", "Thiếu hàng", "Túi rỗng", "Bẩn", "Rách"]) {
      const r = (await call("POST", "/ops", { ops: [{ opId: crypto.randomUUID(), type: "setDefect", id: "d2", value }] }, pc)).data.results[0];
      expect(r.ok).toBe(true);
      expect((await get("d2")).extra.defect).toBe(value);
    }
    // ảnh chụp lúc mở kiện: lưu được cho đơn có vấn đề kể cả khi không khiếu nại lên sàn; đơn thường thì không
    await importParcels([parcel("d3")]);
    const put = (pid: string, id: string) => SELF.fetch(`${BASE}/photos/${id}?parcelId=${pid}&mime=image/png&purpose=complaint`,
      { method: "PUT", headers: { Authorization: `Bearer ${pc}` }, body: new Uint8Array([1, 2, 3]) });
    expect((await put("d2", "kn-vande-d2")).status).toBe(200);
    expect((await put("d3", "kn-vande-d3")).status).toBe(409);
  }, 30_000);

  it("đánh dấu khiếu nại: trạng thái Đang xử lý + ngày khiếu nại; đổi Thành công / Thất bại; bỏ khiếu nại", async () => {
    await importParcels([parcel("k1")]);
    expect((await get("k1")).complaintStatus).toBeUndefined();
    expect((await edit("k1", "complaintStatus", "Đang xử lý")).ok).toBe(true);
    let p = await get("k1");
    expect(p.complaintStatus).toBe("Đang xử lý");
    expect(p.complaintAt).toMatch(/\d{2}\/\d{2}\/\d{4}/);
    const at = p.complaintAt;
    await edit("k1", "complaintStatus", "Thành công");
    p = await get("k1");
    expect(p.complaintStatus).toBe("Thành công");
    expect(p.complaintAt).toBe(at);                     // ngày khiếu nại giữ nguyên
    await edit("k1", "complaintNote", "Shopee đã đền 120k");
    expect((await get("k1")).complaintNote).toBe("Shopee đã đền 120k");
    await edit("k1", "complaintStatus", "");
    p = await get("k1");
    expect(p.complaintStatus).toBeUndefined();
    expect(p.complaintAt).toBeUndefined();
  }, 30_000);

  it("ảnh chụp màn hình khiếu nại (08/12/2026): máy tính/điện thoại dán ảnh cho đơn ĐANG khiếu nại; giữ vĩnh viễn; không thay ảnh nhận hàng", async () => {
    await importParcels([parcel("k9", { photoId: "" }), parcel("k10")]);
    const put = (token: string, pid: string, id: string) => SELF.fetch(`${BASE}/photos/${id}?parcelId=${pid}&mime=image/png&purpose=complaint`,
      { method: "PUT", headers: { Authorization: `Bearer ${token}` }, body: new Uint8Array([0x89, 0x50, 1, 2]) });
    expect((await put(pc, "k10", "kn-test-0001")).status).toBe(409);                    // đơn chưa khiếu nại
    await edit("k9", "complaintStatus", "Thành công");
    expect((await put(pc, "k9", "abc-not-kn")).status).toBe(422);                       // ảnh khiếu nại phải có mã "kn-"
    expect((await put(pc, "k9", "kn-test-0001")).status).toBe(200);                     // máy tính được tải (không cần quét)
    expect((await put(phoneA, "k9", "kn-test-0002")).status).toBe(200);
    expect((await get("k9")).photoId).toBe("");                                         // không đè ảnh nhận hàng
    const list = await call("GET", "/parcels/k9/photos", undefined, pc);
    expect(list.data.map((x: any) => x.photoId).sort()).toEqual(["kn-test-0001", "kn-test-0002"]);
    const keep = await runInDurableObject(await stub(), (_i: ShopDO, state: DurableObjectState) =>
      state.storage.sql.exec("SELECT keep FROM photos WHERE photo_id LIKE 'kn-%'").toArray().map((r: any) => r.keep));
    expect(keep).toEqual([1, 1]);
    expect((await SELF.fetch(`${BASE}/photos/kn-test-0001`, { headers: { Authorization: `Bearer ${phoneA}` } })).status).toBe(200);
  }, 30_000);

  it("video khiếu nại (29/12/2026): đơn khiếu nại hoặc có vấn đề mới nhận; app cũ không thấy; giữ 60 ngày, ảnh giữ mãi", async () => {
    await importParcels([parcel("v1", { photoId: "" }), parcel("v2")]);
    const put = (pid: string, id: string, mime = "video/mp4", size = 5, extra = "") => SELF.fetch(`${BASE}/photos/${id}?parcelId=${pid}&mime=${mime}&purpose=complaint${extra}`,
      { method: "PUT", headers: { Authorization: `Bearer ${phoneA}` }, body: new Uint8Array(size).fill(7) });
    const get2 = (path: string) => SELF.fetch(BASE + path, { headers: { Authorization: `Bearer ${pc}` } });
    expect((await put("v2", "kn-video-0001")).status).toBe(409);                      // đơn thường
    await call("POST", "/ops", { ops: [{ opId: crypto.randomUUID(), type: "setDefect", id: "v1", value: "Rách" }] }, pc);
    expect((await put("v1", "kn-video-0001", "application/zip")).status).toBe(422);
    expect((await put("v1", "kn-0009", "video/mp4")).status).toBe(422);          // mã ảnh thường không được mang video
    expect((await put("v1", "kn-video-0001", "image/jpeg", 3, "&kind=thumb")).status).toBe(409);
    expect((await put("v1", "kn-video-0001", "video/mp4", 40_000_001)).status).toBe(413);
    expect((await put("v1", "kn-video-0001", "video/mp4", 2_500_000)).status).toBe(200);   // nặng hơn mức của ảnh vẫn nhận
    expect((await get2("/photos/kn-video-0001?size=thumb")).status).toBe(404);
    expect((await put("v1", "kn-video-0001", "image/jpeg", 3, "&kind=thumb")).status).toBe(200);
    const full = await get2("/photos/kn-video-0001"), thumb = await get2("/photos/kn-video-0001?size=thumb");
    expect([full.headers.get("Content-Type"), (await full.arrayBuffer()).byteLength]).toEqual(["video/mp4", 2_500_000]);
    expect([thumb.headers.get("Content-Type"), (await thumb.arrayBuffer()).byteLength]).toEqual(["image/jpeg", 3]);
    expect((await get("v1")).photoId).toBe("");
    expect((await call("GET", "/parcels/v1/photos", undefined, pc)).data).toEqual([]);
    expect((await call("GET", "/parcels/v1/photos?video=1", undefined, pc)).data.map((x: any) => x.photoId)).toEqual(["kn-video-0001"]);
    const age = (days: number) => runInDurableObject(await_stub, async (inst: ShopDO, state: DurableObjectState) => {
      state.storage.sql.exec("UPDATE photos SET taken_at = ? WHERE photo_id = 'kn-video-0001'", Date.now() - days * 86_400_000);
      return inst.cleanup();
    });
    const await_stub = await stub();
    await age(59);
    expect((await get2("/photos/kn-video-0001")).status).toBe(200);
    await age(61);
    expect((await get2("/photos/kn-video-0001")).status).toBe(410);
  }, 30_000);

  it("gửi tệp theo phần (31/12/2026): ghép đúng thứ tự; thiếu phần thì không lưu; gọi lại an toàn; phần tạm được dọn", async () => {
    await importParcels([parcel("gp1", { photoId: "" }), parcel("gp2")]);
    await call("POST", "/ops", { ops: [{ opId: crypto.randomUUID(), type: "setDefect", id: "gp1", value: "Rách" }] }, pc);
    const put = (path: string, body?: Uint8Array, token = phoneA) => SELF.fetch(BASE + path, { method: "PUT", headers: { Authorization: `Bearer ${token}` }, body });
    const data = Uint8Array.from({ length: 2_300_001 }, (_, i) => (i * 31 + (i >> 9)) & 255), step = 250_000;
    const n = Math.ceil(data.length / step), send = (id: string, i: number, token = phoneA) => put(`/photos/${id}/parts/${i}`, data.slice(i * step, (i + 1) * step), token);
    const done = (id: string, parts = n, size = data.length, pid = "gp1", mime = "video/mp4", token = phoneA) => put(`/photos/${id}?parcelId=${pid}&mime=${mime}&purpose=complaint&parts=${parts}&size=${size}`, undefined, token);
    const back = async (id: string) => new Uint8Array(await (await SELF.fetch(`${BASE}/photos/${id}`, { headers: { Authorization: `Bearer ${pc}` } })).arrayBuffer());
    const left = () => runInDurableObject(stub0, async (inst: ShopDO) => (await (inst as any).env.IMAGES.list({ prefix: "u/" })).objects.length);
    const stub0 = await stub();
    const V = "kn-video-phan1";
    expect((await put(`/photos/${V}/parts/0`, data.slice(0, 5), "sai-khoa")).status).toBe(401);
    expect((await put(`/photos/${V}/parts/200`, data.slice(0, 5))).status).toBe(422);
    expect((await put(`/photos/${V}/parts/0`, new Uint8Array(1_000_001))).status).toBe(413);
    for (let i = n - 1; i > 0; i--) expect((await send(V, i)).status).toBe(200);         // đến không theo thứ tự
    const miss = await done(V);
    expect([miss.status, ((await miss.json()) as any).error.code]).toEqual([409, "parts_missing"]);
    expect((await SELF.fetch(`${BASE}/photos/${V}`, { headers: { Authorization: `Bearer ${pc}` } })).status).toBe(404);
    await send(V, 0);
    expect((await done(V, n, data.length - 1)).status).toBe(409);                        // khai sai dung lượng
    expect((await done(V, n, data.length, "gp2")).status).toBe(409);                     // đơn thường vẫn bị từ chối
    expect((await done(V, n, data.length, "gp1", "video/mp4", pc)).status).toBe(409);    // máy khác không ghép được phần của máy này
    expect((await done(V, n, 40_000_001)).status).toBe(413);
    expect((await done(V)).status).toBe(200);
    expect(await back(V)).toEqual(data);
    expect(await left()).toBe(0);
    expect((await done(V)).status).toBe(200);                                            // mất câu trả lời, gọi lại
    expect((await call("GET", "/parcels/gp1/photos?video=1", undefined, pc)).data.map((x: any) => x.photoId)).toEqual([V]);
    // ảnh cũng gửi theo phần được
    const P = "kn-phan-anh-1", small = data.slice(0, 600_000);
    for (let i = 0; i < 3; i++) await put(`/photos/${P}/parts/${i}`, small.slice(i * 200_000, (i + 1) * 200_000));
    expect((await done(P, 3, 600_000, "gp1", "image/jpeg")).status).toBe(200);
    expect(await back(P)).toEqual(small);
    // phần bỏ dở: hôm nay còn, quá 1 ngày thì dọn
    await send("kn-video-bodo", 0);
    await runInDurableObject(stub0, (i: ShopDO) => i.cleanup());
    expect(await left()).toBe(1);
    const real = Date.now;
    try { Date.now = () => real() + 2 * 86_400_000; await runInDurableObject(stub0, (i: ShopDO) => i.cleanup()); } finally { Date.now = real; }
    expect(await left()).toBe(0);
  }, 30_000);

  it("lý do khiếu nại / đổi trạng thái (27/11/2026): ghi thêm một dòng có ngày giờ vào ghi chú khiếu nại", async () => {
    await importParcels([parcel("k4")]);
    const send = (value: string, reason?: string) =>
      call("POST", "/ops", { ops: [{ opId: crypto.randomUUID(), type: "editCell", id: "k4", field: "complaintStatus", value, reason }] }, pc).then((r) => r.data.results[0]);
    expect((await send("Đang xử lý", "  Thiếu 1 áo  ")).ok).toBe(true);
    let lines = String((await get("k4")).complaintNote).split("\n");
    expect(lines).toHaveLength(1);
    expect(lines[0]).toMatch(/^\d{2}\/\d{2}\/\d{4} \d{2}:\d{2} · Đang xử lý: Thiếu 1 áo$/);
    expect((await send("Thất bại", "Sàn từ chối")).ok).toBe(true);
    lines = String((await get("k4")).complaintNote).split("\n");
    expect(lines).toHaveLength(2);
    expect(lines[1]).toMatch(/· Thất bại: Sàn từ chối$/);
    // không có lý do (app cũ): không ghi thêm dòng
    await send("Đang xử lý");
    expect(String((await get("k4")).complaintNote).split("\n")).toHaveLength(2);
  }, 30_000);

  it("Shopee huỷ yêu cầu trả: không chờ nhận; mở lại thì chờ nhận lại; loại khác không đụng (31/12/2026)", async () => {
    const T = "Trả hàng/Hoàn tiền";
    const send = (p: Record<string, unknown>) => call("POST", "/import/sheet", { signature: crypto.randomUUID(),
      parcels: [{ platform: "Shopee", orderType: T, track: "TRK-" + p.orderId, ...p, rawDetails: { returnStatus: p.platformStatus } }] }, undefined, { "X-Import-Key": "test-import-key" });
    const all = async () => ((await call("GET", "/sync?since=0", undefined, owner)).data.changes as any[]).filter((c) => c.type === "parcel").map((c) => c.parcel);
    const st = async (oid: string) => (await all()).find((p) => p.orderId === oid)?.status;
    await send({ orderId: "HT1", platformStatus: "Khách huỷ" });
    expect(await st("HT1")).toBe("Không cần nhận");
    await send({ orderId: "HT1", platformStatus: "Đang về", returnTrack: "HOAN-HT1" });
    expect(await st("HT1")).toBe("Chưa trả");
    // đang chờ rồi khách huỷ
    await send({ orderId: "HT2", platformStatus: "Khách yêu cầu" });
    expect(await st("HT2")).toBe("Chưa trả");
    await send({ orderId: "HT2", platformStatus: "Huỷ trả" });
    expect(await st("HT2")).toBe("Không cần nhận");
    // khách đã gửi (có mã hoàn), giao không thành công: hàng vẫn về
    await send({ orderId: "HT3", platformStatus: "Khách huỷ", returnTrack: "HOAN-HT3" });
    expect(await st("HT3")).toBe("Chưa trả");
    await send({ orderId: "HT4", orderType: "Giao không thành công", platformStatus: "Đã huỷ" });
    expect(await st("HT4")).toBe("Chưa trả");
    // đơn cũ còn kẹt: mặc định chỉ đếm; người dùng tự đặt / đã nhận thì giữ
    const ago = (d: number) => new Date(Date.now() + 7 * 3_600_000 - d * 86_400_000).toISOString().replace(/^(\d+)-(\d+)-(\d+)T(\d+:\d+).*/, "$3/$2/$1 $4");
    await importParcels([parcel("rc1", { orderType: T, platformStatus: "Khách huỷ", returnDate: ago(31) }), parcel("rc2", { orderType: T, platformStatus: "Khách huỷ", returnDate: ago(40) }),
      parcel("rc3", { orderType: T, platformStatus: "Khách huỷ", status: "Hàng đã trả", returnDate: ago(40) }),
      parcel("rc4", { orderType: T, platformStatus: "Khách huỷ", returnDate: ago(30) }), parcel("rc5", { orderType: T, platformStatus: "Khách huỷ", returnDate: "" })]);
    await call("POST", "/ops", { ops: ["Không cần nhận", "Chưa trả"].map((status, i) => ({ opId: "rc-user" + i, type: "setStatus", id: "rc2", status })) }, owner);
    expect((await call("POST", "/admin/return-cancelled", {}, phoneA)).status).toBe(403);
    expect((await call("POST", "/admin/return-cancelled", {}, owner)).data).toMatchObject({ count: 1, run: false });
    expect(await st("O-rc1")).toBe("Chưa trả");
    await call("POST", "/admin/return-cancelled", { run: true }, owner);
    expect([await st("O-rc1"), await st("O-rc2"), await st("O-rc3"), await st("O-rc4"), await st("O-rc5")]).toEqual(["Không cần nhận", "Chưa trả", "Hàng đã trả", "Chưa trả", "Chưa trả"]);
  }, 30_000);

  it("Shopee: khách huỷ trả rồi 1-2 ngày sau bấm trả lại (mã yêu cầu mới, có hoặc chưa có mã hoàn): vẫn một kiện, chờ nhận lại, quét nhận được", async () => {
    const send = (p: Record<string, unknown>) => call("POST", "/import/sheet", { signature: crypto.randomUUID(),
      parcels: [{ platform: "Shopee", orderType: "Trả hàng/Hoàn tiền", orderId: "LAI1", track: "TRK-LAI1", ...p, rawDetails: { returnStatus: p.platformStatus } }] }, undefined, { "X-Import-Key": "test-import-key" });
    const of = async () => ((await call("GET", "/sync?since=0", undefined, owner)).data.changes as any[]).filter((c) => c.type === "parcel").map((c) => c.parcel).filter((p) => p.orderId === "LAI1");
    await send({ platformStatus: "Khách huỷ", returnOrderId: "YC-CU" });
    expect((await of()).map((p) => p.status)).toEqual(["Không cần nhận"]);
    for (const st of ["Khách yêu cầu", "Đang xử lý", "Đã đồng ý"]) {
      await send({ platformStatus: st, returnOrderId: "YC-MOI" });
      expect((await of()).map((p) => [p.platformStatus, p.status])).toEqual([[st, "Chưa trả"]]);
      await send({ platformStatus: "Khách huỷ", returnOrderId: "YC-MOI" });
      expect((await of()).map((p) => p.status)).toEqual(["Chưa trả"]);   // đã mở lại một lần: từ đó luôn chờ nhận
    }
    await send({ platformStatus: "Đang về", returnOrderId: "YC-MOI", returnTrack: "HOAN-LAI1" });
    expect((await of()).map((p) => p.status)).toEqual(["Chưa trả"]);
    expect((await scan(phoneA, "HOAN-LAI1")).res.result).toMatchObject({ outcome: "received" });
  }, 30_000);

  it("Shopee: Sheet còn cả dòng yêu cầu đã huỷ lẫn dòng khách bấm trả lại: gửi lại toàn bộ kiểu nào cũng vẫn chờ nhận", async () => {
    let n = 0;
    for (const a of ["CU", ""]) for (const b of ["MOI", ""]) for (const flip of [false, true]) {
      const id = "HAI" + ++n;
      const row = (st: string, t: string) => ({ platform: "Shopee", orderType: "Trả hàng/Hoàn tiền", orderId: id, track: t && "TRK-" + id + t, platformStatus: st, rawDetails: { returnStatus: st } });
      const send = (l: unknown[]) => call("POST", "/import/sheet", { signature: crypto.randomUUID(), parcels: l }, undefined, { "X-Import-Key": "test-import-key" });
      const of = async () => ((await call("GET", "/sync?since=0", undefined, owner)).data.changes as any[]).filter((c) => c.type === "parcel").map((c) => c.parcel).filter((p) => p.orderId === id).map((p) => p.status);
      const cu = row("Khách huỷ", a), moi = row("Đang về", b);
      await send([cu]); expect(await of()).toEqual(["Không cần nhận"]);
      await send([moi]); expect(await of()).toEqual(["Chưa trả"]);
      for (let i = 0; i < 2; i++) { await send(flip ? [moi, cu] : [cu, moi]); expect(await of()).toEqual(["Chưa trả"]); }
    }
  }, 60_000);

  it("Shopee khách huỷ trả mà hàng vẫn về: quét là nhận luôn; người dùng tự đặt Không cần nhận thì vẫn báo kiểm tra", async () => {
    const T = "Trả hàng/Hoàn tiền";
    await importParcels([parcel("hv1", { orderType: T, platformStatus: "Khách huỷ", status: "Không cần nhận" }), parcel("hv2", { orderType: T, platformStatus: "Khách huỷ", status: "Chưa trả" })]);
    await call("POST", "/ops", { ops: [{ opId: "hv-user-0001", type: "setStatus", id: "hv2", status: "Không cần nhận" }] }, owner);
    expect((await scan(phoneA, "TRK-hv1")).res.result).toMatchObject({ outcome: "received", ack: true });
    expect((await scan(phoneA, "TRK-hv1")).res.result).toMatchObject({ outcome: "alreadyReceived" });
    expect((await scan(phoneA, "TRK-hv2")).res.result).toMatchObject({ outcome: "needsManualCheck", ack: false });
  }, 30_000);

  it("trạng thái khiếu nại lạ bị từ chối", async () => {
    await importParcels([parcel("k2")]);
    expect((await edit("k2", "complaintStatus", "Bậy")).ok).toBe(false);
  });

  it("nhập lại đơn (máy tính / Sheet / Salework) không xóa khiếu nại", async () => {
    await importParcels([parcel("k3")]);
    await edit("k3", "complaintStatus", "Đang xử lý");
    await importParcels([parcel("k3", { platformStatus: "Đã hoàn tiền" })]);
    await call("POST", "/import/sheet", { signature: "s", parcels: [{ platform: "Shopee", orderId: "O-k3", track: "TRK-k3", platformStatus: "Hoàn tất" }] }, undefined, { "X-Import-Key": "test-import-key" });
    const p = await get("k3");
    expect(p.complaintStatus).toBe("Đang xử lý");
  }, 30_000);
});

describe("chuyển cloud sang tài khoản khác (/admin/transfer/*, 27/11/2026)", () => {
  const TABLES_COPY = ["parcels", "parcel_codes", "return_watch", "audit_log", "scans", "photos", "import_state", "ai_digest", "import_log", "import_issues", "devices", "meta"];
  const exportAll = async (token: string) => {
    const out: Record<string, any[]> = {};
    for (const t of TABLES_COPY) {
      out[t] = [];
      for (let offset = 0; ; ) {
        const r = await call("GET", `/admin/transfer/export?table=${t}&offset=${offset}&limit=2`, undefined, token);
        expect(r.status).toBe(200);
        out[t]!.push(...r.data.rows);
        if (!r.data.more) break;
        offset += r.data.rows.length;
      }
    }
    return out;
  };
  const syncParcels = async () => (await call("GET", "/sync?since=0&limit=1000", undefined, owner)).data.changes
    .filter((c: any) => c.type === "parcel").map((c: any) => { const { rev, updatedAt, ...p } = c.parcel; return p; })
    .sort((a: any, b: any) => a.id.localeCompare(b.id));

  it("lấy trang sau không đọc lại các trang trước (27/12/2026: sao lưu từng ngốn 2 triệu lượt đọc mỗi ngày)", async () => {
    for (let i = 0; i < 4; i++) await importParcels(Array.from({ length: 50 }, (_, k) => parcel(`big${i}_${k}`)));
    const reads = async () => (await call("GET", "/quota", undefined, owner)).data.rowsRead.used as number;
    for (const t of ["parcels", "parcel_codes", "meta", "devices", "import_log", "audit_log"]) {
      const old: any[] = [];
      for (let offset = 0; ; ) {
        const r = await call("GET", `/admin/transfer/export?table=${t}&offset=${offset}&limit=10`, undefined, owner);
        old.push(...r.data.rows);
        if (!r.data.more) break;
        offset += r.data.rows.length;
      }
      const from = await reads(), rows: any[] = [];
      for (let after = ""; ; ) {
        const r = await call("GET", `/admin/transfer/export?table=${t}&offset=${rows.length}&limit=10&after=${encodeURIComponent(after)}`, undefined, owner);
        rows.push(...r.data.rows);
        if (!r.data.more) break;
        after = r.data.next;
      }
      const used = (await reads()) - from;
      const still = (list: any[]) => list.filter((x) => x.k !== "usage");   // sổ lượt đọc đổi theo từng yêu cầu
      expect(still(rows)).toEqual(still(old));
      expect(used, t).toBeLessThan(rows.length * 1.5 + 400);   // mỗi yêu cầu kèm vài lượt xác thực
    }
  }, 60_000);

  it("chỉ chủ cửa hàng xuất được; bảng lạ bị từ chối", async () => {
    expect((await call("GET", "/admin/transfer/export?table=parcels", undefined, phoneA)).status).toBe(403);
    expect((await call("GET", "/admin/transfer/export?table=quota", undefined, owner)).status).toBe(422);
  });

  it("chép đầy đủ: đơn, trạng thái kho, lịch sử, ảnh, khiếu nại giữ nguyên; thiết bị cũ chỉ giữ tên (đã thu hồi)", async () => {
    await importParcels([parcel("t1"), parcel("t2", { status: "Không cần nhận" })]);
    await scan(phoneA, "TRK-t1");
    await call("POST", "/ops", { ops: [{ opId: crypto.randomUUID(), type: "editCell", id: "t2", field: "complaintStatus", value: "Đang xử lý" }] }, owner);
    const jpeg = new Uint8Array([0xff, 0xd8, 9, 8, 7]);
    expect((await SELF.fetch(`${BASE}/photos/photo_transfer_01?parcelId=t1&mime=image/jpeg`, { method: "PUT", headers: { Authorization: `Bearer ${phoneA}` }, body: jpeg })).status).toBe(200);
    const before = await syncParcels();
    const dump = await exportAll(owner);
    const blob = await SELF.fetch(`${BASE}/admin/transfer/blob?key=p/photo_transfer_01`, { headers: { Authorization: `Bearer ${owner}` } });
    expect(new Uint8Array(await blob.arrayBuffer())).toEqual(jpeg);

    // giả lập cloud MỚI: xóa sạch dữ liệu (giữ thiết bị chủ hiện tại để gọi lệnh)
    const s = await stub();
    await runInDurableObject(s, (_i: ShopDO, st: DurableObjectState) => {
      for (const t of ["parcels", "parcel_codes", "return_watch", "audit_log", "scans", "photos", "import_state", "ai_digest", "import_log", "import_issues"]) st.storage.sql.exec(`DELETE FROM ${t}`);
      st.storage.sql.exec("UPDATE meta SET v = '0' WHERE k = 'rev'");
    });
    await E.IMAGES.delete(["p/photo_transfer_01", "t/photo_transfer_01"]);

    expect((await call("POST", "/admin/transfer/begin", { confirm: "CHEP_DU_LIEU_CLOUD" }, owner)).status).toBe(200);
    for (const t of TABLES_COPY) {
      for (let i = 0; i < dump[t]!.length; i += 2) {
        const r = await call("POST", "/admin/transfer/import", { table: t, rows: dump[t]!.slice(i, i + 2) }, owner);
        expect(r.status).toBe(200);
      }
    }
    expect((await SELF.fetch(`${BASE}/admin/transfer/blob?key=p/photo_transfer_01`, { method: "PUT", headers: { Authorization: `Bearer ${owner}` }, body: jpeg })).status).toBe(200);
    const end = await call("POST", "/admin/transfer/end", {}, owner);
    expect(end.status).toBe(200);
    expect(end.data.counts.parcels).toBe(2);

    expect(await syncParcels()).toEqual(before);
    const p1 = (await syncParcels()).find((p: any) => p.id === "t1");
    expect(p1.status).toBe("Hàng đã trả");
    expect(p1.photoId).toBe("photo_transfer_01");
    expect((await syncParcels()).find((p: any) => p.id === "t2").complaintStatus).toBe("Đang xử lý");
    const ph = await SELF.fetch(`${BASE}/photos/photo_transfer_01`, { headers: { Authorization: `Bearer ${owner}` } });
    expect(new Uint8Array(await ph.arrayBuffer())).toEqual(jpeg);
    // lịch sử còn tên máy đã quét
    const h = await call("GET", "/parcels/t1/history", undefined, owner);
    expect(JSON.stringify(h.data)).toContain("Điện thoại A");
    // sau khi chép xong, cổng ghi đóng lại
    expect((await call("POST", "/admin/transfer/import", { table: "parcels", rows: [] }, owner)).status).toBe(409);
  }, 60_000);

  it("không mở chép vào cloud đã có dữ liệu", async () => {
    await importParcels([parcel("x1")]);
    expect((await call("POST", "/admin/transfer/begin", { confirm: "CHEP_DU_LIEU_CLOUD" }, owner)).status).toBe(409);
    expect((await call("POST", "/admin/transfer/import", { table: "parcels", rows: [] }, owner)).status).toBe(409);
  });
});

describe("ngày khiếu nại xong (27/11/2026)", () => {
  const get = async (id: string) => (await call("GET", "/sync?since=0&limit=1000", undefined, owner)).data.changes
    .find((c: any) => c.type === "parcel" && c.parcel.id === id)?.parcel;
  const edit = (id: string, value: string) =>
    call("POST", "/ops", { ops: [{ opId: crypto.randomUUID(), type: "editCell", id, field: "complaintStatus", value }] }, owner);

  it("chuyển Thành công / Thất bại thì ghi ngày xong; quay lại Đang xử lý thì xóa", async () => {
    await importParcels([parcel("d1")]);
    await edit("d1", "Đang xử lý");
    expect((await get("d1")).complaintDoneAt).toBeUndefined();
    await edit("d1", "Thành công");
    const done = (await get("d1")).complaintDoneAt;
    expect(done).toMatch(/\d{2}\/\d{2}\/\d{4} \d{2}:\d{2}:\d{2}/);
    await edit("d1", "Đang xử lý");
    expect((await get("d1")).complaintDoneAt).toBeUndefined();
    await edit("d1", "Thất bại");
    expect((await get("d1")).complaintDoneAt).toMatch(/\d{2}\/\d{2}\/\d{4}/);
    await edit("d1", "");
    expect((await get("d1")).complaintDoneAt).toBeUndefined();
  }, 30_000);
});

describe("trang web thử trên máy (27/11/2026): CORS + thiết bị loại web", () => {
  const ORIGIN = "http://localhost:5178";
  it("trả lời preflight cho trang cục bộ, từ chối nguồn lạ", async () => {
    const ok = await SELF.fetch(BASE + "/sync", { method: "OPTIONS", headers: { Origin: ORIGIN, "Access-Control-Request-Method": "GET", "Access-Control-Request-Headers": "authorization" } });
    expect(ok.status).toBe(204);
    expect(ok.headers.get("Access-Control-Allow-Origin")).toBe(ORIGIN);
    expect((ok.headers.get("Access-Control-Allow-Headers") ?? "").toLowerCase()).toContain("authorization");
    const bad = await SELF.fetch(BASE + "/sync", { method: "OPTIONS", headers: { Origin: "https://evil.example", "Access-Control-Request-Method": "GET" } });
    expect(bad.headers.get("Access-Control-Allow-Origin")).toBeNull();
  }, 30_000);
  it("gắn CORS vào trả lời thật (kể cả lỗi) và ghép được thiết bị loại web", async () => {
    const r = await SELF.fetch(BASE + "/me", { headers: { Origin: ORIGIN } });
    expect(r.status).toBe(401);
    expect(r.headers.get("Access-Control-Allow-Origin")).toBe(ORIGIN);
    const start = await call("POST", "/pair/start", {}, owner);
    const done = await call("POST", "/pair/complete", { code: start.data.code, deviceName: "Web thử", kind: "web" });
    expect(done.status).toBe(200);
    const me = await call("GET", "/me", undefined, done.data.token);
    expect(me.data.role).toBe("staff");
  }, 30_000);
});

describe("gộp bản trùng (30/11/2026)", () => {
  it("bản đã nhận nhận mã đơn + sản phẩm từ bản thừa; bản thừa xóa mềm; chỉ chủ shop; khác mã vận đơn thì không gộp", async () => {
    await importParcels([
      parcel("k1", { orderId: "SPXVN000000881", track: "SPXVN000000881", status: "Hàng đã trả", recvDate: "09/11/2026 23:11:17", items: [{ product: "Sản phẩm mới (Quét)", color: "", size: "", qty: 1 }] }),
      parcel("d1", { orderId: "2611000TEST001", track: "SPXVN000000881", status: "Chưa trả", items: [{ product: "Áo thử", color: "Đen", size: "L", qty: 1 }] }),
      parcel("z1", { orderId: "2611000TEST002", track: "SPXVN000000882", status: "Chưa trả" }),
    ]);
    const op = (id: string, from: string, token = owner) => call("POST", "/ops", { ops: [{ opId: crypto.randomUUID(), type: "absorb", id, from }] }, token);
    expect((await op("k1", "d1", phoneA)).data.results[0].ok).toBe(false);
    expect((await op("k1", "z1")).data.results[0].ok).toBe(false);
    expect((await op("k1", "d1")).data.results[0].ok).toBe(true);
    const ch = ((await call("GET", "/sync?since=0", undefined, owner)).data.changes as any[]).filter((c) => c.type === "parcel");
    const k = ch.find((c) => c.parcel.id === "k1").parcel, d = ch.find((c) => c.parcel.id === "d1").parcel;
    expect(k.orderId).toBe("2611000TEST001");
    expect(k.items[0].product).toBe("Áo thử");
    expect(k.recvDate).toBe("09/11/2026 23:11:17");
    expect(k.status).toBe("Hàng đã trả");
    expect(d.isDeleted).toBe(true);
  }, 60000);
});

describe("Shopee đổi mã vận đơn hoàn khi nạp (30/11/2026)", () => {
  it("cùng mã đơn + lúc yêu cầu + sản phẩm: ghi đè mã mới vào kiện cũ, quét mã cũ vẫn ra", async () => {
    const items = [{ product: "Áo thử", color: "Đen", size: "L", qty: 1 }];
    const sp = (track: string) => ({ platform: "Shopee", orderId: "2611000TEST009", track, returnDate: "25/11/2026 14:59", platformStatus: "Đã đồng ý", items });
    const send = (p: unknown) => call("POST", "/import/sheet", { signature: crypto.randomUUID(), parcels: [p] }, undefined, { "X-Import-Key": "test-import-key" });
    expect((await send(sp("SPXVN000000911"))).data.added).toBe(1);
    expect((await send(sp("SPXVN000000912"))).data.added).toBe(0);
    const live = ((await call("GET", "/sync?since=0", undefined, owner)).data.changes as any[])
      .filter((c) => c.type === "parcel" && c.parcel.orderId === "2611000TEST009" && !c.parcel.isDeleted);
    expect(live.length).toBe(1);
    expect(live[0].parcel.track).toBe("SPXVN000000912");
    expect((await scan(phoneA, "SPXVN000000911")).res.result.outcome).not.toBe("not_found");
  }, 60000);
});

describe("gộp cặp Shopee đổi mã đang có (30/11/2026)", () => {
  it("cùng mã đơn + lúc yêu cầu + sản phẩm: giữ bản mã mới, mã cũ vào trackingCodes, bản cũ xóa mềm", async () => {
    await importParcels([
      parcel("o1", { orderId: "2611000TEST010", track: "SPXVN000000921", returnDate: "25/11/2026 14:59" }),
      parcel("n1", { orderId: "2611000TEST010", track: "SPXVN000000922", returnDate: "25/11/2026 14:59" }),
      parcel("x9", { orderId: "2611000TEST010", track: "SPXVN000000923", returnDate: "28/11/2026 10:00" }),
    ]);
    const op = (id: string, from: string) => call("POST", "/ops", { ops: [{ opId: crypto.randomUUID(), type: "absorb", id, from }] }, owner);
    expect((await op("n1", "o1")).data.results[0].ok).toBe(true);
    // 06/12/2026: Shopee cùng mã đơn + cùng loại = cùng kiện, kể cả khác lúc yêu cầu; dữ liệu kho của bản thừa chuyển sang bản giữ
    expect((await op("n1", "x9")).data.results[0].ok).toBe(true);
    const ch = ((await call("GET", "/sync?since=0", undefined, owner)).data.changes as any[]).filter((c) => c.type === "parcel");
    expect(ch.find((c) => c.parcel.id === "n1").parcel.trackingCodes).toContain("SPXVN000000921");
    expect(ch.find((c) => c.parcel.id === "o1").parcel.isDeleted).toBe(true);
  }, 60000);

  it("Shopee cùng mã đơn (06/12/2026): gộp cả khi bản thừa đã nhận -> bản giữ nhận trạng thái + ngày nhận; khác mã đơn / đơn hủy thì từ chối", async () => {
    await importParcels([
      parcel("k1", { orderId: "2612000TEST020", track: "SPXVN000000931", returnDate: "01/12/2026 10:00" }),
      parcel("s1", { orderId: "2612000TEST020", track: "SPXVN000000932", returnDate: "02/12/2026 10:00", items: [{ product: "Khác tên", color: "", size: "", qty: 1, returnedQty: 0 }] }),
      parcel("z1", { orderId: "2612000TEST021", track: "SPXVN000000933" }),
    ]);
    await scan(phoneA, "SPXVN000000932");
    const op = (id: string, from: string, token = owner) => call("POST", "/ops", { ops: [{ opId: crypto.randomUUID(), type: "absorb", id, from }] }, token);
    expect((await op("k1", "z1")).data.results[0].ok).toBe(false);
    expect((await op("k1", "s1", phoneA)).data.results[0].ok).toBe(false);
    expect((await op("k1", "s1")).data.results[0].ok).toBe(true);
    const ch = ((await call("GET", "/sync?since=0", undefined, owner)).data.changes as any[]).filter((c) => c.type === "parcel");
    const k = ch.find((c) => c.parcel.id === "k1").parcel;
    expect(k.status).toBe("Hàng đã trả");
    expect(k.recvDate).not.toBe("");
    expect(k.trackingCodes).toContain("SPXVN000000932");
    expect(ch.find((c) => c.parcel.id === "s1").parcel.isDeleted).toBe(true);
  }, 60000);
});

describe("dọn dòng sản phẩm lặp (30/11/2026)", () => {
  it("bỏ dòng không SKU trùng dòng có SKU; khác size giữ; chỉ chủ shop", async () => {
    await importParcels([parcel("q1", { platform: "Ngoài sàn", items: [
      { product: "Áo thử", color: "Xanh", size: "M", qty: 1, returnedQty: 0, skuId: "111" },
      { product: "Áo thử", color: "Xanh", size: "M", qty: 1, returnedQty: 0 },
      { product: "Áo thử", color: "Xanh", size: "L", qty: 1, returnedQty: 0 },
    ] })]);
    const op = (token = owner) => call("POST", "/ops", { ops: [{ opId: crypto.randomUUID(), type: "dedupeItems", id: "q1" }] }, token);
    expect((await op(phoneA)).data.results[0].ok).toBe(false);
    expect((await op()).data.results[0].ok).toBe(true);
    const p = ((await call("GET", "/sync?since=0", undefined, owner)).data.changes as any[]).find((c) => c.type === "parcel" && c.parcel.id === "q1").parcel;
    expect(p.items.map((i: any) => i.size + (i.skuId ? "+" : ""))).toEqual(["M+", "L"]);
  }, 60000);

  it("dedupeItems gộp cả dòng tên ngắn từ Sheet với tên dài Premium từ Excel (25/12/2026)", async () => {
    const long = "Áo Cardigan Len Tôn Dáng Lavi Studio / LUMI Unisex Nam Nữ - Premium Cao Cấp";
    await importParcels([parcel("q2", { platform: "Ngoài sàn", items: [
      { product: long, color: "Đỏ", size: "L", qty: 1, returnedQty: 1 },
      { product: "LUMI", color: "Đỏ", size: "L", qty: 1, returnedQty: 1 },
    ] })]);
    const before = ((await call("GET", "/sync?since=0", undefined, owner)).data.changes as any[]).find((c) => c.type === "parcel" && c.parcel.id === "q2").parcel;
    expect(before.items).toHaveLength(2);
    const r = await call("POST", "/ops", { ops: [{ opId: crypto.randomUUID(), type: "dedupeItems", id: "q2" }] }, owner);
    expect(r.data.results[0].ok).toBe(true);
    const p = ((await call("GET", "/sync?since=0", undefined, owner)).data.changes as any[]).find((c) => c.type === "parcel" && c.parcel.id === "q2").parcel;
    expect(p.items).toHaveLength(1);
    expect(p.items[0].product).toBe(long);
    expect(p.items[0].returnedQty).toBe(1);
  }, 60000);

  it("nạp đơn Shopee có hai dòng cùng một món (tên dài Premium + tên ngắn) chỉ lưu MỘT dòng; gửi lại y hệt vẫn nhận ra là không đổi (26/12/2026)", async () => {
    const long = "Áo Sweater Nỉ Lông Cáo Lavi Studio / I Love Pet Form Mới Cao Cấp - Premium Cao Cấp";
    const rows = [parcel("d1", { items: [
      { product: long, color: "Hồng phấn", size: "M", qty: 1, returnedQty: 1 },
      { product: "I LOVE PET", color: "Hồng phấn", size: "M", qty: 1, returnedQty: 1 },
    ] })];
    expect((await importParcels(rows)).status).toBe(200);
    const get = async () => ((await call("GET", "/sync?since=0", undefined, owner)).data.changes as any[]).find((c) => c.type === "parcel" && c.parcel.id === "d1").parcel;
    const p = await get();
    expect(p.items).toHaveLength(1);
    expect(p.items[0].product).toBe(long);
    expect(p.items[0].returnedQty).toBe(1);
    const again = await importParcels(rows);
    expect(again.data.unchanged).toBe(1);
  }, 60000);

  it("đơn ngoài sàn có hai dòng giống hệt nhau: nạp đơn KHÔNG gộp (người nhập cố ý) (26/12/2026)", async () => {
    await importParcels([parcel("d2", { platform: "Ngoài sàn", items: [
      { product: "Ve", color: "", size: "", qty: 1, returnedQty: 0 },
      { product: "Ve", color: "", size: "", qty: 1, returnedQty: 0 },
    ] })]);
    const p = ((await call("GET", "/sync?since=0", undefined, owner)).data.changes as any[]).find((c) => c.type === "parcel" && c.parcel.id === "d2").parcel;
    expect(p.items).toHaveLength(2);
  }, 60000);

  it("dedupeAllItems quét dọn đơn đã lưu có dòng lặp; chỉ chủ shop; đơn khác không đụng; có nhật ký (26/12/2026)", async () => {
    const long = "Áo Sweater Nỉ Lông Cáo Lavi Studio / I Love Pet Form Mới Cao Cấp - Premium Cao Cấp";
    await importParcels([
      parcel("d3", { platform: "Ngoài sàn", items: [{ product: long, color: "Hồng phấn", size: "M", qty: 1, returnedQty: 1 }, { product: "I LOVE PET", color: "Hồng phấn", size: "M", qty: 1, returnedQty: 1 }] }),
      parcel("d4", { items: [{ product: "Áo A", color: "Đen", size: "M", qty: 1, returnedQty: 0 }, { product: "Áo B", color: "Đen", size: "M", qty: 1, returnedQty: 0 }] }),
    ]);
    const s: any = await stub();
    await (runInDurableObject as any)(s, (_i: any, state: DurableObjectState) => {   // giả lập đơn cũ lưu từ trước khi có bộ gộp lúc nạp
      state.storage.sql.exec("UPDATE parcels SET data = json_set(data, '$.platform', 'Shopee') WHERE id = 'd3'");
    });
    const sweep = (token = owner) => call("POST", "/ops", { ops: [{ opId: crypto.randomUUID(), type: "dedupeAllItems" }] }, token);
    expect((await sweep(phoneA)).data.results[0].ok).toBe(false);
    const r = await sweep();
    expect(r.data.results[0].ok).toBe(true);
    expect(r.data.results[0].result.merged).toBe(1);
    const all = (await call("GET", "/sync?since=0", undefined, owner)).data.changes as any[];
    const get = (id: string) => all.find((c) => c.type === "parcel" && c.parcel.id === id).parcel;
    const fresh = ((await call("GET", "/sync?since=0", undefined, owner)).data.changes as any[]).find((c) => c.type === "parcel" && c.parcel.id === "d3").parcel;
    expect(fresh.items).toHaveLength(1);
    expect(fresh.items[0].product).toBe(long);
    expect(get("d4").items).toHaveLength(2);   // hai áo khác nhau: giữ nguyên
  }, 60000);

  it("import/fill chỉ điền màu/size cho đơn hủy ĐÃ CÓ và chưa có phân loại; không tạo đơn, không đè, không đổi trạng thái (26/12/2026)", async () => {
    await importParcels([
      parcel("f1", { orderType: "Đơn hủy", orderId: "FILL-A", status: "Hàng đã trả", items: [{ product: "Áo Polo Len DELAX Unisex", color: "", size: "", qty: 1, returnedQty: 1 }] }),
      parcel("f2", { orderType: "Đơn hủy", orderId: "FILL-B", items: [{ product: "Áo Polo Len DELAX Unisex", color: "Nâu", size: "L", qty: 1, returnedQty: 0 }] }),
      parcel("f3", { orderType: "Trả hàng/Hoàn tiền", orderId: "FILL-C", items: [{ product: "Áo Polo Len DELAX Unisex", color: "", size: "", qty: 1, returnedQty: 0 }] }),
    ]);
    const fill = (orders: unknown[]) => call("POST", "/import/fill", { orders }, undefined, { "X-Import-Key": "test-import-key" });
    const lines = [{ product: "Áo Polo Len DELAX Unisex", color: "Màu mơ", size: "L", qty: 1 }, { product: "Áo Polo Len DELAX Unisex", color: "Nâu", size: "XL", qty: 2 }];
    const r = await fill([
      { orderId: "FILL-A", items: lines }, { orderId: "FILL-B", items: lines }, { orderId: "FILL-C", items: lines }, { orderId: "NOPE-1", items: lines },
      { orderId: "FILL-A", items: [{ product: "x", color: "", size: "", qty: 1 }] },
    ]);
    expect(r.status).toBe(200);
    expect(r.data.missing.sort()).toEqual(["FILL-C", "NOPE-1"]);
    expect(r.data).toMatchObject({ filled: 1, notFound: 2 })   // NOPE-1 không có; FILL-C không phải đơn hủy;
    const all = ((await call("GET", "/sync?since=0", undefined, owner)).data.changes as any[]).filter((c) => c.type === "parcel").map((c) => c.parcel);
    const a = all.find((p) => p.id === "f1"), b = all.find((p) => p.id === "f2"), c = all.find((p) => p.id === "f3");
    expect(a.items.map((i: any) => i.color + "/" + i.size + "x" + i.qty + "r" + i.returnedQty)).toEqual(["Màu mơ/Lx1r1", "Nâu/XLx2r2"]);
    expect(a.status).toBe("Hàng đã trả");
    expect(b.items).toHaveLength(1);
    expect(b.items[0].color + "/" + b.items[0].size).toBe("Nâu/L");
    expect(c.items[0].color).toBe("");
    expect(all.filter((p) => p.orderId === "NOPE-1")).toHaveLength(0);
    // gửi lại lần nữa: đơn đã có phân loại nên không đổi gì
    const again = await fill([{ orderId: "FILL-A", items: lines }]);
    expect(again.data).toMatchObject({ filled: 0 });
    // không có khóa nhập thì bị từ chối
    expect((await call("POST", "/import/fill", { orders: [] }, undefined, {})).status).toBeGreaterThanOrEqual(400);
  }, 60000);

  it("import/fill nhận danh sách đơn Shopee Xử Lý: đơn đang chờ -> Không cần nhận; đã nhận / người dùng tự đặt thì giữ (27/12/2026)", async () => {
    await importParcels([
      parcel("fb1", { orderType: "Đơn hủy", orderId: "FBS-A", status: "Chưa trả" }),
      parcel("fb2", { orderType: "Đơn hủy", orderId: "FBS-B", status: "Hàng đã trả", recvDate: "20/12/2026 10:00:00" }),
      parcel("fb3", { orderType: "Đơn hủy", orderId: "FBS-C", status: "Không cần nhận" }),
    ]);
    const op = await call("POST", "/ops", { ops: [{ opId: "fbs-user-1", type: "setStatus", id: "fb3", status: "Chưa trả" }] }, owner);
    expect(op.status).toBe(200);
    const send = (fbs: unknown[]) => call("POST", "/import/fill", { orders: [], fbs }, undefined, { "X-Import-Key": "test-import-key" });
    const r = await send([{ orderId: "FBS-A", carrier: "Nhanh - Shopee Xử Lý" }, { orderId: "FBS-B" }, { orderId: "FBS-C" }, { orderId: "FBS-NOPE" }]);
    expect(r.status).toBe(200);
    expect(r.data).toMatchObject({ fbsClosed: 1, fbsMissing: ["FBS-NOPE"] });
    const all = async () => ((await call("GET", "/sync?since=0", undefined, owner)).data.changes as any[]).filter((c) => c.type === "parcel").map((c) => c.parcel);
    const get = (l: any[], id: string) => l.find((p) => p.id === id);
    let l = await all();
    expect(get(l, "fb1")).toMatchObject({ status: "Không cần nhận", extra: { forwardCarrier: "Nhanh - Shopee Xử Lý" } });
    expect(get(l, "fb2").status).toBe("Hàng đã trả");
    expect(get(l, "fb2").extra.forwardCarrier).toBe("Shopee Xử Lý");
    expect(get(l, "fb3").status).toBe("Chưa trả");   // người dùng tự đặt
    // gửi lại: không đổi gì nữa
    const rev = get(l, "fb1").rev;
    expect((await send([{ orderId: "FBS-A", carrier: "Nhanh - Shopee Xử Lý" }])).data).toMatchObject({ fbsClosed: 0 });
    l = await all();
    expect(get(l, "fb1").rev).toBe(rev);
    // hàng vẫn về thật: quét không tự nhận mà nói rõ lý do
    const scan = (await call("POST", "/ops", { ops: [{ opId: "fbs-scan-1", type: "scan", code: "FBS-A" }] }, owner)).data.results[0].result;
    expect(scan.outcome).toBe("needsManualCheck");
    expect(scan.message).toContain("Shopee");
  }, 60000);
});
