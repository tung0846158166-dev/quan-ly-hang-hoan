import { describe, expect, it } from "vitest";
import { mergeItems } from "../src/merge";

const it0 = (over: Record<string, unknown>) => ({ product: "Áo Polo FAKE (+1)", color: "", size: "", qty: 2, returnedQty: 0, ...over }) as any;

describe("đơn hủy có màu/size về sau từ tab Đơn hàng (26/12/2026)", () => {
  it("một dòng 'tên (+1)' chưa có màu/size + hai dòng có màu/size: còn hai dòng có màu/size", () => {
    const r = mergeItems([it0({})], [it0({ product: "Áo Polo FAKE", color: "Xanh Than", size: "M", qty: 1 }), it0({ product: "Áo Quần FAKE", color: "Đen", size: "L", qty: 1 })], "supplement" as any);
    expect(r.map((i: any) => [i.product, i.color, i.size])).toEqual([["Áo Polo FAKE", "Xanh Than", "M"], ["Áo Quần FAKE", "Đen", "L"]]);
  });
});
