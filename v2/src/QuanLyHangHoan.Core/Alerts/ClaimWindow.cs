namespace QuanLyHangHoan.Core.Alerts;

/// <summary>
/// Hạn khiếu nại (chủ dự án 27/12/2026): sàn cho 2 NGÀY kể từ lúc hàng về shop. Khác mốc nhắc quét vàng 12 giờ / đỏ 24 giờ (giữ nguyên).
/// Script Sheet cũ ghi sẵn hạn = giờ về + 24 giờ, nên có giờ về thì luôn tính lại ở đây. Cùng quy tắc với iPhone `ClaimWindow`.
/// </summary>
public static class ClaimWindow
{
    public static readonly TimeSpan Length = TimeSpan.FromDays(2);

    public static DateTime DueAt(DateTime arrivedAt) => arrivedAt + Length;

    /// <summary>Đơn "Cần khiếu nại": sàn báo hàng hoàn đã về, kho chưa quét nhận, chưa khiếu nại. Không gồm đơn hủy và đơn ngoài sàn.</summary>
    public static bool Needs(bool pending, bool cancelled, bool offPlatform, bool hasComplaint, DateTime? arrivedAt) =>
        pending && !cancelled && !offPlatform && !hasComplaint && arrivedAt is not null;

    /// <summary>
    /// Hạn chót của đơn đang cần khiếu nại; null = chưa cần. Kiện TikTok khách trả có mốc riêng theo quy định của sàn (01/01/2027, <see cref="ReturnProgress"/>),
    /// còn lại là 2 ngày từ lúc hàng về.
    /// </summary>
    public static DateTime? DueOf(bool pending, bool cancelled, bool offPlatform, bool hasComplaint, DateTime? arrivedAt, ReturnProgress progress, DateTime now)
    {
        if (!pending || cancelled || offPlatform || hasComplaint) return null;
        if (progress.ClaimTo is { } to) return progress.ClaimReached(now) ? to : null;
        return arrivedAt is { } a ? DueAt(a) : null;
    }

    public static bool IsOpen(DateTime arrivedAt, DateTime now) => now < DueAt(arrivedAt);

    /// <summary>"Còn 9 giờ" / "Còn 1 ngày 3 giờ" / "Còn 40 phút" / "Hết hạn 3 ngày".</summary>
    public static string LeftText(DateTime arrivedAt, DateTime now) => LeftUntil(DueAt(arrivedAt), now);

    public static string LeftUntil(DateTime due, DateTime now)
    {
        var left = due - now;
        return left > TimeSpan.Zero ? "Còn " + Words(left) : "Hết hạn " + Words(-left);
    }

    internal static string Words(TimeSpan t) =>
        t.TotalDays >= 1 ? (t.Hours == 0 ? $"{(int)t.TotalDays} ngày" : $"{(int)t.TotalDays} ngày {t.Hours} giờ")
        : t.TotalHours >= 1 ? $"{(int)t.TotalHours} giờ" : $"{Math.Max(1, (int)t.TotalMinutes)} phút";

    /// <summary>Còn hạn lên trước (gấp nhất trên cùng), rồi tới hết hạn (vừa hết hạn trước).</summary>
    public static int CompareDue(DateTime a, DateTime b, DateTime now)
    {
        bool oa = now < a, ob = now < b;
        if (oa != ob) return oa ? -1 : 1;
        return oa ? a.CompareTo(b) : b.CompareTo(a);
    }
}
