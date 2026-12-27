import { describe, expect, it } from "vitest";
import { dedupeItems, type MItem } from "../src/merge";

const i = (product: string, color = "", size = "", qty = 1, returnedQty = 0): MItem => ({ product, color, size, qty, returnedQty, sku: null, skuId: null, importPrices: null });
const short = (items: MItem[]) => dedupeItems(items).map((x) => `${x.product}|${x.color}|${x.size}|${x.qty}|${x.returnedQty}`);

// 27/12/2026: ba kiểu dòng thừa còn sót sau lần quét dọn đầu
describe("dòng sản phẩm thừa", () => {
  const long = "Áo Hoodie Zip Trơn Vải 2 Da Chống Nắng Form Rộng - Premium Cao Cấp";
  it("tên bị cắt cụt giữa chữ + tên đủ Premium cùng màu size là một món", () => {
    expect(short([i(long, "Nâu", "M"), i("Áo Hoodie Zip Trơn Vải 2 Da Ch", "Nâu", "M", 1, 1)])).toEqual([`${long}|Nâu|M|1|1`]);
    expect(dedupeItems([i(long, "Nâu", "M"), i("Áo Hoodie Zip Trơn Vải 2 Da Ch", "Đen", "M")])).toHaveLength(2);
    // tên thường đủ chữ (không bị cắt giữa chữ) và bản Premium là hai mặt hàng
    expect(dedupeItems([i(long, "Nâu", "M"), i("Áo Hoodie Zip Trơn Vải 2 Da Chống Nắng Form Rộng", "Nâu", "M")])).toHaveLength(2);
  });
  it("dòng tổng '(+n)' bị bỏ khi các dòng chi tiết đã đủ số cái", () => {
    expect(short([i("Quần Kaki/ ALTIC (+1)", "", "", 2, 2), i("Quần Kaki/ ALTIC", "", "", 1, 1), i("Áo Polo/ STRIPES", "", "", 1, 1)])).toEqual(["Quần Kaki/ ALTIC|||1|1", "Áo Polo/ STRIPES|||1|1"]);
    expect(dedupeItems([i("Quần Kaki/ ALTIC (+2)", "", "", 3), i("Áo Polo/ STRIPES", "Đen", "M")])).toHaveLength(2);      // chi tiết chưa đủ: giữ
    expect(dedupeItems([i("Quần Kaki/ ALTIC (+1)", "", "", 2, 2), i("Áo Polo/ STRIPES", "Đen", "M", 2, 0)])).toHaveLength(2);   // số đã hoàn chưa khớp: giữ
  });
  it("dòng tạm lúc quét bị bỏ khi đã biết sản phẩm thật", () => {
    expect(short([i("Chưa rõ sản phẩm (hàng đã về, chưa có đơn)"), i("SMOOTH", "Xám", "M")])).toEqual(["SMOOTH|Xám|M|1|0"]);
    expect(short([i("Sản phẩm mới (Quét điện thoại)"), i("MILES", "Nâu", "L"), i("MILES", "Nâu", "M")])).toHaveLength(2);
    expect(dedupeItems([i("Chưa rõ sản phẩm (hàng đã về, chưa có đơn)"), i("")])).toHaveLength(2);
  });
  it("dòng thiếu size + dòng đủ màu size cùng tên là một món", () => {
    const j = "Áo Khoác Len/ Jacket Zip Xanh Than";
    expect(short([i(j, "Xanh Than", "", 1, 1), i(j, "Xanh Than", "L")])).toEqual([`${j}|Xanh Than|L|1|1`]);
    expect(short([i("Áo Hoodie/ BRAND Form Rộng", "Xám", ""), i("BRAND", "Xám", "XL")])).toEqual(["Áo Hoodie/ BRAND Form Rộng|Xám|XL|1|0"]);
    expect(dedupeItems([i(j, "Đen", ""), i(j, "Xanh Than", "L")])).toHaveLength(2);           // khác màu
    expect(dedupeItems([i("Tất cotton", "Xám", ""), i("Áo Polo/ DELAX", "Xám", "XL")])).toHaveLength(2);   // khác hàng
    expect(dedupeItems([i(j, "Xanh Than", "", 2), i(j, "Xanh Than", "L")])).toHaveLength(2);  // dòng thiếu ghi nhiều cái hơn: giữ
    expect(short([i(j, "Xanh Than", ""), i(j, "Xanh Than", "L"), i(j, "Xanh Than", "XL")])).toHaveLength(2);
  });
});
