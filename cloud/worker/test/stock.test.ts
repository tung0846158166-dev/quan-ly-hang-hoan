/// <reference types="@cloudflare/vitest-pool-workers/types" />
import { env, runInDurableObject, SELF } from "cloudflare:test";
import { beforeEach, describe, expect, it } from "vitest";
import type { Env } from "../src/index";
import type { ShopDO } from "../src/shop";
import { Db } from "../src/db";
import { stage, StockLedger } from "../src/stock";

const E = env as unknown as Env;

async function call(method: string, path: string, body?: unknown, token?: string, extra: Record<string, string> = {}) {
  const headers: Record<string, string> = { ...extra };
  if (token) headers["Authorization"] = `Bearer ${token}`;
  if (body !== undefined) headers["Content-Type"] = "application/json";
  const res = await SELF.fetch("https://w.example/v1" + path, { method, headers, body: body === undefined ? undefined : JSON.stringify(body) });
  return { status: res.status, data: (await res.json()) as any };
}

let owner: string;
const skus = [{ sub: "ALFA_Nau_M", main: "ALFA", color: "Nâu", size: "M", name: "Áo Demo/ ALFA" }, { sub: "BETA_Den_M", main: "BETA", color: "Đen", size: "M", name: "Áo Demo/ BETA" }];
const catalog = (map = [{ variantId: "1:1", sub: "ALFA_Nau_M" }]) => call("PUT", "/stock/catalog", { skus, map }, owner);
const op = (body: Record<string, unknown>, opId: string = crypto.randomUUID()) =>
  call("POST", "/stock/ops", { ops: [{ opId, ...body }] }, owner).then((r) => r.data.results[0]);
const sales = (lines: unknown[]) => call("POST", "/stock/sales", { lines }, undefined, { "X-Import-Key": "test-import-key" });
const sku = async (sub = "ALFA_Nau_M") => (await call("GET", "/stock", undefined, owner)).data.skus.find((s: any) => s.sub === sub);
const line = (orderId: string, qty: number, status: string, over: Record<string, unknown> = {}) =>
  ({ orderId, variantId: "1:1", qty, status, createdAt: Date.now() + 60_000, ...over });

beforeEach(async () => {
  const s = E.SHOP.get(E.SHOP.idFromName("main"));
  await runInDurableObject(s, (_i: ShopDO, state: DurableObjectState) => {
    for (const t of ["devices", "pair_codes", "ops_done", "quota", "stock_skus", "stock_map", "stock_moves", "stock_sales", "stock_shelves", "stock_bags", "stock_returns", "stock_aliases", "stock_docs", "parcels", "parcel_codes", "audit_log", "scans", "return_watch"])
      state.storage.sql.exec(`DELETE FROM ${t}`);
    state.storage.sql.exec("DELETE FROM meta WHERE k LIKE 'stock_%' OR k LIKE 'cache:%'");
  });
  owner = (await call("POST", "/pair/bootstrap", { bootstrapKey: "test-bootstrap-key", deviceName: "Máy chủ", kind: "pc" })).data.token;
});

describe("sổ kho trên cloud", () => {
  it("máy tính hỏi 2 phút/lần: không đọc lại mọi phiếu hàng hoàn, vẫn nhận đủ phiếu khác", async () => {
    await catalog();
    await call("GET", "/stock/decisions?since=0&docs=0", undefined, owner);   // lần đầu dựng bản gộp
    const s = E.SHOP.get(E.SHOP.idFromName("main"));
    await runInDurableObject(s, (_i: ShopDO, state: DurableObjectState) => {
      for (let i = 0; i < 400; i++) state.storage.sql.exec("INSERT INTO stock_docs(id, kind, at, note, who, extra) VALUES (?, ?, 1, '', '', '{}')", "r" + i, ["return", "repaired", "undo-return"][i % 3]);
    });
    const ask = (docs: number) => runInDurableObject(s, (_i: ShopDO, state: DurableObjectState) => {
      const db = new Db(state.storage.sql);
      const page = new StockLedger(db).decisions(Date.now() + 1e9, docs) as { docs: { id: string }[] };
      return { reads: db.rowsRead, ids: page.docs.map((d) => d.id) };
    });
    const idle = await ask(0);
    expect(idle.ids).toEqual([]);
    expect(idle.reads).toBeLessThan(30);
    await runInDurableObject(s, (_i: ShopDO, state: DurableObjectState) => {
      for (const id of ["p1", "p2"]) state.storage.sql.exec("INSERT INTO stock_docs(id, kind, at, note, who, extra) VALUES (?, 'count', 1, '', '', '{}')", id);
    });
    const more = await ask(0);
    expect(more.ids).toEqual(["p1", "p2"]);
    expect(more.reads).toBeLessThan(30);
  });

  it("trạng thái đơn giống máy tính", () => {
    expect(["Chờ lấy hàng", "Đang giao", "Đã hủy", "Lạ lắm"].map(stage)).toEqual(["warehouse", "left", "cancelled", "unknown"]);
  });

  it("sổ hạn mức ghi ngay việc đọc nhiều và việc chạy theo giờ, không đợi 10 yêu cầu: cloud ngủ là mất phần chưa ghi (31/12/2026)", async () => {
    const many = Array.from({ length: 400 }, (_, i) => ({ sub: `N${i}_Den_L`, main: `N${i}`, color: "Đen", size: "L", name: `Áo Demo/ N${i}` }));
    await call("PUT", "/stock/catalog", { skus: many, map: [] }, owner);
    const stub = E.SHOP.get(E.SHOP.idFromName("main"));
    // đọc thẳng bảng = phần còn lại nếu cloud ngủ ngay lúc này
    const saved = () => runInDurableObject(stub, (_i: ShopDO, st: DurableObjectState) => {
      const r = st.storage.sql.exec("SELECT rows_read AS r, requests AS n FROM quota").toArray()[0] as { r: number; n: number } | undefined;
      return { r: Number(r?.r ?? 0), n: Number(r?.n ?? 0) };
    });
    await call("GET", "/quota", undefined, owner);
    const before = await saved();
    await call("GET", "/stock", undefined, owner);
    const heavy = await saved();
    expect(heavy.r - before.r).toBeGreaterThan(400);
    for (let i = 0; i < 3; i++) await call("GET", "/me", undefined, owner);
    expect((await saved()).n).toBe(heavy.n);                       // việc nhẹ vẫn gom lại, không ghi mỗi lần
    await runInDurableObject(stub, (i: ShopDO) => i.runDigest());
    expect((await saved()).r).toBeGreaterThan(heavy.r);
    expect((await call("GET", "/quota", undefined, owner)).data.byTask["gợi ý AI"][0]).toBeGreaterThan(0);
  });

  it("bảng mã nghìn dòng: hỏi kệ tốn vài lượt đọc; đổi mã, đổi kệ, giao dịch hỏng đều thấy ngay (31/12/2026)", async () => {
    const many = [...skus, ...Array.from({ length: 800 }, (_, i) => ({ sub: `M${i}_Den_L`, main: `M${i}`, color: "Đen", size: "L", name: `Áo Demo/ M${i}` }))];
    await call("PUT", "/stock/catalog", { skus: many, map: [] }, owner);
    const now = new Date(Date.now() + 7 * 3_600_000).toISOString();
    await call("POST", "/import", { source: "sheet", parcels: [{ id: "c1", orderId: "5800000000000000001", track: "TC1", returnTrack: "TC1", platform: "TikTok", status: "Hàng đã trả",
      recvDate: `${now.slice(8, 10)}/${now.slice(5, 7)}/${now.slice(0, 4)} ${now.slice(11, 16)}`, items: [{ product: "Hàng lạ", color: "Xám", size: "S", qty: 1 }] }] }, undefined, { "X-Import-Key": "test-import-key" });
    const ask = async () => (await call("GET", "/stock/return?parcelId=c1", undefined, owner)).data;
    const reads = async () => (await call("GET", "/quota", undefined, owner)).data.rowsRead.used as number;
    expect((await ask()).unknown).toHaveLength(1);
    const from = await reads();
    for (let i = 0; i < 5; i++) await ask();
    expect(await reads() - from).toBeLessThan(150);                                  // trước đây 5 lần tốn hơn 4.000
    const q = (await call("GET", "/quota", undefined, owner)).data;
    expect(q.byTask["GET /stock/return"][0]).toBe(6);
    expect(JSON.stringify(q.byTask)).not.toContain("c1");                            // sổ lượt đọc không ghi mã đơn

    // chọn mã tay: thấy ngay
    expect((await op({ type: "setAlias", parcelId: "c1", index: 0, sub: "ALFA_Nau_M" })).ok).toBe(true);
    expect((await ask()).lines).toMatchObject([{ sub: "ALFA_Nau_M", shelf: "" }]);
    // có kệ: thấy ngay
    expect((await op({ type: "addShelf", sub: "ALFA_Nau_M" })).ok).toBe(true);
    const shelf = (await ask()).lines[0].shelf;
    expect(shelf).toMatch(/^K-/);
    expect((await ask()).lines[0].shelf).toBe(shelf);
    // giao dịch bị hủy giữa chừng: bản gộp không giữ dữ liệu chưa lưu
    await runInDurableObject(E.SHOP.get(E.SHOP.idFromName("main")), (i: ShopDO, st: DurableObjectState) => {
      const db = (i as any).db;
      try { st.storage.transactionSync(() => { db.run("DELETE FROM stock_shelves"); expect(db.table("stock_shelves")).toEqual([]); throw new Error("hủy"); }); } catch { /* cố ý */ }
      expect(db.table("stock_shelves")).toHaveLength(1);
    });
    // bỏ mã khỏi bảng mã: thấy ngay
    await call("PUT", "/stock/catalog", { skus: [skus[1]], map: [] }, owner);
    expect((await call("GET", "/stock/decisions?since=0", undefined, owner)).data.aliases).toHaveLength(1);
    expect((await call("GET", "/stock/skus", undefined, owner)).data.skus).toHaveLength(1);
    expect((await ask()).lines.map((l: any) => l.sub)).not.toContain("ALFA_Nau_M");
  }, 30_000);

  it("nhập bao, chuyển lên kệ, đếm lại; gửi lại cùng thao tác không làm hai lần", async () => {
    await catalog();
    const first = await op({ type: "receiveBag", location: "góc trái", lines: [{ sub: "ALFA_Nau_M", qty: 40 }] }, "bag-op-0001");
    const again = await op({ type: "receiveBag", location: "góc trái", lines: [{ sub: "ALFA_Nau_M", qty: 40 }] }, "bag-op-0001");
    expect([first.bag, again.bag]).toEqual([1, 1]);
    expect((await op({ type: "bagToShelf", bag: 1, sub: "ALFA_Nau_M", qty: 15 })).shelf).toBe("K-01");
    expect((await op({ type: "bagToShelf", bag: 1, sub: "ALFA_Nau_M", qty: 99 })).ok).toBe(false);
    expect(await sku()).toMatchObject({ shelf: 15, bagged: 25, shelfCode: "K-01" });
    expect((await op({ type: "shelfCount", sub: "ALFA_Nau_M", qty: 12 })).difference).toBe(-3);
    expect((await op({ type: "shelfRemove", sub: "ALFA_Nau_M", qty: 20 })).ok).toBe(false);
    await op({ type: "shelfRemove", sub: "ALFA_Nau_M", qty: 2 });
    expect(await sku()).toMatchObject({ shelf: 10, bagged: 25 });
  });

  // 27/12/2026: một sổ chung cho máy tính và điện thoại
  const doc = (docId: string, over: Record<string, unknown> = {}) => op({ type: "postDoc", docId, kind: "in", at: 1000, note: "xưởng giao", who: "Máy kho",
    moves: [{ sub: "ALFA_Nau_M", good: 10, damaged: 0, place: "B7", ref: "" }], extra: { bags: [{ no: 7, location: "A-03" }] }, ...over });
  const docs = async (since = 0) => (await call("GET", "/stock/decisions?since=0&docs=" + since, undefined, owner)).data.docs as any[];

  it("phiếu của máy tính vào sổ chung đúng một lần, kèm bao và vị trí", async () => {
    await catalog();
    expect((await doc("pcdoc-0001")).ok).toBe(true);
    expect((await doc("pcdoc-0001")).already).toBe(true);   // opId khác nhưng cùng số phiếu
    expect(await sku()).toMatchObject({ bagged: 10, shelf: 0 });
    expect((await call("GET", "/stock", undefined, owner)).data.bags).toMatchObject([{ no: 7, location: "A-03", lines: [{ sub: "ALFA_Nau_M", qty: 10 }] }]);
    await doc("pcdoc-0002", { kind: "bagloc", moves: [], extra: { bags: [{ no: 7, location: "C-01" }] } });
    expect((await call("GET", "/stock", undefined, owner)).data.bags[0].location).toBe("C-01");
    expect((await op({ type: "receiveBag", lines: [{ sub: "ALFA_Nau_M", qty: 1 }] })).bag).toBe(8);   // số bao không trùng với máy tính
  });

  it("việc làm trên điện thoại trả về cho máy tính: đủ dòng, có tên máy, chỉ lấy phần mới; hàng hoàn không gửi lặp", async () => {
    await catalog();
    await op({ type: "shelfAdd", sub: "ALFA_Nau_M", qty: 5 });
    await op({ type: "shelfCount", sub: "ALFA_Nau_M", qty: 5 });
    const all = await docs();
    expect(all.map((d) => [d.kind, d.who, d.moves.length, d.moves[0].good])).toEqual([["in", "Máy chủ", 1, 5], ["count", "Máy chủ", 1, 0]]);
    expect(await docs(all[0].seq)).toHaveLength(1);
    expect((await sku()).countedAt).toBeGreaterThan(0);
    expect((await sku("BETA_Den_M")).countedAt).toBe(0);
  });

  it("thao tác cũ trước khi có sổ phiếu vẫn được gửi về máy tính", async () => {
    await catalog();
    await runInDurableObject(E.SHOP.get(E.SHOP.idFromName("main")), (_i: ShopDO, state: DurableObjectState) => {
      state.storage.sql.exec("INSERT INTO stock_moves(doc, kind, sub, good, damaged, place, ref, at) VALUES ('cu:1','in','ALFA_Nau_M',4,0,'K','',500), ('cu:2','return','ALFA_Nau_M',1,0,'K','P1',600)");
    });
    expect((await docs()).map((d) => d.id)).toEqual(["cu:1"]);
  });

  it("xóa kệ ở máy tính thì kệ mất hẳn, số cũ không cấp lại", async () => {
    await catalog();
    await op({ type: "addShelf", sub: "ALFA_Nau_M" });
    await doc("pcdoc-0003", { kind: "unshelve", moves: [], extra: { removed: ["K-01"] } });
    expect((await call("GET", "/stock/decisions?since=0", undefined, owner)).data.shelves).toEqual([]);
    expect((await op({ type: "addShelf", sub: "ALFA_Nau_M" })).shelf).toBe("K-02");
  });

  it("đơn bán chỉ một nơi trừ: máy tính đã trừ thì Sheet không trừ nữa, và ngược lại", async () => {
    await catalog();
    await doc("pcdoc-0004", { kind: "sold", moves: [{ sub: "ALFA_Nau_M", good: -2, damaged: 0, place: "", ref: "A" }], extra: {} });
    expect((await sales([line("A", 2, "Đang giao")])).status).toBe(422);
    expect(await sku()).toMatchObject({ loose: -2 });
  });

  it("phiếu sai không ghi gì", async () => {
    await catalog();
    for (const bad of [{ kind: "return" }, { moves: [{ sub: "ALFA_Nau_M", good: 1.5, damaged: 0, place: "K", ref: "" }] }, { moves: [{ sub: "ALFA_Nau_M", good: 1, damaged: 0, place: "Z", ref: "" }] }])
      expect((await doc("pcdoc-bad1", bad)).ok).toBe(false);
    expect(await docs()).toEqual([]);
  });

  it("đơn bán trừ kệ trước, một lần duy nhất; đơn cũ và đơn chưa gửi không trừ", async () => {
    await catalog();
    await op({ type: "receiveBag", lines: [{ sub: "ALFA_Nau_M", qty: 5 }] });
    await op({ type: "shelfAdd", sub: "ALFA_Nau_M", qty: 3 });
    await sales([line("A", 2, "Chờ lấy hàng")]);
    expect(await sku()).toMatchObject({ shelf: 3, bagged: 5, toPick: 2 });

    const sent = [line("A", 2, "Đang giao"), line("CU", 4, "Hoàn thành", { createdAt: 1000 }), line("HUY", 1, "Đã hủy"), line("B", 2, "Đang giao")];
    expect((await sales(sent)).data.deducted).toBe(4);
    expect((await sales(sent)).data.deducted).toBe(0);
    expect(await sku()).toMatchObject({ shelf: 0, bagged: 4, toPick: 0 }); // 3 từ kệ, 1 từ bao
  });

  it("đơn chưa nhận ra mã được cộng vào đúng mã sau khi máy tính gửi ghép mã", async () => {
    await catalog();
    await sales([line("C", 2, "Đang giao", { variantId: "9:9" })]);
    expect((await sku("BETA_Den_M")).loose).toBe(0);
    await catalog([{ variantId: "1:1", sub: "ALFA_Nau_M" }, { variantId: "9:9", sub: "BETA_Den_M" }]);
    expect((await sku("BETA_Den_M")).loose).toBe(-2);
  });

  it("chọn mã cho món tên cụt (Viettel Post: \"Ve\", không màu/size): cloud tự ghi tên + màu + size của mã vào đơn (điện thoại bản cũ cũng được)", async () => {
    await catalog();
    await call("POST", "/import", { source: "sheet", signature: "s2", parcels: [
      { id: "V1", orderId: "O-V1", track: "TRKV1", platform: "Ngoài sàn", orderType: "Đổi hàng", status: "Chưa trả", price: 1, items: [{ product: "Ve", color: "", size: "", qty: 1, returnedQty: 0 }] },
      { id: "V2", orderId: "O-V2", track: "TRKV2", platform: "Ngoài sàn", orderType: "Đổi hàng", status: "Chưa trả", price: 1, items: [{ product: "Áo Cũ", color: "Đỏ", size: "L", qty: 1, returnedQty: 0 }] },
    ] }, undefined, { "X-Import-Key": "test-import-key" });
    const items = async (id: string) => (await call("GET", "/sync?since=0", undefined, owner)).data.changes.map((c: any) => c.parcel).find((p: any) => p.id === id).items;
    expect((await op({ type: "setAlias", parcelId: "V1", index: 0, sub: "BETA_Den_M" })).ok).toBe(true);
    expect(await items("V1")).toEqual([expect.objectContaining({ product: "Áo Demo/ BETA", color: "Đen", size: "M", qty: 1 })]);
    // món đã đủ màu/size: giữ nguyên, chọn mã vẫn thành công
    expect((await op({ type: "setAlias", parcelId: "V2", index: 0, sub: "BETA_Den_M" })).ok).toBe(true);
    expect(await items("V2")).toEqual([expect.objectContaining({ product: "Áo Cũ", color: "Đỏ", size: "L" })]);
  });

  it("đơn 2+ sản phẩm tên cụt: mỗi món chọn mã riêng, dòng giống hệt nhau đổi cùng lúc, món khác không bị đụng", async () => {
    await catalog();
    await call("POST", "/import", { source: "sheet", signature: "s3", parcels: [
      { id: "M1", orderId: "O-M1", track: "TRKM1", platform: "Ngoài sàn", orderType: "Đổi hàng", status: "Chưa trả", price: 1, items: [
        { product: "Ve", color: "", size: "", qty: 1, returnedQty: 0 },
        { product: "Ve", color: "", size: "", qty: 1, returnedQty: 0 },
        { product: "Dh", color: "", size: "", qty: 1, returnedQty: 0 },
      ] },
    ] }, undefined, { "X-Import-Key": "test-import-key" });
    const items = async () => (await call("GET", "/sync?since=0", undefined, owner)).data.changes.map((c: any) => c.parcel).find((p: any) => p.id === "M1").items;
    const view = () => call("GET", "/stock/return?parcelId=M1", undefined, owner).then((r) => r.data);
    expect((await op({ type: "setAlias", parcelId: "M1", index: 0, sub: "BETA_Den_M" })).ok).toBe(true);
    expect((await items()).map((i: any) => [i.product, i.color, i.size])).toEqual([["Áo Demo/ BETA", "Đen", "M"], ["Áo Demo/ BETA", "Đen", "M"], ["Dh", "", ""]]);
    expect((await view()).unknown.map((u: any) => u.index)).toEqual([2]);   // chỉ còn món "Dh" chờ chọn
    expect((await op({ type: "setAlias", parcelId: "M1", index: 2, sub: "ALFA_Nau_M" })).ok).toBe(true);
    expect((await items()).map((i: any) => [i.product, i.color])).toEqual([["Áo Demo/ BETA", "Đen"], ["Áo Demo/ BETA", "Đen"], ["Áo Demo/ ALFA", "Nâu"]]);
    const v = await view();
    expect(v.unknown).toEqual([]);
    expect(v.lines.map((l: any) => [l.sub, l.qty]).sort()).toEqual([["ALFA_Nau_M", 1], ["BETA_Den_M", 2]]);
  });

  it("đơn thật có 2 sản phẩm nhưng file Viettel Post chỉ ghi 1 dòng: thêm món thứ hai bằng mã, không đụng món cũ, nạp lại file không mất", async () => {
    await catalog();
    const imp = () => call("POST", "/import", { source: "sheet", signature: "s4", parcels: [
      { id: "N1", orderId: "O-N1", track: "TRKN1", platform: "Ngoài sàn", orderType: "Đổi hàng", status: "Chưa trả", price: 1, items: [{ product: "Ve", color: "", size: "", qty: 1, returnedQty: 0 }] },
    ] }, undefined, { "X-Import-Key": "test-import-key" });
    await imp();
    const items = async () => (await call("GET", "/sync?since=0", undefined, owner)).data.changes.map((c: any) => c.parcel).find((p: any) => p.id === "N1").items;
    const view = () => call("GET", "/stock/return?parcelId=N1", undefined, owner).then((r) => r.data);
    expect((await op({ type: "setAlias", parcelId: "N1", index: 0, sub: "BETA_Den_M" })).ok).toBe(true);
    expect((await op({ type: "addItem", parcelId: "N1", sub: "ALFA_Nau_M" })).ok).toBe(true);
    expect((await items()).map((i: any) => [i.product, i.color, i.size, i.qty])).toEqual([["Áo Demo/ BETA", "Đen", "M", 1], ["Áo Demo/ ALFA", "Nâu", "M", 1]]);
    const v = await view();
    expect(v.unknown).toEqual([]);
    expect(v.lines.map((l: any) => [l.sub, l.qty]).sort()).toEqual([["ALFA_Nau_M", 1], ["BETA_Den_M", 1]]);
    await imp();   // file nạp lại: không được mất món vừa thêm
    expect((await items()).length).toBe(2);
    expect((await op({ type: "addItem", parcelId: "N1", sub: "KHONG_CO" })).ok).toBe(false);
    expect((await op({ type: "addItem", parcelId: "N1", sub: "BETA_Den_M" })).ok).toBe(true);   // cùng mã lần nữa = thêm 1 cái nữa
    expect((await view()).lines.find((l: any) => l.sub === "BETA_Den_M").qty).toBe(2);
  });

  it("gắn mã cho CẢ MẪU: một lần chọn, kiện khác cùng tên khác màu / size tự nhận; màu không có thì vẫn chờ chọn (26/12/2026)", async () => {
    const pet = (sub: string, color: string, size: string) => ({ sub, main: "PET", color, size, name: "Áo Demo Thú Cưng/ PET" });
    expect((await call("PUT", "/stock/catalog", { skus: [pet("PET_Hong_M", "Hồng", "M"), pet("PET_Hong_L", "Hồng", "L"), pet("PET_Den_M", "Đen", "M")], map: [] }, owner)).status).toBe(200);
    const name = "Áo Thú Cưng Form Mới Cao Cấp";   // tên đăng bán không có mã mẫu: máy không tự nhận
    const mk = (id: string, color: string, size: string) => ({ id, orderId: "O-" + id, track: "TRK" + id, platform: "Shopee", orderType: "Trả hàng", status: "Chưa trả", price: 1, items: [{ product: name, color, size, qty: 1, returnedQty: 1 }] });
    await call("POST", "/import", { source: "sheet", signature: "s5", parcels: [mk("X1", "Hồng", "M"), mk("X2", "Hồng", "L"), mk("X3", "Đen", "M"), mk("X4", "Tím", "M"), mk("X5", "Hồng", "XL")] }, undefined, { "X-Import-Key": "test-import-key" });
    const view = (id: string) => call("GET", "/stock/return?parcelId=" + id, undefined, owner).then((r) => r.data);
    for (const id of ["X1", "X2", "X3", "X4", "X5"]) expect((await view(id)).unknown).toHaveLength(1);
    expect((await op({ type: "setAlias", parcelId: "X1", index: 0, sub: "PET_Hong_M", model: true })).ok).toBe(true);
    expect((await view("X2")).lines.map((l: any) => l.sub)).toEqual(["PET_Hong_L"]);
    expect((await view("X3")).lines.map((l: any) => l.sub)).toEqual(["PET_Den_M"]);
    expect((await view("X4")).unknown).toHaveLength(1);   // màu Tím không có trong mẫu: KHÔNG đoán
    expect((await view("X5")).unknown).toHaveLength(1);   // size XL không có trong mẫu: KHÔNG đoán
  });

  it("kiện đã xác nhận đủ số cái mà sau đó nhận ra mã khác: KHÔNG hỏi lại, KHÔNG cộng tồn lần hai (26/12/2026)", async () => {
    await catalog();
    const imp = (sig: string, parcels: unknown[]) => call("POST", "/import", { source: "sheet", signature: sig, parcels }, undefined, { "X-Import-Key": "test-import-key" });
    await imp("z1", [{ id: "Z1", orderId: "O-Z1", track: "TRKZ1", platform: "TikTok", orderType: "Trả hàng", status: "Chưa trả", price: 1, items: [{ product: "Tên Lạ Z", color: "Xanh", size: "M", qty: 1, returnedQty: 0 }] }]);
    await call("POST", "/ops", { ops: [{ opId: crypto.randomUUID(), type: "scan", code: "TRKZ1" }] }, owner);
    const view = () => call("GET", "/stock/return?parcelId=Z1", undefined, owner).then((r) => r.data);
    await op({ type: "setAlias", parcelId: "Z1", index: 0, sub: "BETA_Den_M" });
    await op({ type: "returnIn", parcelId: "Z1", sub: "BETA_Den_M" });
    await op({ type: "setAlias", parcelId: "Z1", index: 0, sub: "ALFA_Nau_M" });
    expect((await view()).lines).toMatchObject([{ sub: "ALFA_Nau_M", qty: 1, done: "clean" }]);
    expect((await op({ type: "returnIn", parcelId: "Z1", sub: "ALFA_Nau_M" })).already).toBe(true);
    expect(await sku("ALFA_Nau_M")).toMatchObject({ shelf: 0 });
    await op({ type: "returnUndo", parcelId: "Z1", sub: "BETA_Den_M" });
    expect((await view()).lines).toMatchObject([{ sub: "ALFA_Nau_M", done: "" }]);   // hoàn tác thì xác nhận lại được
    expect((await op({ type: "returnIn", parcelId: "Z1", sub: "ALFA_Nau_M" })).ok).toBe(true);
    // danh sách "Chờ vào kệ" trên điện thoại: kiện nào đã xử lý mấy cái
    const shelved = (await call("GET", "/stock/shelved", undefined, owner)).data;
    expect(shelved.baseline).toBeGreaterThan(0);
    expect(shelved.parcels.find((x: any) => x.id === "Z1").qty).toBeGreaterThan(0);
    expect(await sku("ALFA_Nau_M")).toMatchObject({ shelf: 1 });
  });

  it("quét kiện khi máy tính tắt: cloud nhận mã, vào kệ một lần, hàng hỏng không lên kệ", async () => {
    await catalog();
    const parcel = (id: string, items: unknown[]) => ({ id, orderId: "O-" + id, track: "TRK" + id, platform: "TikTok", orderType: "Trả hàng", status: "Chưa trả", price: 1, items });
    await call("POST", "/import", { source: "sheet", signature: "s1", parcels: [
      parcel("P1", [{ product: "Áo Demo/ ALFA", color: "Nâu", size: "M", qty: 2, returnedQty: 0 }]),
      parcel("P2", [{ product: "Tên Lạ", color: "Xanh", size: "M", qty: 1, returnedQty: 0 }]),
    ] }, undefined, { "X-Import-Key": "test-import-key" });
    const view = (id: string) => call("GET", "/stock/return?parcelId=" + id, undefined, owner).then((r) => r.data);
    expect((await view("P1")).ready).toBe(false);
    expect((await op({ type: "returnIn", parcelId: "P1", sub: "ALFA_Nau_M" })).ok).toBe(false);
    await call("POST", "/ops", { ops: [{ opId: crypto.randomUUID(), type: "scan", code: "TRKP1" }, { opId: crypto.randomUUID(), type: "scan", code: "TRKP2" }] }, owner);

    expect(await view("P1")).toMatchObject({ ready: true, lines: [{ sub: "ALFA_Nau_M", qty: 2, done: "" }], unknown: [] });
    expect((await op({ type: "returnIn", parcelId: "P1", sub: "ALFA_Nau_M" })).shelf).toBe("K-01");
    expect((await op({ type: "returnIn", parcelId: "P1", sub: "ALFA_Nau_M" })).already).toBe(true);
    expect(await sku()).toMatchObject({ shelf: 2 });

    const unknown = (await view("P2")).unknown;
    expect(unknown).toHaveLength(1);
    await op({ type: "setAlias", parcelId: "P2", index: unknown[0].index, sub: "BETA_Den_M" });
    expect((await view("P2")).lines).toEqual([{ sub: "BETA_Den_M", qty: 1, indexes: [0], shelf: "", done: "" }]);
    expect((await call("GET", "/stock/skus", undefined, owner)).data.skus.length).toBeGreaterThan(1);
    await op({ type: "returnIn", parcelId: "P2", sub: "BETA_Den_M", outcome: "dirty" });
    expect(await sku("BETA_Den_M")).toMatchObject({ shelf: 0, damaged: 1 });

    const d = (await call("GET", "/stock/decisions?since=0", undefined, owner)).data;
    expect(d.returns.map((r: any) => [r.parcelId, r.outcome, r.qty])).toEqual([["P1", "clean", 2], ["P2", "dirty", 1]]);
    expect(d.aliases).toHaveLength(1);

    await op({ type: "returnRepair", parcelId: "P2", sub: "BETA_Den_M" });
    expect(await sku("BETA_Den_M")).toMatchObject({ shelf: 1, damaged: 0 });
    await op({ type: "returnUndo", parcelId: "P2", sub: "BETA_Den_M" });
    expect(await sku("BETA_Den_M")).toMatchObject({ shelf: 0, damaged: 0 });
  });

  it("từ chối mã lạ, chưa ghép thiết bị, chưa có bảng mã", async () => {
    expect((await sales([line("A", 1, "Đang giao")])).status).toBe(422);
    expect((await call("GET", "/stock")).status).toBe(401);
    await catalog();
    expect((await op({ type: "shelfAdd", sub: "KHONG_CO", qty: 1 })).ok).toBe(false);
  });
});
