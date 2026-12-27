using QuanLyHangHoan.Core.Import;
using QuanLyHangHoan.Core.Models;

namespace QuanLyHangHoan.Tests;

/// <summary>Chữ "Premium" nằm ở tên, màu hoặc size tùy nguồn: cùng một món thì gộp một dòng (khớp cloud/core merge.ts). Dữ liệu GIẢ.</summary>
public sealed class ItemMergePremiumTests
{
    private static OrderItem I(string product, string color, string size, int returned = 0) => new() { Product = product, Color = color, Size = size, Qty = 1, ReturnedQty = returned };

    [Fact]
    public void Same_item_with_premium_written_two_ways_is_one_line_and_keeps_returned()
    {
        var r = ItemMerge.Dedupe([I("CRUZ", "Xanh Than Kem", "M - Premium Cao Cấp"), I("CRUZ - Premium Cao Cấp", "Xanh Than Kem", "M", returned: 1)]);
        var one = Assert.Single(r);
        Assert.Equal(1, one.ReturnedQty);
        Assert.Equal(1, one.Qty);
    }

    [Fact]
    public void Regular_and_premium_of_same_model_stay_two_lines()
    {
        Assert.Equal(2, ItemMerge.Dedupe([I("SOPHIA", "Xanh Than", "M"), I("SOPHIA - Premium Cao Cấp", "Xanh Than", "M")]).Count);
        Assert.Equal(2, ItemMerge.Dedupe([I("SOPHIA", "Xanh Than", "M"), I("SOPHIA", "Xanh Than", "M - Premium Cao Cấp")]).Count);
    }

    private const string Long = "Áo Cardigan Len Tôn Dáng Lavi Studio / LUMI Unisex Nam Nữ - Premium Cao Cấp";

    [Fact]
    public void Short_model_code_from_sheet_and_long_premium_name_from_excel_are_one_line()
    {
        foreach (var flip in new[] { false, true })
        {
            var rows = new List<OrderItem> { I(Long, "Đỏ", "L", returned: 1), I("LUMI", "Đỏ", "L") };
            if (flip) rows.Reverse();
            var one = Assert.Single(ItemMerge.Dedupe(rows));
            Assert.Equal(Long, one.Product);
            Assert.Equal(1, one.ReturnedQty);
            Assert.Equal(1, one.Qty);
        }
    }

    [Fact]
    public void Short_code_with_other_colour_size_or_other_model_stays_separate()
    {
        Assert.Equal(2, ItemMerge.Dedupe([I(Long, "Đỏ", "L"), I("LUMI", "Đỏ", "XL")]).Count);
        Assert.Equal(2, ItemMerge.Dedupe([I(Long, "Đỏ", "L"), I("LUMI", "Xanh", "L")]).Count);
        Assert.Equal(2, ItemMerge.Dedupe([I(Long, "Đỏ", "L"), I("DELAX", "Đỏ", "L")]).Count);
    }

    // 27/12/2026: ba kiểu dòng thừa còn sót (giống cloud/core/test/dedupe-leftover.test.ts)
    private static OrderItem Line(string product, string color = "", string size = "", int qty = 1, int returned = 0) => new() { Product = product, Color = color, Size = size, Qty = qty, ReturnedQty = returned };

    [Fact]
    public void Truncated_name_total_line_and_scan_placeholder_are_not_extra_products()
    {
        const string full = "Áo Hoodie Zip Trơn Vải 2 Da Chống Nắng Form Rộng - Premium Cao Cấp";
        Assert.Equal((full, 1), ItemMerge.Dedupe([Line(full, "Nâu", "M"), Line("Áo Hoodie Zip Trơn Vải 2 Da Ch", "Nâu", "M", 1, 1)]).Select(i => (i.Product, i.ReturnedQty)).Single());
        Assert.Equal(2, ItemMerge.Dedupe([Line(full, "Nâu", "M"), Line("Áo Hoodie Zip Trơn Vải 2 Da Ch", "Đen", "M")]).Count);
        Assert.Equal(2, ItemMerge.Dedupe([Line(full, "Nâu", "M"), Line("Áo Hoodie Zip Trơn Vải 2 Da Chống Nắng Form Rộng", "Nâu", "M")]).Count);
        Assert.Equal(["Quần/ ALTIC", "Áo/ STRIPES"], ItemMerge.Dedupe([Line("Quần/ ALTIC (+1)", qty: 2, returned: 2), Line("Quần/ ALTIC", returned: 1), Line("Áo/ STRIPES", returned: 1)]).Select(i => i.Product));
        Assert.Equal(2, ItemMerge.Dedupe([Line("Quần/ ALTIC (+2)", qty: 3), Line("Áo/ STRIPES", "Đen", "M")]).Count);
        Assert.Equal(2, ItemMerge.Dedupe([Line("Quần/ ALTIC (+1)", qty: 2, returned: 2), Line("Áo/ STRIPES", "Đen", "M", 2)]).Count);
        Assert.Equal("SMOOTH", ItemMerge.Dedupe([Line("Chưa rõ sản phẩm (hàng đã về, chưa có đơn)"), Line("SMOOTH", "Xám", "M")]).Single().Product);
        Assert.Equal(2, ItemMerge.Dedupe([Line("Sản phẩm mới (Quét điện thoại)"), Line("MILES", "Nâu", "L"), Line("MILES", "Nâu", "M")]).Count);
    }

    [Fact]
    public void Line_missing_size_is_the_same_product_as_the_complete_line()
    {
        const string j = "Áo Khoác Len/ Jacket Zip Xanh Than";
        Assert.Equal((j, "L", 1, 1), ItemMerge.Dedupe([Line(j, "Xanh Than", "", 1, 1), Line(j, "Xanh Than", "L")]).Select(i => (i.Product, i.Size, i.Qty, i.ReturnedQty)).Single());
        Assert.Equal(("Áo Hoodie/ BRAND Form Rộng", "XL"), ItemMerge.Dedupe([Line("Áo Hoodie/ BRAND Form Rộng", "Xám"), Line("BRAND", "Xám", "XL")]).Select(i => (i.Product, i.Size)).Single());
        Assert.Equal(2, ItemMerge.Dedupe([Line(j, "Đen"), Line(j, "Xanh Than", "L")]).Count);
        Assert.Equal(2, ItemMerge.Dedupe([Line("Tất cotton", "Xám"), Line("Áo Polo/ DELAX", "Xám", "XL")]).Count);
        Assert.Equal(2, ItemMerge.Dedupe([Line(j, "Xanh Than", "", 2), Line(j, "Xanh Than", "L")]).Count);
        Assert.Equal(2, ItemMerge.Dedupe([Line(j, "Xanh Than"), Line(j, "Xanh Than", "L"), Line(j, "Xanh Than", "XL")]).Count);
    }
}
