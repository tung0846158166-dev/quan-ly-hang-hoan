namespace QuanLyHangHoan.Core.Models;

/// <summary>
/// Lý do khiếu nại chọn nhanh (chủ dự án 02/01/2027): bấm một nút là xong, vẫn gõ thêm được. Lưu dạng "lý do" hoặc "lý do: ghi thêm".
/// Cùng danh sách và quy tắc với iPhone `ClaimReasons`.
/// </summary>
public static class ClaimReasons
{
    public const string Refunded = "Hoàn tiền chưa trả hàng", Delivered = "Sàn báo đã giao chưa về kho", Lost = "Mất kiện", Used = "Đã qua sử dụng";
    public static readonly string[] NotReceived = { Refunded, Delivered, Lost };
    public static readonly string[] Opened = { ProblemKinds.Wrong, ProblemKinds.Missing, ProblemKinds.Torn, ProblemKinds.Dirty, ProblemKinds.Empty, Used };
    public static readonly string[] Success = { "Sàn đền đủ tiền", "Sàn đền một phần", "Đã tìm thấy hàng" };
    public static readonly string[] Failed = { "Sàn từ chối", "Thiếu bằng chứng", "Hết hạn khiếu nại" };

    /// <summary>Các nút cho một lần khiếu nại; kiện đã nhận thì lý do "mở kiện thấy" lên trước.</summary>
    public static IReadOnlyList<string> ForClaim(bool received) => received ? [.. Opened, .. NotReceived] : [.. NotReceived, .. Opened];

    public static IReadOnlyList<string> ForStatus(string status, bool received) =>
        status == ComplaintStatuses.Success ? Success : status == ComplaintStatuses.Failed ? Failed : ForClaim(received);

    /// <summary>Tách "lý do: ghi thêm"; không bắt đầu bằng lý do có sẵn thì Reason rỗng.</summary>
    public static (string Reason, string Extra) Split(string? text, IEnumerable<string>? options = null)
    {
        var t = (text ?? "").Trim();
        foreach (var r in options ?? [.. Opened, .. NotReceived])
        {
            if (t == r) return (r, "");
            if (t.StartsWith(r + ":", StringComparison.Ordinal)) return (r, t[(r.Length + 1)..].Trim());
        }
        return ("", t);
    }

    /// <summary>Bấm một nút: đổi lý do, giữ chữ đã gõ thêm; bấm lại nút đang chọn thì bỏ.</summary>
    public static string Pick(string? text, string reason, IEnumerable<string> options)
    {
        var (old, extra) = Split(text, options);
        return old == reason ? extra : extra.Length == 0 ? reason : $"{reason}: {extra}";
    }

    /// <summary>Lý do hợp nhất với kiện chưa về kho, chọn sẵn để bấm một lần là xong.</summary>
    public static string Suggest(bool shippedKnown, bool delivered, bool refunded) =>
        !shippedKnown || delivered ? Delivered : refunded ? Refunded : Lost;
}
