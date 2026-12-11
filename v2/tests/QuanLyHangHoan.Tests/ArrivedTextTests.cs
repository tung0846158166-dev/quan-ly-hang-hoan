using QuanLyHangHoan.App.Services;
using QuanLyHangHoan.Core.Models;

namespace QuanLyHangHoan.Tests;

/// <summary>12/12/2026 (ảnh 50-51 của chủ dự án): đơn nạp từ Sheet chỉ có giờ "hoàn trả thành công" trong dữ liệu gốc -> chi tiết đơn phải hiện giờ về shop. Dữ liệu GIẢ.</summary>
public sealed class ArrivedTextTests
{
    [Fact]
    public void Uses_returnedAt_then_raw_return_success_time()
    {
        var o = new Order { Id = "x", ReturnedAt = "" };
        o.Import.RawDetails["returnSuccessTime"] = "08/12/2026 13:56";
        Assert.Equal("08/12/2026 13:56", AlertThresholds.ArrivedText(o));
        o.ReturnedAt = "07/12/2026 10:00";
        Assert.Equal("07/12/2026 10:00", AlertThresholds.ArrivedText(o));
        Assert.Equal("", AlertThresholds.ArrivedText(new Order { Id = "y" }));
    }
}
