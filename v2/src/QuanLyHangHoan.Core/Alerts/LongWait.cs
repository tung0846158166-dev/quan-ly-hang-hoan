using QuanLyHangHoan.Core.Models;

namespace QuanLyHangHoan.Core.Alerts;

/// <summary>
/// Kiện chờ quá lâu (chủ dự án 27/12/2026, dữ liệu thật: 98% đơn hủy có hàng về thì về trong 16 ngày; hàng hoàn sàn báo đã về mà quá 7 ngày chưa quét là bất thường).
/// Chỉ LỌC để người dùng kiểm tra, không tự đổi trạng thái.
/// </summary>
public static class LongWait
{
    public const int SuspectLostDays = 7;
    public const int OldCancelDays = 16;

    /// <summary>Nghi thất lạc: hàng hoàn sàn báo đã về trên 7 ngày, hoặc sàn đã hoàn tiền cho khách từ lâu (cloud đánh dấu, 31/12/2026), mà kho chưa nhận.</summary>
    public static bool IsSuspectLost(bool pending, bool cancelled, DateTime? arrivedAt, DateTime now, bool refunded = false) =>
        pending && !cancelled && (refunded || arrivedAt is { } a && (now - a).TotalDays > SuspectLostDays);

    /// <summary>Đơn hủy chờ quá 16 ngày: gần như chắc chắn không còn hàng về.</summary>
    public static bool IsOldCancel(bool pending, bool cancelled, DateTime? cancelledAt, DateTime now) =>
        pending && cancelled && cancelledAt is { } a && (now - a).TotalDays > OldCancelDays;
}
