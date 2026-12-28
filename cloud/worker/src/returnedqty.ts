/** Đơn hoàn một phần: đối chiếu các món khách trả với các dòng sản phẩm của kiện. Không chắc dù một món thì trả null, KHÔNG đoán. */
import QLHH from "../../sheet-script/qlhh-core.js";
import type { TiktokRequest } from "./salework";

interface Line { product: string; color: string; size: string; qty: number }
const norm = (s: string): string => QLHH.removeTones((s ?? "").replace(/\s*[-–—]?\s*(cotton\s+)?premium(\s+cao\s+c[aấ]p)?\s*/giu, " ")).toLowerCase().replace(/[^a-z0-9]+/g, " ").trim();
const units = (l: Line): number => (l.qty > 0 ? l.qty : 1);

/** Yêu cầu khách đã hủy / bị từ chối thì không tính. */
export const isLiveRequest = (r: TiktokRequest): boolean => !/\bhuy\b|cancel|tu choi yeu cau|request_reject/.test(QLHH.removeTones(r.status).toLowerCase());

export function returnedQty(lines: readonly Line[], requests: readonly TiktokRequest[]): number[] | null {
  const wanted = requests.filter(isLiveRequest).flatMap((r) => r.items);
  if (wanted.length === 0) return null;
  const out = lines.map(() => 0);
  for (const w of wanted) {
    const p = QLHH.parseProductAndVariation(w.name, w.model, "");
    const name = norm(p.product), color = norm(p.color), size = norm(p.size);
    if (w.qty <= 0) return null;
    const hits = lines.map((l, i) => ({ l, i })).filter(({ l }) => norm(l.color) === color && norm(l.size) === size);
    const named = hits.filter(({ l }) => { const n = norm(l.product); return !!n && !!name && (n === name || n.startsWith(name) || name.startsWith(n)); });
    if (named.length !== 1) return null;
    const { l, i } = named[0]!;
    out[i] = out[i]! + w.qty;
    if (out[i]! > units(l)) return null;
  }
  return out;
}
