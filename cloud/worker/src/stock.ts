// Sổ kho trên cloud: danh sách mã (theo Salework), kệ, bao, phiếu nhập xuất và tự trừ theo đơn bán. Luật giống StockStore.cs của máy tính.
// Số tồn = tổng stock_moves. Không sửa, không xóa phiếu cũ. Không giữ thông tin người mua: đơn bán chỉ có mã đơn, mã phân loại, số lượng, trạng thái.
import type { Db, Row } from "./db";
import { aliasKey, Matcher, modelKey, type ItemIn } from "./match";
import { ReceiveStatus } from "../../core/src/scan";

/** 0 sạch đẹp (vào kệ), 1 rách / bẩn, 2 sai / thiếu / lỗi: cùng số với ReturnOutcome của máy tính. */
const OUTCOMES = ["clean", "dirty", "claim"] as const;

interface ReturnLine { index: number; product: string; color: string; size: string; qty: number; sub: string | null; aliasKey: string }

/** "dd/MM/yyyy HH:mm[:ss]" giờ Việt Nam -> mili-giây; không đọc được thì null. */
function vnMillis(text: string): number | null {
  const m = /^(\d{1,2})\/(\d{1,2})\/(\d{4})(?:\s+(\d{1,2}):(\d{2}))?/.exec(text.trim());
  return m ? Date.UTC(+m[3]!, +m[2]! - 1, +m[1]!, +(m[4] ?? 0), +(m[5] ?? 0)) - 7 * 3_600_000 : null;
}

export class StockError extends Error {}
const refuse = (message: string): never => { throw new StockError(message); };

export type Stage = "warehouse" | "left" | "cancelled" | "unknown";

const key = (s: string) => s.normalize("NFD").replace(/[̀-ͯ]/g, "").replace(/[đĐ]/g, "d").toLowerCase().replace(/[^a-z0-9]/g, "");

/** Hàng rời kho khi đơn sang "Đang giao". Trạng thái lạ: không trừ, báo ra để kiểm tra (không đoán). */
export function stage(status: string): Stage {
  switch (key(status)) {
    case "chothanhtoan": case "cholayhang": case "daxuly": case "giaolai": case "danghuy": case "chohoadon": return "warehouse";
    case "danggiao": case "chokhachnhan": case "hoanthanh": case "trahang": return "left";
    case "dahuy": return "cancelled";
    default: return "unknown";
  }
}

const needsPicking = (status: string) => stage(status) === "warehouse" && !["chothanhtoan", "danghuy"].includes(key(status));

const text = (v: unknown, name: string, max = 200): string => {
  if (typeof v !== "string" || v.trim().length === 0 || v.length > max) refuse(`Thiếu hoặc sai "${name}".`);
  return (v as string).trim();
};
const optional = (v: unknown): string => (typeof v === "string" ? v.trim().slice(0, 200) : "");
const count = (v: unknown, name: string, min = 1): number => {
  if (typeof v !== "number" || !Number.isInteger(v) || v < min || v > 100_000) refuse(`"${name}" phải là số nguyên từ ${min}.`);
  return v as number;
};
const list = (v: unknown, name: string, max: number): Record<string, unknown>[] => {
  if (!Array.isArray(v) || v.length > max || v.some((x) => typeof x !== "object" || x === null)) refuse(`"${name}" không hợp lệ hoặc quá ${max} dòng.`);
  return v as Record<string, unknown>[];
};

/** Loại phiếu máy tính được gửi vào sổ chung. Hàng hoàn đi đường riêng (stock_returns) nên không có ở đây. */
const POSTED = ["in", "out", "sold", "count", "damaged", "undo", "shelve", "shelfcount", "unshelve", "bagloc"];
/** Phiếu hàng hoàn: hai bên đã trao đổi qua "returns". */
/** Trùng nguyên văn với chỉ mục stock_docs_other (db.ts): khác chữ là câu hỏi 2 phút/lần của máy tính đọc lại cả sổ (01/01/2027: 2.653 lượt/lần). */
const RETURN_KINDS = "'return','repaired','undo-return'";

/** Kệ trước, rồi hàng chưa xếp, sau cùng tới bao. */
const SHELF = "K";
const LOOSE = "";

export class StockLedger {
  constructor(private readonly db: Db) {}

  private meta(k: string): string { return String(this.db.first<Row>("SELECT v FROM meta WHERE k = ?", k)?.v ?? ""); }
  private setMeta(k: string, v: string): void { this.db.run("INSERT OR REPLACE INTO meta(k, v) VALUES (?, ?)", k, v); }

  // ---------------------------------------------------------------- danh sách mã
  /** Máy tính gửi bảng mã và việc ghép phân loại Shopee -> mã phụ. Lần đầu là mốc bắt đầu sổ (tồn từ 0). */
  setCatalog(body: Record<string, unknown>, now: number): { skus: number; mapped: number } {
    const skus = list(body.skus, "skus", 5000).map((s) => ({ sub: text(s.sub, "sub"), main: text(s.main, "main"), color: optional(s.color), size: optional(s.size), name: optional(s.name) }));
    if (skus.length === 0) refuse("Bảng mã trống, giữ nguyên bảng đang có.");
    const map = list(body.map ?? [], "map", 20000).map((m) => ({ variant: text(m.variantId, "variantId"), sub: text(m.sub, "sub") }));
    // mốc bắt đầu sổ theo máy tính, để hai bên nhận cùng những kiện
    if (typeof body.baseline === "number" && body.baseline > 0) this.setMeta("stock_baseline", String(Math.floor(body.baseline)));
    else if (!this.meta("stock_baseline")) this.setMeta("stock_baseline", String(now));

    const old = new Map(this.db.all<Row>("SELECT sub, main, color, size, name FROM stock_skus").map((r) => [String(r.sub), `${r.main}|${r.color}|${r.size}|${r.name}`]));
    for (const s of skus) {
      if (old.get(s.sub) !== `${s.main}|${s.color}|${s.size}|${s.name}`)
        this.db.run("INSERT OR REPLACE INTO stock_skus(sub, main, color, size, name) VALUES (?, ?, ?, ?, ?)", s.sub, s.main, s.color, s.size, s.name);
      old.delete(s.sub);
    }
    for (const sub of old.keys()) this.db.run("DELETE FROM stock_skus WHERE sub = ?", sub);

    const mapped = this.mapping();
    for (const m of map) {
      if (mapped.get(m.variant) !== m.sub) this.db.run("INSERT OR REPLACE INTO stock_map(variant_id, sub) VALUES (?, ?)", m.variant, m.sub);
      mapped.delete(m.variant);
    }
    for (const variant of mapped.keys()) this.db.run("DELETE FROM stock_map WHERE variant_id = ?", variant);
    for (const a of list(body.aliases ?? [], "aliases", 20000)) this.setAlias(text(a.key, "key", 600), text(a.sub, "sub"));
    // số kệ theo máy tính (tem đã in theo số đó)
    for (const s of list(body.shelves ?? [], "shelves", 5000)) {
      const code = text(s.code, "code", 20), sub = text(s.sub, "sub");
      if (this.db.first<Row>("SELECT sub FROM stock_shelves WHERE code = ?", code)?.sub === sub) continue;
      this.db.run("DELETE FROM stock_shelves WHERE code = ? OR sub = ?", code, sub);
      this.db.run("INSERT INTO stock_shelves(code, sub) VALUES (?, ?)", code, sub);
    }
    return { skus: skus.length, mapped: map.length };
  }

  private mapping(): Map<string, string> {
    return new Map(this.db.all<Row>("SELECT variant_id, sub FROM stock_map").map((r) => [String(r.variant_id), String(r.sub)]));
  }

  private setAlias(k: string, sub: string): void {
    if (this.db.first<Row>("SELECT sub FROM stock_aliases WHERE key = ?", k)?.sub !== sub)
      this.db.run("INSERT OR REPLACE INTO stock_aliases(key, sub) VALUES (?, ?)", k, sub);
  }

  // ---------------------------------------------------------------- hàng hoàn của một kiện
  private parcel(parcelId: string): Record<string, unknown> {
    const row = this.db.first<Row>("SELECT data FROM parcels WHERE id = ?", parcelId);
    if (!row) refuse("Không tìm thấy kiện.");
    return JSON.parse(String(row!.data)) as Record<string, unknown>;
  }

  private returnLines(p: Record<string, unknown>): ReturnLine[] {
    const catalog = this.db.table("stock_skus").map((r) => ({
      main: String(r.main), sub: String(r.sub), color: String(r.color), size: String(r.size), name: String(r.name),
    }));
    const known = new Set(catalog.map((c) => c.sub));
    const aliases = new Map(this.db.table("stock_aliases").map((r) => [String(r.key), String(r.sub)]));
    const matcher = new Matcher(catalog);
    const items = (Array.isArray(p.items) ? p.items : []) as (ItemIn & { qty?: number; returnedQty?: number })[];
    const returned = (i: { returnedQty?: number }) => Number(i.returnedQty) || 0;
    const mixed = items.some((i) => returned(i) > 0) && items.some((i) => returned(i) <= 0);
    return items.flatMap((it, index) => {
      if (mixed && returned(it) <= 0) return [];
      const item: ItemIn = { product: String(it.product ?? ""), color: String(it.color ?? ""), size: String(it.size ?? ""), sku: String(it.sku ?? "") };
      const k = aliasKey(String(p.orderId ?? ""), item);
      const picked = aliases.get(k) ?? matcher.sibling(item, aliases) ?? matcher.byModel(item, aliases) ?? matcher.item(item);
      return [{
        index, product: item.product, color: item.color, size: item.size,
        qty: mixed ? returned(it) : Number(it.qty) > 0 ? Number(it.qty) : 1,
        sub: picked && known.has(picked) ? picked : null, aliasKey: k,
      }];
    });
  }

  private itemKey(p: Record<string, unknown>, index: number): string | null {
    const items = (Array.isArray(p.items) ? p.items : []) as ItemIn[];
    const it = items[index];
    if (!it) return null;
    return aliasKey(String(p.orderId ?? ""), { product: String(it.product ?? ""), color: String(it.color ?? ""), size: String(it.size ?? ""), sku: String(it.sku ?? "") });
  }

  /** Các món (chỉ số) của kiện cùng khóa ghép mã với món `index` (đơn có 2+ dòng giống hệt nhau chọn mã một lần là cả hai). */
  sameKeyIndexes(parcelId: string, index: number): number[] {
    const p = this.parcel(parcelId);
    const k = this.itemKey(p, index);
    if (k === null) return [];
    return ((p.items as unknown[]) ?? []).map((_, i) => i).filter((i) => this.itemKey(p, i) === k);
  }

  /** Sau khi đổi chữ trên đơn: gắn lại mã đã chọn vào khóa MỚI của món để không mất khớp mã. */
  pinAlias(parcelId: string, index: number, sub: string): void {
    const k = this.itemKey(this.parcel(parcelId), index);
    if (k !== null) this.setAlias(k, sub);
  }

  /** Điện thoại hỏi sau khi quét: kiện này gồm mã gì, đã vào kho chưa. Gộp theo mã như máy tính. */
  returnOf(parcelId: string): Record<string, unknown> {
    const p = this.parcel(parcelId);
    const lines = this.returnLines(p);
    const booked = this.db.all<Row>("SELECT sub, qty, outcome FROM stock_returns WHERE parcel_id = ?", parcelId);
    const done = new Map(booked.map((r) => [String(r.sub), OUTCOMES[Number(r.outcome)]]));
    const shelves = new Map(this.db.table("stock_shelves").map((r) => [String(r.sub), String(r.code)]));
    const bySub = new Map<string, { qty: number; indexes: number[] }>();
    for (const l of lines) {
      if (!l.sub) continue;
      const c = bySub.get(l.sub) ?? { qty: 0, indexes: [] };
      bySub.set(l.sub, { qty: c.qty + l.qty, indexes: [...c.indexes, l.index] });
    }
    // đã xác nhận dưới mã khác (luật nhận mã / mã chọn tay đổi sau đó) mà đủ số cái: coi như xong, không cộng tồn lần hai
    const elsewhere = booked.filter((r) => !bySub.has(String(r.sub)));
    const open = [...bySub].filter(([sub]) => !done.has(sub));
    if (elsewhere.length > 0 && open.reduce((n, [, c]) => n + c.qty, 0) <= elsewhere.reduce((n, r) => n + Number(r.qty), 0))
      for (const [sub] of open) done.set(sub, OUTCOMES[Number(elsewhere[0]!.outcome)]);
    const baseline = Number(this.meta("stock_baseline"));
    const at = vnMillis(String(p.recvDate ?? ""));
    const ready = baseline > 0 && p.status === ReceiveStatus.received && !(at !== null && at + 60_000 < baseline);
    return {
      parcelId, ready,
      why: ready ? "" : baseline === 0 ? "Chưa có bảng mã trên cloud." : p.status !== ReceiveStatus.received ? "Kiện chưa nhận." : "Kiện nhận trước khi bắt đầu sổ kho.",
      damaged: String((p.extra as { defect?: unknown } | undefined)?.defect ?? "") !== "",
      lines: [...bySub].map(([sub, c]) => ({ sub, qty: c.qty, indexes: c.indexes, shelf: shelves.get(sub) ?? "", done: done.get(sub) ?? "" })),
      unknown: lines.filter((l) => !l.sub).map((l) => ({ index: l.index, product: l.product, color: l.color, size: l.size, qty: l.qty })),
    };
  }

  /**
   * Điện thoại lập danh sách "Chờ vào kệ" (27/12/2026): số cái đã xử lý của từng kiện; điện thoại tự so với các kiện đã nhận kể từ lúc bắt đầu sổ kho
   * (không quét bảng kiện trên cloud, chỉ đọc sổ hàng hoàn).
   */
  shelved(): Record<string, unknown> {
    return {
      baseline: Number(this.meta("stock_baseline")) || 0,
      parcels: this.db.all<Row>("SELECT parcel_id, SUM(qty) AS n FROM stock_returns GROUP BY parcel_id").map((r) => ({ id: r.parcel_id, qty: Number(r.n) })),
    };
  }

  /** Bảng mã để điện thoại chọn tay. */
  skus(): Record<string, unknown> {
    return { skus: this.db.all<Row>("SELECT sub, main, color, size, name FROM stock_skus ORDER BY sub") };
  }

  /** Cho máy tính: những món đã xử lý trên điện thoại (hoặc máy khác) và các mã đã chọn tay. */
  decisions(since: number, docsSince = 0): Record<string, unknown> {
    return {
      docs: this.docs(docsSince),
      returns: this.db.all<Row>("SELECT parcel_id, sub, qty, outcome, at FROM stock_returns WHERE at > ? ORDER BY at LIMIT 2000", since)
        .map((r) => ({ parcelId: r.parcel_id, sub: r.sub, qty: Number(r.qty), outcome: OUTCOMES[Number(r.outcome)], at: Number(r.at) })),
      aliases: this.db.table("stock_aliases").map((r) => ({ key: r.key, sub: r.sub })),
      shelves: this.db.table("stock_shelves").map((r) => ({ code: r.code, sub: r.sub })),
    };
  }

  private requireSku(sub: string): string {
    if (!this.db.first("SELECT 1 AS x FROM stock_skus WHERE sub = ?", sub)) refuse(`Không có mã ${sub} trong bảng mã.`);
    return sub;
  }

  // ---------------------------------------------------------------- phiếu
  /** Chạy một thao tác và ghi lại phiếu (ai làm, lúc nào) nếu nó có đổi sổ. */
  record(op: Record<string, unknown>, doc: string, who: string, now: number): Record<string, unknown> {
    const result = this.apply(op, doc, now);
    if (op.type === "postDoc") return result;
    const kind = op.type === "bagLocation" ? "bagloc" : this.db.first<Row>("SELECT kind FROM stock_moves WHERE doc = ? LIMIT 1", doc)?.kind;
    if (!kind) return result;
    const bag = op.type === "receiveBag" ? Number(result.bag) : op.type === "bagLocation" ? Number(op.bag) : 0;
    this.addDoc(doc, op.type === "returnUndo" ? "undo-return" : String(kind), now, optional(op.note), who, bag > 0 ? { bags: [{ no: bag, location: optional(op.location) }] } : {});
    return result;
  }

  private addDoc(id: string, kind: string, at: number, note: string, who: string, extra: unknown): void {
    this.db.run("INSERT OR IGNORE INTO stock_docs(id, kind, at, note, who, extra) VALUES (?, ?, ?, ?, ?, ?)", id, kind, at, note, who, JSON.stringify(extra));
  }

  /** Các phiếu sau số thứ tự đã biết, để máy tính ghi vào sổ của nó (nhận ra phiếu trùng theo id). */
  private docs(since: number): Record<string, unknown>[] {
    if (!this.meta("stock_docs_filled")) {   // việc làm trên điện thoại trước khi có sổ phiếu
      this.db.run("INSERT OR IGNORE INTO stock_docs(id, kind, at, note, who, extra) SELECT doc, MIN(kind), MIN(at), '', '', '{}' FROM stock_moves WHERE kind NOT IN ('sold','undo','return','repaired') GROUP BY doc ORDER BY MIN(id)");
      this.setMeta("stock_docs_filled", "1");
    }
    return this.db.all<Row>(`SELECT seq, id, kind, at, note, who, extra FROM stock_docs INDEXED BY stock_docs_other WHERE seq > ? AND kind NOT IN (${RETURN_KINDS}) ORDER BY seq LIMIT 200`, since).map((d) => ({
      seq: Number(d.seq), id: d.id, kind: d.kind, at: Number(d.at), note: d.note, who: d.who, extra: JSON.parse(String(d.extra)),
      moves: this.db.all<Row>("SELECT sub, good, damaged, place, ref FROM stock_moves WHERE doc = ? ORDER BY id", d.id as string)
        .map((m) => ({ sub: m.sub, good: Number(m.good), damaged: Number(m.damaged), place: m.place, ref: m.ref })),
    }));
  }

  /** Nhận một phiếu của máy tính. Cùng số phiếu chỉ ghi một lần; dòng nào sai thì từ chối cả phiếu. */
  private postDoc(op: Record<string, unknown>): Record<string, unknown> {
    const id = text(op.docId, "docId", 80), kind = text(op.kind, "kind", 20);
    if (!POSTED.includes(kind)) refuse("Loại phiếu không hợp lệ.");
    if (this.db.first("SELECT 1 AS x FROM stock_docs WHERE id = ?", id)) return { already: true };
    if (kind === "sold" && this.db.first("SELECT 1 AS x FROM stock_moves WHERE kind = 'sold' AND doc LIKE 'sale:%' LIMIT 1")) refuse("Đơn bán đã được trừ trên cloud, máy tính không trừ thêm.");
    const at = typeof op.at === "number" && op.at > 0 ? Math.floor(op.at) : refuse("Phiếu thiếu giờ.");
    const whole = (v: unknown): number => (typeof v === "number" && Number.isInteger(v) && Math.abs(v) <= 1_000_000 ? v : refuse("Phiếu có số lượng sai."));
    for (const m of list(op.moves, "moves", 20000)) {
      const place = typeof m.place === "string" && /^(|K|B[1-9]\d{0,6})$/.test(m.place) ? m.place : refuse("Phiếu có vị trí sai.");
      this.move(id, kind, text(m.sub, "sub"), whole(m.good), whole(m.damaged), place, optional(m.ref), at);
    }
    const extra = (typeof op.extra === "object" && op.extra !== null ? op.extra : {}) as { bags?: unknown; removed?: unknown };
    for (const b of list(extra.bags ?? [], "bags", 500))
      this.db.run("INSERT INTO stock_bags(no, location, at) VALUES (?, ?, ?) ON CONFLICT(no) DO UPDATE SET location = excluded.location", count(b.no, "bag"), optional(b.location), at);
    for (const code of Array.isArray(extra.removed) ? extra.removed : []) {
      this.db.run("DELETE FROM stock_shelves WHERE code = ?", text(code, "code", 20));
      this.setMeta("stock_last_shelf", String(Math.max(Number(this.meta("stock_last_shelf") || 0), Number(String(code).slice(2)) || 0)));
    }
    if (kind === "sold") this.setMeta("stock_sales_by_pc", "1");
    this.addDoc(id, kind, at, optional(op.note), optional(op.who), extra);
    return {};
  }

  private move(doc: string, kind: string, sub: string, good: number, damaged: number, place: string, ref: string, now: number): void {
    this.db.run("INSERT INTO stock_moves(doc, kind, sub, good, damaged, place, ref, at) VALUES (?, ?, ?, ?, ?, ?, ?, ?)", doc, kind, sub, good, damaged, place, ref, now);
  }

  /** Khóa trong stock_moves: mã phụ, hoặc "v:<phân loại>" khi đơn bán chưa nhận ra mã (ghép xong thì tự cộng vào mã). */
  private keys(sub: string): string[] {
    return [sub, ...this.db.all<Row>("SELECT variant_id FROM stock_map WHERE sub = ?", sub).map((r) => "v:" + String(r.variant_id))];
  }

  private places(sub: string): Map<string, number> {
    const keys = this.keys(sub);
    const rows = this.db.all<Row>(`SELECT place, SUM(good) AS n FROM stock_moves WHERE sub IN (SELECT value FROM json_each(?)) GROUP BY place`, JSON.stringify(keys));
    return new Map(rows.map((r) => [String(r.place), Number(r.n)]));
  }

  private bagPlaces(places: Map<string, number>): string[] {
    return [...places.keys()].filter((p) => p.startsWith("B") && (places.get(p) ?? 0) > 0).sort((a, b) => Number(a.slice(1)) - Number(b.slice(1)));
  }

  /** Trừ lần lượt từng chỗ; thiếu thì ghi âm vào phần chưa xếp. */
  private draw(doc: string, kind: string, sub: string, qty: number, order: string[], ref: string, now: number): void {
    const places = this.places(sub);
    for (const place of [...order, ...this.bagPlaces(places)]) {
      const take = Math.min(qty, Math.max(0, places.get(place) ?? 0));
      if (take === 0) continue;
      this.move(doc, kind, sub, -take, 0, place, ref, now);
      if ((qty -= take) === 0) return;
    }
    if (qty > 0) this.move(doc, kind, sub, -qty, 0, LOOSE, ref, now);
  }

  // ---------------------------------------------------------------- đơn bán
  /** Nạp dòng đơn bán. Gửi lại cùng dữ liệu không trừ hai lần; đơn đã rời kho trước mốc sổ không bị trừ. */
  sales(body: Record<string, unknown>, now: number): { deducted: number; unknownStatus: string[] } {
    const baseline = Number(this.meta("stock_baseline"));
    if (!baseline) refuse("Chưa có bảng mã trên cloud, chưa trừ được.");
    if (this.meta("stock_sales_by_pc")) refuse("Đơn bán đang do máy tính trừ, cloud không trừ thêm.");
    const lines = new Map<string, { order: string; variant: string; qty: number; status: string; createdAt: number | null }>();
    for (const l of list(body.lines, "lines", 30000)) {
      const order = text(l.orderId, "orderId"), variant = text(l.variantId, "variantId"), qty = count(l.qty, "qty");
      const k = order + "\n" + variant;
      const createdAt = typeof l.createdAt === "number" ? l.createdAt : null;
      lines.set(k, { order, variant, qty: (lines.get(k)?.qty ?? 0) + qty, status: optional(l.status), createdAt });
    }
    const seen = new Map(this.db.all<Row>("SELECT order_id, variant_id, qty, status, booked FROM stock_sales WHERE order_id IN (SELECT value FROM json_each(?))", JSON.stringify([...new Set([...lines.values()].map((l) => l.order))])).map((r) => [r.order_id + "\n" + r.variant_id, r]));
    const map = this.mapping();
    const unknown = new Set<string>();
    let deducted = 0;
    for (const [k, l] of lines) {
      const now_ = stage(l.status);
      if (now_ === "unknown") unknown.add(l.status);
      const before = seen.get(k);
      let booked = Number(before?.booked ?? 0); // 0 = chưa rời kho, 1 = rời trước khi có sổ, 2 = đã trừ
      if (now_ === "left" && booked === 0) {
        const old = !before && (l.createdAt === null || l.createdAt < baseline);
        if (old) continue; // đơn cũ: không lưu gì, lần sau vẫn không trừ
        booked = 2;
        this.draw("sale:" + l.order, "sold", map.get(l.variant) ?? "v:" + l.variant, l.qty, [SHELF, LOOSE], l.order, now);
        deducted += l.qty;
      }
      const qty = before && Number(before.booked) === 2 ? Number(before.qty) : l.qty;
      if (before && before.status === l.status && Number(before.booked) === booked && Number(before.qty) === qty) continue;
      this.db.run("INSERT OR REPLACE INTO stock_sales(order_id, variant_id, qty, status, booked) VALUES (?, ?, ?, ?, ?)", l.order, l.variant, qty, l.status, booked);
    }
    return { deducted, unknownStatus: [...unknown].sort() };
  }

  // ---------------------------------------------------------------- thao tác trên điện thoại / máy tính
  private shelfOf(sub: string): string {
    const found = this.db.first<Row>("SELECT code FROM stock_shelves WHERE sub = ?", sub);
    if (found) return String(found.code);
    const top = Number(this.db.first<Row>("SELECT MAX(CAST(SUBSTR(code, 3) AS INTEGER)) AS n FROM stock_shelves")?.n ?? 0);
    const next = Math.max(top, Number(this.meta("stock_last_shelf") || 0)) + 1;
    const code = "K-" + String(next).padStart(2, "0");
    this.db.run("INSERT INTO stock_shelves(code, sub) VALUES (?, ?)", code, sub);
    this.setMeta("stock_last_shelf", String(next));
    return code;
  }

  private bag(no: number): number {
    if (!this.db.first("SELECT 1 AS x FROM stock_bags WHERE no = ?", no)) refuse(`Không có bao ${no}.`);
    return no;
  }

  /** Một thao tác; người gọi bọc trong giao dịch và lo chuyện opId trùng. */
  apply(op: Record<string, unknown>, doc: string, now: number): Record<string, unknown> {
    switch (op.type) {
      case "postDoc": return this.postDoc(op);
      case "receiveBag": {
        const lines = list(op.lines, "lines", 200).map((l) => ({ sub: this.requireSku(text(l.sub, "sub")), qty: count(l.qty, "qty") }));
        if (lines.length === 0) refuse("Bao chưa có hàng.");
        const no = Number(this.db.first<Row>("SELECT MAX(no) AS n FROM stock_bags")?.n ?? 0) + 1;
        this.db.run("INSERT INTO stock_bags(no, location, at) VALUES (?, ?, ?)", no, optional(op.location), now);
        for (const l of lines) this.move(doc, "receive", l.sub, l.qty, 0, "B" + no, "", now);
        return { bag: no };
      }
      case "bagLocation": {
        this.db.run("UPDATE stock_bags SET location = ? WHERE no = ?", optional(op.location), this.bag(count(op.bag, "bag")));
        return {};
      }
      case "bagToShelf": {
        const no = this.bag(count(op.bag, "bag")), sub = this.requireSku(text(op.sub, "sub")), qty = count(op.qty, "qty");
        const have = this.places(sub).get("B" + no) ?? 0;
        if (qty > have) refuse(`Bao ${no} chỉ còn ${have} cái ${sub}.`);
        this.move(doc, "shelve", sub, -qty, 0, "B" + no, "", now);
        this.move(doc, "shelve", sub, qty, 0, SHELF, "", now);
        return { shelf: this.shelfOf(sub) };
      }
      case "addShelf":
        return { shelf: this.shelfOf(this.requireSku(text(op.sub, "sub"))) };
      case "shelfAdd": {
        const sub = this.requireSku(text(op.sub, "sub"));
        this.move(doc, "in", sub, count(op.qty, "qty"), 0, SHELF, "", now);
        return { shelf: this.shelfOf(sub) };
      }
      case "shelfRemove": { // xuất KHÔNG theo đơn (làm mẫu, tặng): đơn bán đã tự trừ
        const sub = this.requireSku(text(op.sub, "sub")), qty = count(op.qty, "qty");
        const have = this.places(sub).get(SHELF) ?? 0;
        if (qty > have) refuse(`Trên kệ chỉ còn ${have} cái.`);
        this.move(doc, "out", sub, -qty, 0, SHELF, optional(op.note), now);
        return {};
      }
      case "shelfCount": {
        const sub = this.requireSku(text(op.sub, "sub")), counted = count(op.qty, "qty", 0);
        const have = this.places(sub).get(SHELF) ?? 0;
        this.move(doc, "count", sub, counted - have, 0, SHELF, `đếm ${counted}, sổ ${have}`, now);
        return { shelf: this.shelfOf(sub), difference: counted - have };
      }
      case "returnIn": { // hàng hoàn đã xem: mỗi mã của một kiện chỉ ghi một lần, số lượng lấy từ chính kiện đó
        const parcel = text(op.parcelId, "parcelId"), sub = this.requireSku(text(op.sub, "sub"));
        const outcome = OUTCOMES.indexOf((op.outcome ?? "clean") as typeof OUTCOMES[number]);
        if (outcome < 0) refuse("Tình trạng hàng không hợp lệ.");
        if (this.db.first("SELECT 1 AS x FROM stock_returns WHERE parcel_id = ? AND sub = ?", parcel, sub)) return { already: true };
        // máy tính đã tự ghi phía mình thì gửi kèm số lượng; điện thoại thì cloud tính từ kiện
        let qty: number;
        if (op.qty !== undefined) qty = count(op.qty, "qty");
        else {
          const view = this.returnOf(parcel) as { ready: boolean; why: string; lines: { sub: string; qty: number; done: string }[] };
          if (!view.ready) refuse(view.why);
          if (view.lines.find((l) => l.sub === sub)?.done) return { already: true };
          qty = view.lines.find((l) => l.sub === sub)?.qty ?? refuse(`Kiện này không có mã ${sub}.`);
        }
        this.db.run("INSERT INTO stock_returns(parcel_id, sub, qty, outcome, at) VALUES (?, ?, ?, ?, ?)", parcel, sub, qty, outcome, now);
        if (outcome === 0) this.move(doc, "return", sub, qty, 0, SHELF, parcel, now);
        else if (outcome === 1) this.move(doc, "return", sub, 0, qty, LOOSE, parcel, now);
        return outcome === 0 ? { shelf: this.shelfOf(sub) } : {};
      }
      case "returnRepair": { // hàng bẩn đã xử lý xong: vào kệ
        const parcel = text(op.parcelId, "parcelId"), sub = this.requireSku(text(op.sub, "sub"));
        const row = this.db.first<Row>("SELECT qty, outcome FROM stock_returns WHERE parcel_id = ? AND sub = ?", parcel, sub);
        if (!row || Number(row.outcome) !== 1) return { already: true };
        this.db.run("UPDATE stock_returns SET outcome = 0, at = ? WHERE parcel_id = ? AND sub = ?", now, parcel, sub);
        this.move(doc, "repaired", sub, 0, -Number(row.qty), LOOSE, parcel, now);
        this.move(doc, "repaired", sub, Number(row.qty), 0, SHELF, parcel, now);
        return { shelf: this.shelfOf(sub) };
      }
      case "returnUndo": { // máy tính bấm hoàn tác: ghi phiếu ngược, phiếu gốc giữ nguyên
        const parcel = text(op.parcelId, "parcelId"), sub = text(op.sub, "sub");
        const row = this.db.first<Row>("SELECT qty, outcome FROM stock_returns WHERE parcel_id = ? AND sub = ?", parcel, sub);
        if (!row) return { already: true };
        const qty = Number(row.qty), outcome = Number(row.outcome);
        this.db.run("DELETE FROM stock_returns WHERE parcel_id = ? AND sub = ?", parcel, sub);
        if (outcome === 0) this.move(doc, "undo", sub, -qty, 0, SHELF, parcel, now);
        else if (outcome === 1) this.move(doc, "undo", sub, 0, -qty, LOOSE, parcel, now);
        return {};
      }
      case "setAlias": { // chọn mã cho món không nhận ra; đơn sau ghi giống vậy tự nhận
        const sub = this.requireSku(text(op.sub, "sub")), index = count(op.index, "index", 0);
        const p = this.parcel(text(op.parcelId, "parcelId"));
        const line = this.returnLines(p).find((l) => l.index === index);
        if (!line) refuse("Kiện không có món này.");
        this.setAlias(line!.aliasKey, sub);
        // gắn cho CẢ MẪU (26/12/2026): mọi màu / size của tên đăng bán này tự nhận khi khớp đúng một mã. Món không ghi màu lẫn size thì bỏ qua phần này.
        if (op.model === true && (line!.color.trim() || line!.size.trim())) this.setAlias(modelKey({ product: line!.product, color: "", size: "" }), sub);
        return {};
      }
      default:
        return refuse("Không biết thao tác này.");
    }
  }

  // ---------------------------------------------------------------- xem tồn
  snapshot(): Record<string, unknown> {
    const map = this.mapping();
    const skuOf = (k: string) => (k.startsWith("v:") ? map.get(k.slice(2)) : k);
    const stock = new Map<string, { shelf: number; loose: number; damaged: number; toPick: number; bags: Map<number, number> }>();
    const cell = (sub: string) => {
      let c = stock.get(sub);
      if (!c) stock.set(sub, (c = { shelf: 0, loose: 0, damaged: 0, toPick: 0, bags: new Map() }));
      return c;
    };
    for (const r of this.db.all<Row>("SELECT sub, place, SUM(good) AS good, SUM(damaged) AS damaged FROM stock_moves GROUP BY sub, place")) {
      const sub = skuOf(String(r.sub));
      if (!sub) continue;
      const c = cell(sub), place = String(r.place), good = Number(r.good);
      c.damaged += Number(r.damaged);
      if (place === SHELF) c.shelf += good;
      else if (place === LOOSE) c.loose += good;
      else c.bags.set(Number(place.slice(1)), (c.bags.get(Number(place.slice(1))) ?? 0) + good);
    }
    for (const r of this.db.all<Row>("SELECT variant_id, qty, status FROM stock_sales WHERE booked = 0")) {
      const sub = map.get(String(r.variant_id));
      if (sub && needsPicking(String(r.status))) cell(sub).toPick += Number(r.qty);
    }
    const shelves = new Map(this.db.table("stock_shelves").map((r) => [String(r.sub), String(r.code)]));
    const bags = this.db.all<Row>("SELECT no, location, at FROM stock_bags ORDER BY no").map((b) => ({
      no: Number(b.no), location: String(b.location), at: Number(b.at),
      lines: [...stock].flatMap(([sub, c]) => ((c.bags.get(Number(b.no)) ?? 0) > 0 ? [{ sub, qty: c.bags.get(Number(b.no)) }] : [])),
    }));
    // lần đếm gần nhất của từng mã (phiếu đếm đã hoàn tác thì không tính)
    const counted = new Map(this.db.all<Row>("SELECT sub, MAX(at) AS at FROM stock_moves WHERE kind IN ('count','shelfcount') AND doc NOT IN (SELECT ref FROM stock_moves WHERE kind = 'undo') GROUP BY sub").map((r) => [String(r.sub), Number(r.at)]));
    const skus = this.db.all<Row>("SELECT sub, main, color, size, name FROM stock_skus ORDER BY sub").map((s) => {
      const c = stock.get(String(s.sub));
      return {
        sub: s.sub, main: s.main, color: s.color, size: s.size, name: s.name, shelfCode: shelves.get(String(s.sub)) ?? "",
        shelf: c?.shelf ?? 0, loose: c?.loose ?? 0, bagged: c ? [...c.bags.values()].reduce((a, b) => a + b, 0) : 0,
        damaged: c?.damaged ?? 0, toPick: c?.toPick ?? 0, countedAt: counted.get(String(s.sub)) ?? 0,
      };
    });
    return { baseline: Number(this.meta("stock_baseline")), skus, bags };
  }
}
