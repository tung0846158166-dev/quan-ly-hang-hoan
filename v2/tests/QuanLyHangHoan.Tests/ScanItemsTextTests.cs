using QuanLyHangHoan.App.ViewModels;
using QuanLyHangHoan.Core.Models;

namespace QuanLyHangHoan.Tests;

/// <summary>Màn quét máy tính: mua 2 trả 1 phải hiện 1, trả cả 2 phải hiện 2.</summary>
public class ScanItemsTextTests
{
    private static OrderItem Item(string color, int qty, int returned) => new() { Product = "RONAN", Color = color, Size = "L", Qty = qty, ReturnedQty = returned };

    [Fact]
    public void BoughtTwoReturnedOne_ShowsOnlyThatOne() =>
        Assert.Equal("Hoàn về 1 sản phẩm: RONAN (Hồng L) x1", ItemDisplay.ScanText(new[] { Item("Nâu", 1, 0), Item("Hồng", 1, 1) }, true));

    [Fact]
    public void ReturnedBoth_ShowsTwo() =>
        Assert.Equal("Hoàn về 2 sản phẩm: RONAN (Nâu L) x1 | RONAN (Hồng L) x1", ItemDisplay.ScanText(new[] { Item("Nâu", 1, 1), Item("Hồng", 1, 1) }, false));

    [Fact]
    public void SameItemBoughtThreeReturnedOne() =>
        Assert.Equal("Hoàn về 1 sản phẩm: RONAN (Nâu L) x1", ItemDisplay.ScanText(new[] { Item("Nâu", 3, 1) }, true));

    [Fact]
    public void Unknown_SaysSo()
    {
        var two = new[] { Item("Nâu", 1, 0), Item("Hồng", 1, 0) };
        Assert.StartsWith("Hoàn một phần, chưa rõ món nào · kiện có 2 sản phẩm: ", ItemDisplay.ScanText(two, true));
        Assert.StartsWith("Trong kiện 2 sản phẩm: ", ItemDisplay.ScanText(two, false));
        Assert.Equal("(Chưa có thông tin sản phẩm)", ItemDisplay.ScanText(Array.Empty<OrderItem>(), false));
    }
}
