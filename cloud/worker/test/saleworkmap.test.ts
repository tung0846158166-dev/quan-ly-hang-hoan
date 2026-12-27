import { describe, expect, it } from "vitest";
import golden from "../../golden/salework-vectors.json";
import { pickOrder } from "../src/salework";
import { inheritOrderCells, mapSaleworkRows, toSheetRows, type SheetRow } from "../src/saleworkmap";

// Cùng bộ ca do C# sinh (dữ liệu GIẢ) mà bản iPhone đang dùng: cloud phải ra đúng kiện như máy tính.
const SENT = ["shipDate", "returnDate", "recvDate", "platform", "orderType", "isPartialReturn", "platformStatus", "returnedAt", "preOrder", "orderId", "returnOrderId",
  "forwardTrack", "returnTrack", "trackingCodes", "track", "altTrack", "carrier", "price", "priceHasValue", "priceNeedsReview", "importSelectedPriceMode", "status",
  "note", "deadline", "importPriceBasis", "rawDetails"] as const;
const sent = (p: any) => ({ ...Object.fromEntries(SENT.map((k) => [k, p[k]])),
  items: p.items.map((i: any) => ({ product: i.product, color: i.color, size: i.size, qty: i.qty, returnedQty: i.returnedQty, sellerSku: i.sellerSku, skuId: i.skuId })) });

describe("đổi bảng Salework thành kiện, đối chiếu với máy tính", () => {
  for (const c of (golden as any).cases) it(c.name, () => {
    for (const g of c.expected.groups) {
      const r = mapSaleworkRows(g.rows, 2026);
      expect(r.parcels.map(sent)).toEqual(g.parcels.map(sent));
      expect(r.skipped).toBe(g.skipped);
      expect(r.failedDelivery).toBe(g.failedDelivery);
    }
    if (c.expected.groups.length === 1 && c.expected.duplicateCount === 0) {
      const plain = (r: SheetRow) => Object.fromEntries(Object.entries(r).filter(([k]) => !k.startsWith("__source")));
      expect(inheritOrderCells(c.expected.clean).map(plain)).toEqual(c.expected.groups[0].rows.map(plain));
    }
  });
});

describe("đơn đọc thẳng từ Salework -> dòng như file Xuất excel -> kiện", () => {
  const raw = (o: object = {}) => ({
    code: "580000000000000001", channel: "Tiktok", state: "HOÀN", tiktokShopId: "s1", createdAt: "2026-12-20T20:00:00.000Z", totalPrice: 300, paid: 0,
    tiktok_return: true, partial_return: false, returnReason: "Change of mind", customer: { name: "NGUOI MUA GIA" },
    delivery: { id: "840000000001", tracking_return: "840000000002", logistic: "J&T" },
    tiktok: { items: [{ item_name: "Áo giả", model_name: "Đen, L", amount: 1, price: 100 }, { item_name: "Áo giả", model_name: "Kem, M", amount: 2, price: 100 }] },
    swItems: [{ productCode: "A", amount: 1, price: 90 }, { productCode: "B", amount: 2, price: 90 }], ...o,
  });
  const run = (o?: object) => mapSaleworkRows(inheritOrderCells(toSheetRows([pickOrder(raw(o), () => "Shop giả")])), 2026).parcels;

  it("đơn hai món thành MỘT kiện hai món, đúng màu, size, số lượng, ngày theo giờ Việt Nam", () => {
    const [p, ...rest] = run();
    expect(rest).toEqual([]);
    expect(p).toMatchObject({ orderId: "580000000000000001", track: "840000000001", returnTrack: "840000000002", platformStatus: "Đang về", price: 300,
      orderType: "Trả hàng/Hoàn tiền", isPartialReturn: false, note: "Đổi ý / Không còn nhu cầu", shipDate: "21/12/2026 03:00" });
    expect(p!.items.map((i) => [i.product, i.color, i.size, i.qty, i.returnedQty])).toEqual([["Áo giả", "Đen", "L", 1, 1], ["Áo giả", "Kem", "M", 2, 2]]);
  });

  it("đã về kho theo Salework / hoàn một phần / chưa có mã trả hàng", () => {
    expect(run({ returnedDate: "2026-12-27T03:00:00.000Z" })[0]).toMatchObject({ platformStatus: "Đã về", returnedAt: "10:00:00 27/12/2026" });
    expect(run({ state: "THÀNH CÔNG", partial_return: true })[0]).toMatchObject({ isPartialReturn: true, orderType: "Trả hàng/Hoàn tiền" });
    expect(run({ delivery: { id: "840000000001" } })[0]).toMatchObject({ platformStatus: "Chờ khách gửi hàng", returnTrack: "" });
  });
});
