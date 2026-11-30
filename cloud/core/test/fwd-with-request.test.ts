import { describe, expect, it } from "vitest";
import { findForwardOnlyWithRequestIndexes } from "../src/matching";

// 30/11/2026: kiện TikTok đã có mã yêu cầu trả + mã giao đi (chưa mã hoàn); Salework gửi mã hoàn kèm mã giao đi, KHÔNG mã yêu cầu -> cùng kiện.
describe("mã giao đi khớp dù kiện cũ đã có mã yêu cầu trả", () => {
  const old = { platform: "TikTok", orderId: "100000000000000001", returnOrderId: "4000000000000000001", track: "860000000001", trackingCodes: ["860000000001"] };
  const sw = { platform: "TikTok", orderId: "100000000000000001", returnOrderId: "", track: "850000000002", returnTrack: "850000000002", forwardTrack: "860000000001" };
  it("khớp", () => expect(findForwardOnlyWithRequestIndexes([old], sw)).toEqual([0]));
  it("dòng mới có mã yêu cầu thì để so khớp thường", () => expect(findForwardOnlyWithRequestIndexes([old], { ...sw, returnOrderId: "4000000000000000009" })).toEqual([]));
  it("khác mã đơn", () => expect(findForwardOnlyWithRequestIndexes([old], { ...sw, orderId: "100000000000000002" })).toEqual([]));
  it("kiện cũ đã có mã hoàn", () => expect(findForwardOnlyWithRequestIndexes([{ ...old, returnTrack: "850000000003" }], sw)).toEqual([]));
  it("hai ứng viên -> trả cả hai (người gọi không đoán)", () => expect(findForwardOnlyWithRequestIndexes([old, { ...old, returnOrderId: "4000000000000000002" }], sw)).toEqual([0, 1]));
});
