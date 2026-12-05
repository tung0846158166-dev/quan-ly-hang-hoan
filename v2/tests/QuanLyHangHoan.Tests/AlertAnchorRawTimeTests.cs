using QuanLyHangHoan.App.Services;
using QuanLyHangHoan.Core.Alerts;
using QuanLyHangHoan.Core.Models;

namespace QuanLyHangHoan.Tests;

/// <summary>06/12/2026: đơn Shopee có giờ về shop chỉ trong dữ liệu gốc (rawDetails.returnSuccessTime) vẫn phải báo Vàng/Đỏ.</summary>
public sealed class AlertAnchorRawTimeTests
{
    private static Order Make(string returnedAt, string raw)
    {
        var o = new Order { Platform = "Shopee", OrderType = "Trả hàng/Hoàn tiền", Status = "Chưa trả", ReturnedAt = returnedAt };
        if (raw.Length > 0) o.Import.RawDetails["returnSuccessTime"] = raw;
        return o;
    }

    [Fact]
    public void Raw_return_success_time_starts_the_alert_clock()
    {
        var o = Make("", "06/11/2026 14:45");
        Assert.Equal(new DateTime(2026, 11, 6, 14, 45, 0), AlertThresholds.AlertAnchor(o));
        Assert.Equal(AlertLevel.Red, AlertThresholds.EvaluateOrder(o, new DateTime(2026, 11, 7, 15, 0, 0)));
        Assert.Equal(AlertLevel.Yellow, AlertThresholds.EvaluateOrder(o, new DateTime(2026, 11, 7, 3, 0, 0)));
    }

    [Fact]
    public void Time_first_salework_format_and_column_precedence()
    {
        Assert.Equal(new DateTime(2026, 11, 21, 10, 15, 22), AlertThresholds.AlertAnchor(Make("", "10:15:22 21/11/2026")));
        Assert.Equal(new DateTime(2026, 11, 8, 9, 0, 0), AlertThresholds.AlertAnchor(Make("08/11/2026 09:00", "06/11/2026 14:45")));
        Assert.Null(AlertThresholds.AlertAnchor(Make("", "")));   // không có giờ về shop: không đoán
    }
}
