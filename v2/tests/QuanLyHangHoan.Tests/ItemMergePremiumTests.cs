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
}
