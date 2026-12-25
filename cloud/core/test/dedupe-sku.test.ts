import { describe, expect, it } from "vitest";
import { dedupeItems } from "../src/merge";

const it0 = (over: Record<string, unknown>) => ({ product: "Áo thử", color: "Xanh Than", size: "M", qty: 1, returnedQty: 0, ...over }) as any;
describe("dòng có SKU + dòng không SKU cùng tên/màu/size là một (30/11/2026)", () => {
  it("gộp thành 1 dòng, giữ SKU", () => {
    const r = dedupeItems([it0({ skuId: "111" }), it0({})]);
    expect(r).toHaveLength(1);
    expect(r[0].skuId).toBe("111");
    expect(r[0].qty).toBe(1);
  });
  it("khác size thì giữ 2 dòng", () => expect(dedupeItems([it0({ skuId: "111" }), it0({ size: "L" })])).toHaveLength(2));
  it("hai SKU khác nhau thì giữ 2 dòng", () => expect(dedupeItems([it0({ skuId: "111" }), it0({ skuId: "222" })])).toHaveLength(2));
});

describe("chữ Premium nằm ở tên / màu / size tùy nguồn (22/12/2026)", () => {
  it("cùng một món Premium ghi hai kiểu thì gộp thành 1 dòng, giữ số hoàn", () => {
    const r = dedupeItems([
      it0({ product: "CRUZ", color: "Xanh Than Kem", size: "M - Premium Cao Cấp" }),
      it0({ product: "CRUZ - Premium Cao Cấp", color: "Xanh Than Kem", size: "M", returnedQty: 1 }),
    ]);
    expect(r).toHaveLength(1);
    expect(r[0].returnedQty).toBe(1);
    expect(r[0].qty).toBe(1);
  });
  it("bản thường và bản Premium của cùng mẫu vẫn là 2 dòng", () => {
    expect(dedupeItems([it0({ product: "SOPHIA" }), it0({ product: "SOPHIA - Premium Cao Cấp" })])).toHaveLength(2);
    expect(dedupeItems([it0({ size: "M" }), it0({ size: "M - Premium Cao Cấp" })])).toHaveLength(2);
  });
  it("tên ngắn từ Sheet ('LUMI', bỏ Premium) + tên dài Premium từ Excel cùng màu/size là 1 dòng, giữ tên dài và số hoàn (25/12/2026)", () => {
    const long = "Áo Cardigan Len Tôn Dáng Lavi Studio / LUMI Unisex Nam Nữ - Premium Cao Cấp";
    for (const order of [0, 1]) {
      const rows = [it0({ product: long, color: "Đỏ", size: "L", returnedQty: 1 }), it0({ product: "LUMI", color: "Đỏ", size: "L" })];
      const r = dedupeItems(order ? rows.reverse() : rows);
      expect(r).toHaveLength(1);
      expect(r[0].product).toBe(long);
      expect(r[0].returnedQty).toBe(1);
      expect(r[0].qty).toBe(1);
    }
  });
  it("mã ngắn nhưng khác màu hoặc khác size thì vẫn là dòng riêng", () => {
    const long = "Áo Cardigan Len Tôn Dáng Lavi Studio / LUMI Unisex Nam Nữ - Premium Cao Cấp";
    expect(dedupeItems([it0({ product: long, color: "Đỏ", size: "L" }), it0({ product: "LUMI", color: "Đỏ", size: "XL" })])).toHaveLength(2);
    expect(dedupeItems([it0({ product: long, color: "Đỏ", size: "L" }), it0({ product: "LUMI", color: "Xanh", size: "L" })])).toHaveLength(2);
  });
  it("mã ngắn của mẫu khác (không nằm trong tên dài) vẫn là dòng riêng", () => {
    expect(dedupeItems([it0({ product: "Áo Cardigan Lavi Studio / LUMI Unisex - Premium Cao Cấp", color: "Đỏ", size: "L" }), it0({ product: "DELAX", color: "Đỏ", size: "L" })])).toHaveLength(2);
  });
});
