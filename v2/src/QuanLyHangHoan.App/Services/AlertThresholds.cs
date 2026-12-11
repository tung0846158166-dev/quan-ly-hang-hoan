using System.Globalization;
using System.Text;
using QuanLyHangHoan.Core.Alerts;
using QuanLyHangHoan.Core.Models;

namespace QuanLyHangHoan.App.Services;

/// <summary>
/// Nguồn duy nhất cho ngưỡng cảnh báo Vàng / Đỏ của giao diện.
/// Chủ dự án chỉ cần sửa 2 hằng số ở đây (hoặc truyền AlertPolicy mới) khi đổi quy tắc.
/// </summary>
public static class AlertThresholds
{
    public const double YellowHours = 12;
    public const double RedHours = 24;

    public static AlertPolicy MainPolicy { get; } =
        new(TimeSpan.FromHours(YellowHours), TimeSpan.FromHours(RedHours));

    // Chờ chủ dự án quyết: quy tắc quá hạn riêng cho Khiếu nại (tạm giữ 48h / 72h theo app cũ, không tự suy diễn).
    public const double ClaimYellowHours = 48;
    public const double ClaimRedHours = 72;

    public static AlertPolicy ClaimPolicy { get; } =
        new(TimeSpan.FromHours(ClaimYellowHours), TimeSpan.FromHours(ClaimRedHours));

    private static readonly string[] DateFormats =
    [
        "dd/MM/yyyy HH:mm:ss",
        "dd/MM/yyyy HH:mm",
        "dd/MM/yyyy",
        "d/M/yyyy HH:mm:ss",
        "d/M/yyyy HH:mm",
        "d/M/yyyy",
        "HH:mm:ss dd/MM/yyyy",
        "HH:mm dd/MM/yyyy",
        "yyyy-MM-dd HH:mm:ss",
        "yyyy-MM-dd HH:mm",
        "yyyy-MM-dd"
    ];

    public static bool IsOrderReceivedOrDone(string? status)
    {
        if (string.IsNullOrWhiteSpace(status)) return false;
        return status.Equals(ReceiveStatus.Received, StringComparison.OrdinalIgnoreCase)
            || status.Equals("Đã nhận", StringComparison.OrdinalIgnoreCase)
            || status.Equals(ReceiveStatus.NotNeeded, StringComparison.OrdinalIgnoreCase);
    }

    public static bool IsOrderPending(string? status)
    {
        if (IsOrderReceivedOrDone(status)) return false;
        if (string.Equals(status, ReceiveStatus.Lost, StringComparison.OrdinalIgnoreCase)) return false;
        if (string.Equals(status, "Hư hỏng", StringComparison.OrdinalIgnoreCase)) return false;
        return true;
    }

    public static DateTime? TryParseVietnamDateTime(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var trimmed = text.Trim();

        if (DateTime.TryParseExact(trimmed, DateFormats, CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out var exact))
        {
            return exact;
        }

        if (DateTime.TryParse(trimmed, CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out var parsed))
        {
            return parsed;
        }

        return null;
    }

    public static AlertLevel EvaluateOrder(Order order, DateTime now, AlertPolicy? policy = null)
    {
        var activePolicy = policy ?? MainPolicy;
        if (IsOrderReceivedOrDone(order.Status))
        {
            return AlertLevel.Done;
        }

        if (string.Equals(order.Status, ReceiveStatus.Lost, StringComparison.OrdinalIgnoreCase)
            || string.Equals(order.Status, "Hư hỏng", StringComparison.OrdinalIgnoreCase))
        {
            return AlertLevel.None;
        }

        return activePolicy.Evaluate(AlertAnchor(order), received: false, now);
    }

    /// <summary>
    /// Mốc bắt đầu tính cảnh báo. 02/12/2026 (chủ dự án): đơn hủy Shopee KHÔNG có giờ về shop
    /// -> tính từ lúc xác nhận hủy (trường ngày hủy/yêu cầu = ReturnDate). Loại khác: giờ hàng về shop.
    /// </summary>
    public static DateTime? AlertAnchor(Order order)
    {
        var arrived = TryParseVietnamDateTime(order.ReturnedAt);
        if (arrived is not null) return arrived;
        // 06/12/2026: đơn Shopee nạp từ app cũ để giờ về shop trong dữ liệu gốc (rawDetails.returnSuccessTime), cột returnedAt trống
        // -> trước đây không tính Vàng/Đỏ. Đọc như điện thoại (PhoneSnapshot.ArrivedAt), gồm cả kiểu "giờ trước ngày" của Salework.
        var raw = QuanLyHangHoan.Data.Sync.PhoneSnapshot.ArrivedAt(order);
        if (raw is not null) return raw;
        return IsCancelledOrder(order) ? TryParseVietnamDateTime(order.ReturnDate) : null;
    }

    /// <summary>
    /// Giờ hàng về shop để HIỂN THỊ (12/12/2026): cột returnedAt; trống thì lấy giờ "hoàn trả thành công" sàn ghi trong dữ liệu gốc
    /// (đơn Shopee nạp từ Sheet chỉ có giờ này) -> trước đây chi tiết đơn báo "Chưa có" dù Sheet có giờ về shop.
    /// </summary>
    public static string ArrivedText(Order order)
    {
        if (!string.IsNullOrWhiteSpace(order.ReturnedAt)) return order.ReturnedAt.Trim();
        var raw = QuanLyHangHoan.Data.Sync.PhoneSnapshot.ArrivedAt(order);
        return raw is { } d ? d.ToString("dd/MM/yyyy HH:mm", System.Globalization.CultureInfo.InvariantCulture) : string.Empty;
    }

    public static bool IsCancelledOrder(Order order) =>
        string.Equals((order.OrderType ?? string.Empty).Trim(), "Đơn hủy", StringComparison.OrdinalIgnoreCase)
        || string.Equals((order.OrderType ?? string.Empty).Trim(), "Đơn huỷ", StringComparison.OrdinalIgnoreCase);

    public static string NormalizeForSearch(string? input)
    {
        if (string.IsNullOrWhiteSpace(input)) return string.Empty;

        var normalized = input.Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder(normalized.Length);
        foreach (var ch in normalized)
        {
            var category = CharUnicodeInfo.GetUnicodeCategory(ch);
            if (category == UnicodeCategory.NonSpacingMark) continue;

            sb.Append(ch switch
            {
                'đ' or 'Đ' => 'd',
                _ => char.ToLowerInvariant(ch)
            });
        }

        return sb.ToString();
    }
}
