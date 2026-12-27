import { describe, expect, it } from "vitest";
import { applyMatch, blankOrder, fillTrackless, isShopeeFulfilled, newRow } from "../src/merge";

const inc = (over: Record<string, unknown> = {}) => ({
  shipDate: "", returnDate: "", recvDate: "", platform: "Shopee", orderType: "Đơn hủy", isPartialReturn: false, platformStatus: "Huỷ sau chuẩn bị", returnedAt: "",
  preOrder: "", orderId: "FAKEFBS1", returnOrderId: "", forwardTrack: "SPXVN0FAKE1", returnTrack: "", trackingCodes: [], track: "SPXVN0FAKE1", altTrack: "", carrier: "",
  price: 0, priceHasValue: false, priceNeedsReview: null, importModeSlots: {}, importSelectedPriceMode: "", priceModes: {}, priceModeFlags: {}, status: "Chưa về",
  note: "", buyerNote: "", items: [], deadline: "", importPriceBasis: "", rawDetails: { forwardCarrier: "Nhanh - Shopee Xử Lý-SPX Express" }, ...over,
}) as any;

describe("đơn Shopee Xử Lý (kho Shopee giữ và giao): không phải nhận về kho (27/12/2026)", () => {
  it("nhận ra theo đơn vị vận chuyển", () => {
    expect(isShopeeFulfilled("Nhanh - Shopee Xử Lý")).toBe(true);
    expect(isShopeeFulfilled("Nhanh - Shopee Xử Lý-SPX Express".normalize("NFD"))).toBe(true);
    expect(isShopeeFulfilled("Nhanh-SPX Express")).toBe(false);
    expect(isShopeeFulfilled("")).toBe(false);
  });
  it("dòng mới: Không cần nhận dù có mã vận đơn; đơn thường vẫn chờ nhận", () => {
    expect(newRow(inc(), "27/12/2026", "a").status).toBe("Không cần nhận");
    expect(newRow(inc({ orderType: "Trả hàng/Hoàn tiền" }), "27/12/2026", "a").status).toBe("Không cần nhận");
    expect(newRow(inc({ rawDetails: { forwardCarrier: "Nhanh-SPX Express" } }), "27/12/2026", "a").status).toBe("Chưa trả");
  });
  it("đơn đang chờ, nạp lại biết là Shopee Xử Lý: chuyển Không cần nhận; đơn đã nhận giữ nguyên", () => {
    for (const [before, after] of [["Chưa trả", "Không cần nhận"], ["Chưa về", "Không cần nhận"], ["Hàng đã trả", "Hàng đã trả"], ["Bị mất", "Bị mất"]] as const) {
      const o = Object.assign(blankOrder("x"), { orderId: "FAKEFBS1", platform: "Shopee", orderType: "Đơn hủy", track: "SPXVN0FAKE1", trackingCodes: ["SPXVN0FAKE1"], status: before });
      applyMatch(o, inc(), false, "supplement" as any, 2026);
      expect(o.status).toBe(after);
    }
  });
  it("đơn Không cần nhận nay có mã: đơn Shopee Xử Lý vẫn Không cần nhận", () => {
    const o = Object.assign(blankOrder("x"), { orderId: "FAKEFBS1", platform: "Shopee", orderType: "Đơn hủy", status: "Không cần nhận" });
    o.import.forwardCarrier = "Nhanh - Shopee Xử Lý";
    fillTrackless(o, inc({ rawDetails: null }));
    expect(o.status).toBe("Không cần nhận");
  });
});
