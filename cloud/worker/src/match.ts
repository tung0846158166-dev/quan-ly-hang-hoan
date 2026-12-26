// Nhận mã phụ cho món hàng hoàn: CHÉP ĐÚNG SkuMatch.cs của máy tính (Core/Stock). Không chắc thì không nhận, không đoán.
// Đổi luật ở C# thì đổi ở đây và sinh lại cloud/golden/match-vectors.json (QLHH_REGEN_GOLDEN=1); test hai bên so cùng tệp đó.

export interface SkuCode { main: string; sub: string; color: string; size: string; name: string }
export interface ItemIn { product: string; color: string; size: string; sku?: string }

/** = LegacyText.Key: bỏ dấu, đ->d, chữ thường, chỉ giữ a-z0-9. */
export const key = (s: string | undefined | null): string =>
  (s ?? "").normalize("NFD").replace(/[̀-ͯ]/g, "").replace(/[đĐ]/g, "d").toLowerCase().replace(/[^a-z0-9]/g, "");

const words = (s: string) => s.split(/\s+/).filter((w) => w.length > 0);
// TikTok: "CFV [ Lavi Studio x ... ] Áo Polo ..." — mã khuyến mãi viết hoa dính ngay trước dấu [ ở đầu tên không phải tên sản phẩm (= ProductNames.Tidy)
const TAG_BEFORE_BRACKET = /^[A-Z0-9]{2,6}\s+(?=\[)/;
const tidy = (name: string) => words(name.normalize("NFKC").trimStart().replace(TAG_BEFORE_BRACKET, "").replace(/\[[^\]]*\]/g, " ")).join(" ");
const typeKey = (name: string) => words(tidy(name)).slice(0, 2).map(key).join("");

const PREMIUM = /\s*[-–—]?\s*(cotton\s+)?premium(\s+cao\s+c[aấ]p)?\s*/giu;
const stripPremium = (s: string) => words((s ?? "").replace(PREMIUM, " ")).join(" ");
const isPremium = (i: ItemIn) => [i.product, i.color, i.size].some((s) => (s ?? "").toLowerCase().includes("premium"));

const SIZES = ["xxs", "xs", "s", "m", "l", "xl", "xxl", "2xl", "xxxl", "3xl", "4xl", "5xl"];
const isSize = (part: string) => SIZES.includes(key(part)) || key(part).startsWith("duoi");
const startsWithMain = (c: SkuCode) => c.sub.toLowerCase().startsWith(c.main.toLowerCase());
const isRegular = (c: SkuCode) => key(c.sub).includes("thuong");

/** Màu và size của một mã phụ; cột trống hoặc lỗi thì đọc từ chính mã. */
export function attributes(code: SkuCode): { color: string; size: string } {
  const color = code.color.toLowerCase().startsWith("sắc:") ? code.color.slice(4).trim() : code.color;
  const rest = startsWithMain(code) ? code.sub.slice(code.main.length) : code.sub;
  const parts = rest.split("_").map((p) => p.trim()).filter((p) => p.length > 0);
  let at = parts.findIndex(isSize);
  if (at < 0 && parts.length > 1) at = parts.length - 1;
  const size = code.size.length > 0 ? code.size : at < 0 ? "" : parts[at]!;
  if (at >= 0) parts.splice(at, 1);
  return { color: color.length > 0 ? color : parts.join(" "), size };
}

/** "Nâu Koda" -> ["Nâu", "koda"]. Màu một chữ thì không tách. */
function splitModel(color: string): [string, string] | null {
  const at = color.lastIndexOf(" ");
  return at <= 0 ? null : [color.slice(0, at), key(color.slice(at + 1))];
}

const colorWithout = (color: string, main: string) => {
  const s = splitModel(color);
  return s && s[1] === key(main) ? s[0] : color;
};

function findExact(codes: SkuCode[], c: string, size: string): SkuCode[] {
  const s = key(size);
  const wanted = [c + s, s + c, c + "thuong" + s, s + c + "thuong"];
  return codes.filter((x) => startsWithMain(x) && wanted.includes(key(x.sub.slice(x.main.length))));
}

function orders(words: string[]): string[][] {
  if (words.length === 1) return [words];
  return words.flatMap((w, i) => orders(words.filter((_, j) => j !== i)).map((rest) => [w, ...rest]));
}

const DARK_GREY = ["tieudam", "xamtieudam", "xtieudam"];

function find(codes: SkuCode[], rawColor: string, size: string): SkuCode[] {
  const color = rawColor.replace(/\([^)]*\)/g, " ").trim();   // "Xanh Than (Lông Cáo)"
  let hits = findExact(codes, key(color), size);
  if (hits.length === 0 && DARK_GREY.includes(key(color)))   // Xám Tiêu Đậm = X.Tiêu Đậm = Tiêu Đậm
    hits = [...new Map(DARK_GREY.flatMap((c) => findExact(codes, c, size)).map((x) => [x.sub, x])).values()];
  if (hits.length > 0) return hits;
  // sàn ghi "Nâu Kem", Salework ghi "KemNâu": chỉ khi đúng một mã khớp với thứ tự chữ đảo
  const words = color.split(/[ \-,]+/).map(key).filter((w) => w.length > 0);
  if (words.length < 2 || words.length > 3) return hits;
  const seen = new Set<string>();
  for (const form of new Set(orders(words).map((o) => o.join("")))) {
    for (const x of findExact(codes, form, size)) if (!seen.has(x.sub)) { seen.add(x.sub); hits.push(x); }
  }
  return hits;
}

function group<T>(items: T[], by: (t: T) => string): Map<string, T[]> {
  const m = new Map<string, T[]>();
  for (const it of items) {
    const k = by(it);
    const list = m.get(k);
    if (list) list.push(it); else m.set(k, [it]);
  }
  return m;
}

const AFTER_SLASH = /\/\s*([^\s\/,\-–—]+)/;
const SHADE = new Set(["dam", "nhat", "sang", "toi"]);
const GENERIC = new Set(["logo", "tron", "len", "ao", "quan", "unisex", "local"]);
function token(name: string): string {
  const t = tidy(name), m = AFTER_SLASH.exec(t);
  const k = key(m ? m[1]! : t.includes(" ") ? "" : t);
  return GENERIC.has(k) ? "" : k;
}

const tail = (tidied: string) => { const at = tidied.indexOf("/"); return at < 0 ? "" : tidied.slice(at + 1); };
const head = (s: string, n: number) => words(s).slice(0, n).map(key).join("");

/** = SkuMatch.Loosely: tên sàn / Sheet cắt bớt, chỉ nhận khi đúng MỘT mẫu hợp. */
function loosely(name: string, products: SkuCode[]): string | null {
  const t = tidy(name), k = key(t), tagged = name.includes("[");   // "[Logo Kim Loại] ..." cụt đuôi: nhãn có thể là mẫu khác, không suy
  const only = (fits: (n: string) => boolean): string | null => {
    const mains = new Set(products.filter((p) => fits(tidy(p.name))).map((p) => p.main));
    return mains.size === 1 ? [...mains][0]! : null;
  };
  if (k.length >= 15) {
    const same = only((n) => { const c = key(n); return c.length >= 15 && ((!tagged && c.startsWith(k)) || k.startsWith(c)); });
    if (same !== null) return same;
  }
  if (!t.includes("/")) return k.length >= 8 && t.includes(" ") ? only((n) => key(tail(n)).startsWith(k)) : null;
  if (token(name).length > 0) return null;
  const kind = head(t, 3), label = head(tail(t), 2);
  return label.length === 0 ? null : only((n) => head(tail(n), 2) === label && head(n, 3) === kind);
}

export class Matcher {
  private readonly products: SkuCode[];
  private readonly byMain: Map<string, SkuCode[]>;
  private readonly bySub: Map<string, string | null>;
  private readonly mains: Map<string, SkuCode | null>;
  private readonly byName: Map<string, string[]>;
  private readonly byToken: Map<string, SkuCode[]>;

  constructor(private readonly catalog: SkuCode[]) {
    this.byMain = group(catalog, (c) => c.main);
    this.bySub = new Map([...group(catalog, (c) => key(c.sub))].map(([k, g]) => [k, g.length === 1 ? g[0]!.sub : null]));
    const products = this.products = [...this.byMain.values()].map((g) => g[0]!);
    this.mains = new Map([...group(products, (p) => key(p.main))].map(([k, g]) => [k, g.length === 1 ? g[0]! : null]));
    this.byName = new Map([...group(products, (p) => key(tidy(p.name)))].map(([k, g]) => [k, [...new Set(g.map((p) => p.main))]]));
    this.byToken = new Map();
    for (const p of products)
      for (const k of new Set([key(p.main), token(p.name)].filter((x) => x.length > 0))) {
        const list = this.byToken.get(k);
        if (list) list.push(p); else this.byToken.set(k, [p]);
      }
  }

  private model(name: string): string | null {
    let hits = this.byName.get(key(tidy(name))) ?? [];
    const t = token(name);
    if (hits.length !== 1 && t.length > 0) {
      let candidates = this.byToken.get(t) ?? [];
      if (name.includes(" ")) candidates = candidates.filter((p) => typeKey(p.name) === typeKey(name));
      hits = [...new Set(candidates.map((p) => p.main))];
    }
    return hits.length === 1 ? hits[0]! : loosely(name, this.products);
  }

  /** Mã phụ của một món trên đơn, hoặc null nếu không chắc. */
  item(item: ItemIn): string | null {
    const direct = this.itemDirect(item);
    if (direct !== null) return direct;
    // tên dính cả màu + size ("stripes xám đậm L", cột Màu/Size trống): tách ra rồi nhận như bình thường
    for (const d of this.derived(item)) {
      const r = this.itemDirect(d);
      if (r !== null) return r;
    }
    // màu có chữ chỉ độ đậm nhạt mà bảng mã không có mã riêng ("Xám Đậm" -> "Xám")
    const cw = words(stripPremium(item.color));
    if (key(cw.join("")).includes("tieu")) return null;   // Tiêu Đậm và Xám Tiêu là hai mã khác nhau: không bỏ chữ "Đậm"
    const lessShade = cw.filter((x) => !SHADE.has(key(x)));
    if (lessShade.length > 0 && lessShade.length < cw.length) {
      const tag = isPremium(item) ? " Premium" : "";
      return this.itemDirect({ ...item, color: lessShade.join(" ") + tag });
    }
    return null;
  }

  /** Tên dính màu + size ở đuôi (cột Màu và Size trống): "... / STRIPES Nam Nữ Unisex Xám Đậm L". Thử đuôi 3, 2, 1 chữ làm màu rồi không màu; mỗi lần thử cả bản bỏ chữ sắc độ (đậm/nhạt/sáng/tối). Mã mẫu do bảng mã quyết định, không đoán. */
  private derived(item: ItemIn): ItemIn[] {
    if (stripPremium(item.color).length > 0 || stripPremium(item.size).length > 0) return [];
    const w = words(tidy(stripPremium(item.product)));
    if (w.length < 3 || !isSize(w[w.length - 1]!)) return [];
    const size = w[w.length - 1]!;
    const tag = isPremium(item) ? " Premium" : "";
    const ks: number[] = [];
    for (let k = w.length - 4; k <= w.length - 2; k++) if (k >= 1) ks.push(k);
    ks.push(w.length - 1);
    const out: ItemIn[] = [];
    for (const k of ks) {
      const colorWords = w.slice(k, -1);
      const lessShade = colorWords.filter((x) => !SHADE.has(key(x)));
      const forms = [colorWords];
      if (lessShade.length > 0 && lessShade.length < colorWords.length) forms.push(lessShade);
      for (const c of forms) out.push({ product: w.slice(0, k).join(" "), color: c.join(" ") + tag, size, sku: item.sku });
    }
    return out;
  }

  private itemDirect(item: ItemIn): string | null {
    const bySku = this.bySub.get(key(item.sku));
    if (bySku) return bySku;
    const asWritten = tidy(stripPremium(item.product));
    const own = this.mains.get(key(asWritten)) ?? null;
    const marked = asWritten.includes(" ") && item.product.includes("[") ? "[] " + asWritten : asWritten; // giữ dấu vết nhãn [..] cho loosely
    const product = own ? own.name : marked; // đơn chỉ ghi đúng mã chính: dùng tên đầy đủ trong bảng mã
    const color = stripPremium(item.color), size = stripPremium(item.size), premium = isPremium(item);
    const main = own ? own.main : this.model(product);

    let hits: SkuCode[] = [];
    if (main !== null) {
      const codes = this.byMain.get(main) ?? [];
      hits = find(codes, color, size);
      if (hits.length === 0) hits = find(codes, colorWithout(color, main), size);
      if (hits.length === 0 && size.length > 0 && codes.every((c) => attributes(c).color.length === 0))
        hits = codes.filter((c) => key(attributes(c).size) === key(size));
    }
    if (hits.length === 0) {
      const split = splitModel(color);
      const other = split ? this.mains.get(split[1]) : null;
      if (split && other && typeKey(other.name) === typeKey(product)) {
        const codes = this.byMain.get(other.main)!;
        hits = find(codes, split[0], size);
        if (hits.length === 0) hits = find(codes, color, size);
      }
    }
    if (hits.length > 1 && hits.some(isRegular) && !hits.every(isRegular)) hits = hits.filter((c) => (premium ? !isRegular(c) : isRegular(c)));
    return hits.length === 1 ? hits[0]!.sub : null;
  }

  /** Mã phụ theo MẪU đã chọn (= SkuMatch.ByModel): chỉ khi đơn có màu hoặc size và đúng MỘT mã của mẫu khớp. */
  byModel(item: ItemIn, aliases: Map<string, string>): string | null {
    const color = stripPremium(item.color), size = stripPremium(item.size);
    if (color.length === 0 && size.length === 0) return null;
    const chosen = aliases.get(modelKey(item));
    const picked = chosen === undefined ? undefined : this.catalog.find((c) => c.sub === chosen);
    if (!picked) return null;
    const codes = this.byMain.get(picked.main) ?? [];
    let hits = find(codes, color, size);
    if (hits.length === 0) hits = find(codes, colorWithout(color, picked.main), size);
    if (hits.length > 1 && hits.some(isRegular) && !hits.every(isRegular)) hits = hits.filter((c) => (isPremium(item) ? !isRegular(c) : isRegular(c)));
    return hits.length === 1 ? hits[0]!.sub : null;
  }

  /** Đã chọn mã cho một size thì size khác cùng tên + màu dùng chung mẫu và màu đã chọn. */
  sibling(item: ItemIn, aliases: Map<string, string>): string | null {
    const want = itemKey(item).split("|");
    if (!want[1] || !want[2]) return null;
    const found = new Set<string>();
    for (const [k, sub] of aliases) {
      const parts = k.split("|");
      if (parts.length !== 4 || parts[0] !== want[0] || parts[1] !== want[1] || parts[3] !== want[3]) continue;
      const picked = this.catalog.find((c) => c.sub === sub);
      if (!picked) continue;
      const color = key(attributes(picked).color);
      const same = this.catalog.filter((c) => c.main === picked.main && isRegular(c) === isRegular(picked)
        && key(attributes(c).color) === color && key(attributes(c).size) === want[2]);
      if (same.length !== 1) return null;
      found.add(same[0]!.sub);
    }
    return found.size === 1 ? [...found][0]! : null;
  }
}

/** Khóa nhớ "tên đăng bán này là mẫu của mã đã chọn" (= SkuMatch.ModelKey). Dạng "model|tên": không lẫn với khóa món (4 phần). */
export const modelKey = (i: ItemIn): string => "model|" + key(tidy(stripPremium(i.product)));

/** Khóa của một món trên đơn (tên + màu + size + Premium). */
export const itemKey = (i: ItemIn): string =>
  [key(tidy(stripPremium(i.product))), key(stripPremium(i.color)), key(stripPremium(i.size)), isPremium(i) ? "p" : ""].join("|");

/** Khóa để nhớ mã đã chọn. Đơn không ghi màu lẫn size thì chỉ áp cho riêng đơn đó. */
export const aliasKey = (orderId: string, i: ItemIn): string =>
  !stripPremium(i.color) && !stripPremium(i.size) && !(i.sku ?? "").trim() ? orderId + "|" + itemKey(i) : itemKey(i);
