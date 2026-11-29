using QuanLyHangHoan.Core.Models;
using QuanLyHangHoan.Data;

namespace QuanLyHangHoan.Tests;

public sealed class ProductSummaryExportTests
{
    private static Order O(string id, params (string p, string c, string s, int q)[] items)
        => new() { OrderId = id, Items = items.Select(i => new OrderItem { Product = i.p, Color = i.c, Size = i.s, Qty = i.q }).ToList() };

    [Fact]
    public void Same_name_color_size_are_merged_with_quantities_and_order_ids()
    {
        var rows = OrderExporter.ProductSummaryRows([
            O("NS1", ("Áo thun A", "Đen", "L", 2), ("Áo thun A", "Trắng", "L", 1)),
            O("NS2", ("áo thun  a", "đen", "L", 1)),
            O("NS3", ("Áo thun A", "Đen", "M", 0)),
        ]);
        Assert.Equal(OrderExporter.ProductSummaryHeaders, rows[0].Select(x => x!.ToString()));
        Assert.Equal(5, rows.Count);                         // tiêu đề + 3 nhóm + tổng
        var denL = rows.Single(r => r[2]?.ToString() == "Đen" && r[3]?.ToString() == "L");
        Assert.Equal(3, denL[4]);
        Assert.Equal(2, denL[5]);
        Assert.Equal("NS1, NS2", denL[6]);
        Assert.Equal(1, rows.Single(r => r[3]?.ToString() == "M")[4]);   // số lượng 0 tính là 1
        Assert.Equal("TỔNG CỘNG", rows[^1][1]);
        Assert.Equal(5, rows[^1][4]);
        Assert.NotEmpty(OrderExporter.RowsToXlsx(rows, "Tổng hợp sản phẩm"));
    }
}
