import { describe, expect, it } from "vitest";
import { saleworkTime, fetchTiktokRequests, fetchWaitingReturns, isTikTokCode, lockNote, loginMessage, SaleworkError } from "../src/salework";

// Lấy đơn chờ hoàn từ Salework: máy chủ GIẢ, dữ liệu GIẢ.
const NOW = Date.parse("2026-12-28T02:00:00Z");
const creds = { company: "shopgia", user: "nv1", pass: "mat khau&gia" };
const order = (n: number) => ({
  code: `58${String(n).padStart(16, "0")}`, channel: "Tiktok", state: "ĐANG CHỜ HOÀN", tiktokShopId: "s1", createdAt: "2026-12-20T03:00:00.000Z",
  customer: { name: "NGUOI MUA GIA", phone: "0900000000", address: "DIA CHI GIA" },
  delivery: { id: `GH${n}`, tracking_return: `RT${n}`, logistic: "GHTK", note: "GHI CHU GIA" },
  tiktok: { items: [{ item_name: "Áo giả", model_name: "Đen, L", amount: 2, price: 100 }] }, swItems: [{ productCode: "AO-DEN-L", amount: 2, price: 90 }],
});

function server(total: number, opt: { badPass?: boolean; hop?: string; apiError?: string } = {}) {
  const calls: { url: string; method: string; cookie: string; body: string }[] = [];
  const fetcher = async (url: string, init: RequestInit = {}): Promise<Response> => {
    const h = new Headers(init.headers), body = String(init.body ?? "");
    const method = init.method ?? "GET", cookie = h.get("Cookie") ?? "";
    calls.push({ url, method, cookie, body });
    const html = (s: string, headers: Record<string, string> = {}) => new Response(s, { headers: { "Content-Type": "text/html", ...headers } });
    if (url === "https://salework.net/login/shopgia") return html('<input name="password">', { "Set-Cookie": "PRE=1; Path=/" });
    if (url === "https://salework.net/login" && method === "GET") return html('<input name="password">');
    if (url === "https://salework.net/login") {
      if (opt.badPass) return new Response(null, { status: 302, headers: { Location: "/login/shopgia?error" } });
      return new Response(null, { status: 302, headers: { Location: opt.hop ?? "/home", "Set-Cookie": "SID=abc; Domain=.salework.net; Path=/" } });
    }
    if (url === "https://salework.net/login/shopgia?error") return html('<div id="message">Tài khoản <b>nv1</b> hoặc mật khẩu sai</div><input name="password">');
    if (url === "https://salework.net/home" || url === "https://stock.salework.net/") return html("ok");
    const b = JSON.parse(body);
    if (url.endsWith("/api/verify")) return Response.json(cookie.includes("SID=abc") ? { token: "tok" } : { error: "Xin hãy đăng nhập lại và tiếp tục!" });
    if (b.token !== "tok") return Response.json({ error: "Xin hãy đăng nhập lại và tiếp tục!" });
    if (url.endsWith("/api/getInitData")) return Response.json({ company_id: "c1", companyInfo: { tiktokShopId: [{ shopId: "s1", shopName: "Shop giả" }] } });
    if (opt.apiError) return Response.json({ error: opt.apiError });
    if (url.endsWith("/api/checkpayment")) {
      const all = Array.from({ length: total }, (_, i) => order(i));
      return Response.json({ orders: all.slice(b.params.start, b.params.start + b.params.pageSize) });
    }
    if (url.endsWith("/api/tiktok")) {
      const all = Array.from({ length: total }, (_, i) => ({ ordersn: order(i).code, returnsn: `40${i}`, status: 3, buyer_name: "NGUOI MUA GIA", reason_text: "GHI CHU GIA",
        return_item_list: [{ item_name: "Áo giả", model_name: "Đen, L", sku_id: 77, amount: 1, image: "x" }] }));
      return Response.json({ total, tiktokReturns: all.slice(b.params.start, b.params.start + b.params.pageSize) });
    }
    return new Response("?", { status: 404 });
  };
  return { fetcher, calls };
}

describe("lấy đơn chờ hoàn từ Salework", () => {
  it("đăng nhập rồi lấy đủ mọi trang, đúng ô cần dùng, không mang theo dữ liệu người mua", async () => {
    const s = server(230);
    const r = await fetchWaitingReturns(s.fetcher, creds, NOW);
    expect(r).toMatchObject({ pages: 3, complete: true });
    expect(new Set(r.orders.map((o) => o.code)).size).toBe(230);
    expect(r.orders[0]).toMatchObject({ track: "GH0", returnTrack: "RT0", carrier: "GHTK", shop: "Shop giả", items: [{ name: "Áo giả - Đen, L", qty: 2, price: 100 }] });
    expect(JSON.stringify(r)).not.toMatch(/NGUOI MUA|0900000000|DIA CHI|GHI CHU/);
  });

  it("chỉ gọi lệnh đọc, đúng bộ lọc Tiktok / Đang chờ hoàn / 25 ngày, mật khẩu chỉ gửi đúng một lần", async () => {
    const s = server(3);
    await fetchWaitingReturns(s.fetcher, creds, NOW);
    const paths = s.calls.filter((c) => c.method === "POST").map((c) => new URL(c.url).pathname);
    expect(paths).toEqual(["/login", "/api/verify", "/api/getInitData", "/api/checkpayment"]);
    const q = JSON.parse(s.calls.at(-1)!.body);
    expect(q.method).toBe("getOrdersReturn");
    expect(q.params).toMatchObject({ channel: "Tiktok", returned: "ĐANG CHỜ HOÀN", company_id: "c1", timestart: "2026-12-02T17:00:00.000Z", timeend: "2026-12-28T16:59:59.999Z" });
    const withPass = s.calls.filter((c) => c.body.includes("gia") && c.body.includes("password="));
    expect(withPass).toHaveLength(1);
    expect(new URLSearchParams(withPass[0]!.body).get("username")).toBe("shopgia/nv1");
    expect(new URLSearchParams(withPass[0]!.body).get("password")).toBe("mat khau&gia");
    // cookie không có Domain thì chỉ thuộc salework.net, không gửi sang trang kho
    expect(s.calls.find((c) => c.url.endsWith("/api/verify"))!.cookie).toBe("SID=abc");
  });

  it("sai mật khẩu: báo bước đăng nhập, không gọi tiếp, lời báo không chứa mật khẩu", async () => {
    const s = server(3, { badPass: true });
    const e = await fetchWaitingReturns(s.fetcher, creds, NOW).catch((x) => x) as SaleworkError;
    expect(e).toBeInstanceOf(SaleworkError);
    expect(e.step).toBe("login");
    expect(e.message).not.toContain(creds.pass);
    expect(e.message).toContain("Tài khoản *** hoặc mật khẩu sai");
    expect(s.calls.some((c) => c.url.includes("/api/"))).toBe(false);
  });

  it("tài khoản là email: đăng nhập ở trang chung, không ghép tên cửa hàng", async () => {
    const s = server(1);
    await fetchWaitingReturns(s.fetcher, { ...creds, user: "chu@example.com" }, NOW);
    expect(s.calls[0]!.url).toBe("https://salework.net/login");
    const sent = new URLSearchParams(s.calls.find((c) => c.body.includes("password="))!.body);
    expect(Object.fromEntries(sent)).toEqual({ username: "chu@example.com", password: creds.pass });
  });

  it("đọc lời báo của Salework, bỏ qua đoạn mã trong trang", () => {
    expect(loginMessage('<script>getElementById("message")</script><p class="text-danger small">Sai mật khẩu</p>', "nv1")).toBe("Sai mật khẩu");
    expect(loginMessage("<p>gì đó</p>", "nv1")).toBe("");
  });

  it("bị tạm chặn: báo còn bao lâu; không bị chặn (giờ = 0 hoặc đã qua) thì không báo", () => {
    expect(lockNote(`var countDownDate = ${NOW + 90_500};`, NOW)).toContain("91 giây");
    expect(lockNote("var countDownDate = 0;", NOW)).toBe("");
    expect(lockNote(`var countDownDate = ${NOW - 1};`, NOW)).toBe("");
  });

  it("bị chuyển sang trang ngoài salework.net thì dừng, không gửi gì tới đó", async () => {
    for (const hop of ["https://salework.net.evil.example/x", "http://salework.net/x"]) {
      const s = server(3, { hop });
      await expect(fetchWaitingReturns(s.fetcher, creds, NOW)).rejects.toMatchObject({ step: "login" });
      expect(s.calls.some((c) => c.url === hop)).toBe(false);
    }
  });

  it("Salework báo lỗi khi đọc đơn: báo đúng bước, không coi là 0 đơn", async () => {
    await expect(fetchWaitingReturns(server(3, { apiError: "Server busy" }).fetcher, creds, NOW)).rejects.toMatchObject({ step: "orders", message: "Salework báo: Server busy" });
  });

  it("trang Yêu cầu hoàn TikTok: đọc đủ trang, chỉ món khách trả, chỉ lệnh đọc, không mang dữ liệu người mua", async () => {
    const s = server(130);
    const r = await fetchTiktokRequests(s.fetcher, creds, NOW, 60);
    expect(r).toMatchObject({ pages: 2, complete: true });
    expect(r.requests).toHaveLength(130);
    expect(r.requests[0]).toEqual({ order: order(0).code, request: "400", status: "3", track: "", updated: 0, steps: [], items: [{ name: "Áo giả", model: "Đen, L", sku: "77", qty: 1 }] });
    expect(r.keys).toContain("return_item_list");
    expect(JSON.stringify(r)).not.toMatch(/NGUOI MUA|GHI CHU/);
    const asked = s.calls.filter((c) => c.url.endsWith("/api/tiktok")).map((c) => JSON.parse(c.body));
    expect(asked.map((b) => [b.method, b.params.reverseType, b.params.start])).toEqual([["getTiktokReturns", 3, 0], ["getTiktokReturns", 3, 100]]);
    // giờ Salework: giây, mili giây, chữ
    expect([saleworkTime(1767170000), saleworkTime("1767170000123"), saleworkTime("2026-12-01T00:00:00Z"), saleworkTime(undefined), saleworkTime("x")]).toEqual([1767170000000, 1767170000123, Date.parse("2026-12-01T00:00:00Z"), 0, 0]);
  });

  it("nhận ra mã đơn TikTok", () => {
    expect(isTikTokCode("580000000000000001")).toBe(true);
    expect(isTikTokCode("261228ABCDEF12")).toBe(false);
  });
});
