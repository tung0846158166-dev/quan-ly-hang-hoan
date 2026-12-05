import { describe, expect, it } from "vitest";
import { applyImport, type Incoming, type MOrder, type OtherEntry } from "../src/merge";

// Quy tắc 06/12/2026 (chủ dự án): Shopee KHÔNG tách một đơn thành nhiều kiện hoàn. Dữ liệu giả, không phải đơn thật.
const inc = (o: Partial<Incoming>): Incoming => ({
  shipDate: "", returnDate: "02/12/2026 15:46", recvDate: "", platform: "Shopee", orderType: "Trả hàng/Hoàn tiền", isPartialReturn: false,
  orderId: "2612TEST0001", returnOrderId: "", track: "SPXVNTEST0001A", returnTrack: "", altTrack: "", trackingCodes: [], carrier: "",
  platformStatus: "Đang về", returnedAt: "", buyerNote: "", price: 100000, preOrder: "", forwardTrack: "", priceHasValue: true, priceNeedsReview: null,
  importModeSlots: {}, importSelectedPriceMode: "", priceModes: {}, priceModeFlags: {}, status: "", note: "", deadline: "", importPriceBasis: "", rawDetails: null, items: [{ product: "Áo thử dài tên", color: "", size: "", qty: 1, returnedQty: 1 }],
  ...o,
} as unknown as Incoming);
let n = 0;
const run = (main: MOrder[], others: OtherEntry[], list: Incoming[], on = true) =>
  applyImport(main, others, list, "supplement", "06/12/2026", 2026, () => "new" + n++, "shopee", on);
const seed = () => { const m: MOrder[] = []; run(m, [], [inc({})]); return m; };

describe("Shopee một mã đơn = một kiện hoàn (06/12/2026)", () => {
  it("mã vận đơn mới + tên sản phẩm khác: ghi vào kiện cũ, không tạo dòng mới, quét mã cũ vẫn ra", () => {
    const m = seed();
    const r = run(m, [], [inc({ track: "SPXVNTEST0002B", platformStatus: "Đã về shop", items: [{ product: "TÊN NGẮN", color: "Đen", size: "M", qty: 1, returnedQty: 1 }] as never })]);
    expect(m.length).toBe(1);
    expect(r.added.length).toBe(0);
    expect(m[0]!.track).toBe("SPXVNTEST0002B");
    expect(m[0]!.trackingCodes).toEqual(expect.arrayContaining(["SPXVNTEST0001A", "SPXVNTEST0002B"]));
    expect(m[0]!.platformStatus).toBe("Đã về shop");
  });
  it("khác ngày yêu cầu vẫn là cùng kiện", () => {
    const m = seed();
    run(m, [], [inc({ track: "SPXVNTEST0002B", returnDate: "05/12/2026 10:00" })]);
    expect(m.length).toBe(1);
  });
  it("kiện cũ đã nhận: giữ trạng thái nhận + ngày nhận, dữ liệu sàn lấy theo mã mới", () => {
    const m = seed(); m[0]!.status = "Hàng đã trả"; m[0]!.recvDate = "04/12/2026 14:00:00";
    run(m, [], [inc({ track: "SPXVNTEST0002B", platformStatus: "Đã về shop" })]);
    expect(m.length).toBe(1);
    expect(m[0]!.track).toBe("SPXVNTEST0002B");
    expect(m[0]!.status).toBe("Hàng đã trả");
    expect(m[0]!.recvDate).toBe("04/12/2026 14:00:00");
    expect(m[0]!.trackingCodes).toContain("SPXVNTEST0001A");
  });
  it("lấy dữ liệu mới nhất: sản phẩm thay theo dòng mã mới; Sheet gửi lại dòng mã cũ thì bỏ qua", () => {
    const m = seed();
    const fresh = inc({ track: "SPXVNTEST0002B", platformStatus: "Đã về shop", items: [{ product: "MỚI", color: "Xanh", size: "M", qty: 1, returnedQty: 1 }] as never });
    run(m, [], [fresh]);
    expect(m[0]!.items.map((i) => i.product)).toEqual(["MỚI"]);
    const r = run(m, [], [inc({ platformStatus: "Đang xử lý" }), fresh]);
    expect(m.length).toBe(1); expect(r.added.length).toBe(0);
    expect(m[0]!.platformStatus).toBe("Đã về shop");
    expect(m[0]!.track).toBe("SPXVNTEST0002B");
    expect(m[0]!.items.map((i) => i.product)).toEqual(["MỚI"]);
  });
  it("kiện lưu trữ: Sheet gửi lại dòng mã cũ không ghi đè", () => {
    const m = seed(); run(m, [], [inc({ track: "SPXVNTEST0002B", platformStatus: "Đã về shop" })]);
    const a = m.pop()!;
    const r = run(m, [{ order: a, where: "archive" }], [inc({ platformStatus: "Đang xử lý" })]);
    expect(r.enrichedArchived.length).toBe(0); expect(a.platformStatus).toBe("Đã về shop");
  });
  it("kiện cũ đã vào lưu trữ: cập nhật kiện lưu trữ, không tạo dòng mới ở bảng chính", () => {
    const m = seed(); const arch = m.pop()!; arch.status = "Hàng đã trả";
    const others: OtherEntry[] = [{ order: arch, where: "archive" }];
    const r = run(m, others, [inc({ track: "SPXVNTEST0002B" })]);
    expect(m.length).toBe(0); expect(r.added.length).toBe(0);
    expect(r.enrichedArchived.map((o) => o.id)).toEqual([arch.id]);
    expect(arch.trackingCodes).toContain("SPXVNTEST0002B");
  });
  it("kiện cũ đã xóa: không tạo lại", () => {
    const m = seed(); const del = m.pop()!;
    const r = run(m, [{ order: del, where: "deleted" }], [inc({ track: "SPXVNTEST0002B" })]);
    expect(m.length).toBe(0); expect(r.added.length).toBe(0); expect(r.skippedDeleted).toBe(1);
  });
  it("khác loại đơn (Giao không thành công) vẫn tách", () => {
    const m = seed();
    run(m, [], [inc({ track: "SPXVNTEST0002B", orderType: "Giao không thành công" })]);
    expect(m.length).toBe(2);
  });
  it("đơn hủy không áp dụng", () => {
    const m: MOrder[] = [];
    run(m, [], [inc({ orderType: "Đơn hủy" }), inc({ orderType: "Đơn hủy", track: "SPXVNTEST0002B" })]);
    expect(m.length).toBe(2);
  });
  it("đã có sẵn 2 dòng trùng: báo kiểm tra, không đoán", () => {
    const m = seed(); run(m, [], [inc({ track: "SPXVNTEST0003C" })], false);
    expect(m.length).toBe(2);
    const r = run(m, [], [inc({ track: "SPXVNTEST0004D" })]);
    expect(m.length).toBe(2); expect(r.ambiguous.length).toBe(1);
  });
  it("tắt tùy chọn: giữ hành vi cũ (TikTok / bộ ca thử C#)", () => {
    const m = seed();
    run(m, [], [inc({ track: "SPXVNTEST0002B", items: [{ product: "Khác", color: "", size: "", qty: 1, returnedQty: 1 }] as never })], false);
    expect(m.length).toBe(2);
  });
});
