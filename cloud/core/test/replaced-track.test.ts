import { describe, expect, it } from "vitest";
import { findReplacedTrackIndexes } from "../src/matching";

const it1 = [{ product: "Áo thử", color: "Đen", size: "L", qty: 1 }];
const old = { platform: "Shopee", orderId: "2611000TEST001", track: "SPXVN000000901", returnDate: "25/11/2026 14:59", status: "Chưa trả", items: it1 };
const inc = { ...old, track: "SPXVN000000902", status: "" };
describe("Shopee đổi mã vận đơn hoàn (30/11/2026)", () => {
  it("cùng mã đơn + lúc yêu cầu + sản phẩm, chưa nhận -> đổi mã", () => expect(findReplacedTrackIndexes([old], inc)).toEqual([0]));
  it("khác lúc yêu cầu -> kiện khác", () => expect(findReplacedTrackIndexes([old], { ...inc, returnDate: "27/11/2026 10:00" })).toEqual([]));
  it("khác size -> kiện khác", () => expect(findReplacedTrackIndexes([old], { ...inc, items: [{ ...it1[0]!, size: "M" }] })).toEqual([]));
  it("kiện cũ đã nhận -> không ghi đè", () => expect(findReplacedTrackIndexes([{ ...old, status: "Hàng đã trả" }], inc)).toEqual([]));
  it("TikTok không áp dụng", () => expect(findReplacedTrackIndexes([{ ...old, platform: "TikTok" }], { ...inc, platform: "TikTok" })).toEqual([]));
  it("hai kiện cũ giống hệt -> trả cả hai (không đoán)", () => expect(findReplacedTrackIndexes([old, { ...old, track: "SPXVN000000903" }], inc)).toEqual([0, 1]));
});
