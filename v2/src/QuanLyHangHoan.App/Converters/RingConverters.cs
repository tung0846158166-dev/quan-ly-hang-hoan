using System.Globalization;
using System.Windows.Data;
using System.Windows.Media;

namespace QuanLyHangHoan.App.Converters;

/// <summary>(phần, tổng) -> phần trăm nguyên. Dùng cho vòng tiến độ ở cột phải các bảng đơn (02/12/2026, học theo video 4).</summary>
public sealed class PercentOfConverter : IMultiValueConverter
{
    public object Convert(object[] values, Type targetType, object? parameter, CultureInfo culture)
    {
        var part = values.Length > 0 && values[0] is int a ? a : 0;
        var total = values.Length > 1 && values[1] is int b ? b : 0;
        var pct = total <= 0 ? 0 : (int)Math.Round(100.0 * part / total);
        return targetType == typeof(string) ? pct + "%" : pct;
    }
    public object[] ConvertBack(object value, Type[] targetTypes, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}

/// <summary>(phần, tổng) -> StrokeDashArray cho vòng tròn: tham số = chu vi tính theo độ dày nét (π·đường kính / độ dày).</summary>
public sealed class RingDashConverter : IMultiValueConverter
{
    public object Convert(object[] values, Type targetType, object? parameter, CultureInfo culture)
    {
        var part = values.Length > 0 && values[0] is int a ? a : 0;
        var total = values.Length > 1 && values[1] is int b ? b : 0;
        var circ = double.TryParse(parameter?.ToString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var c) ? c : 40;
        var f = total <= 0 ? 0 : Math.Clamp((double)part / total, 0, 1);
        return new DoubleCollection { circ * f, 1000 };
    }
    public object[] ConvertBack(object value, Type[] targetTypes, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}
