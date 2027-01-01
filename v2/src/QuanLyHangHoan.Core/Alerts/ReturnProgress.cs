using System.Globalization;
using System.Text.Json;

namespace QuanLyHangHoan.Core.Alerts;

/// <summary>
/// Đường đi của kiện TikTok khách trả (chủ dự án duyệt 01/01/2027). Cloud đọc lịch sử từng bước trên Salework rồi ghi sẵn các mốc và hạn khiếu nại
/// theo quy định TikTok Shop VN (`returnProgress` ở cloud); app chỉ hiện và nhắc. Cùng câu chữ với iPhone `ReturnProgress`.
/// </summary>
/// <param name="ClaimFrom">Từ lúc này mới khiếu nại được; null = khách chưa gửi.</param>
/// <param name="ClaimTo">Lúc muộn nhất theo quy định, tính từ lịch sử đơn; hạn đúng chỉ có trên Seller Center nên app luôn nhắc theo <see cref="LastDay"/>.</param>
/// <param name="Reviewed">Đơn cần shop duyệt đã giao, quá 2 ngày không từ chối: sàn đã tự duyệt, quy định không ghi hạn khiếu nại.</param>
/// <param name="Delivered">Sàn báo ĐÃ GIAO tới shop (false = quá lâu chưa giao).</param>
public sealed record ReturnProgress(DateTime? Accepted, DateTime? Shipped, DateTime? Refunded, DateTime? ClaimFrom, DateTime? ClaimTo, bool Delivered, bool Reviewed = false)
{
    public static readonly ReturnProgress None = new(null, null, null, null, null, false);
    /// <summary>Quá ngần ấy ngày chưa về là lâu hơn bình thường (1.700 kiện thật: lâu nhất 8 ngày).</summary>
    public const int SlowDays = 7;
    /// <summary>Khách có 10 ngày để gửi hàng kể từ lúc được chấp nhận.</summary>
    public const int ShipDays = 10;

    public static ReturnProgress Parse(string? extraJson)
    {
        if (extraJson is null || !extraJson.Contains("\"rtAccepted\"", StringComparison.Ordinal) && !extraJson.Contains("\"rtShipped\"", StringComparison.Ordinal)) return None;
        try
        {
            using var doc = JsonDocument.Parse(extraJson);
            string S(string k) => doc.RootElement.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
            DateTime? T(string k) => DateTime.TryParseExact(S(k), "dd/MM/yyyy HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d : null;
            return new(T("rtAccepted"), T("rtShipped"), T("rtRefunded"), T("claimFrom"), T("claimTo"), S("claimWhy") == "delivered", S("claimWhy") == "reviewed");
        }
        catch (JsonException) { return None; }
    }

    public bool ClaimReached(DateTime now) => Reviewed || ClaimFrom is { } f && ClaimTo is not null && now >= f;

    /// <summary>Ngày nên khiếu nại xong: sớm hơn hạn muộn nhất MỘT ngày, vì sàn đếm theo ngày lịch và mốc giao chỉ suy ra được (02/01/2027).</summary>
    public DateTime? LastDay => ClaimTo is { } to ? LastDayOf(to) : null;
    private static DateTime LastDayOf(DateTime to) => to.Date.AddDays(-1);
    public const string Estimate = "hạn dự kiến, hạn đúng xem trên Seller Center";
    private static string By(DateTime last, DateTime now) => (now.Date < last ? $"trước hết ngày {last:dd'/'MM}" : "NGAY HÔM NAY") + $" ({Estimate})";

    /// <summary>Chữ ngắn cho cột "Hạn khiếu nại" và ô hạn; không đếm giờ vì hạn là dự kiến.</summary>
    public static string DueText(DateTime claimTo, DateTime now) =>
        now >= claimTo ? $"Dự kiến hết {claimTo:dd'/'MM}" : now.Date < LastDayOf(claimTo) ? $"Đến {LastDayOf(claimTo):dd'/'MM} (dự kiến)" : "Làm ngay hôm nay";

    /// <summary>Một dòng cho chi tiết đơn; rỗng = không có gì để nói. <paramref name="Urgent"/> = cần làm ngay.</summary>
    public (string Text, bool Urgent) Describe(bool pending, DateTime? receivedAt, bool hasComplaint, DateTime now)
    {
        if (!pending)
        {
            if (Shipped is null || hasComplaint || receivedAt is not { } got) return ("", false);
            if (Reviewed) return ("", false);
            if (Refunded is null)
                return now < got.AddDays(2) ? ("Hàng đã về: mở kiện kiểm tra ngay, loại đơn này sàn chỉ cho 2 ngày từ lúc giao để từ chối.", true) : ("", false);
            var until = got.AddDays(7);
            if (Delivered && ClaimTo < until) until = ClaimTo.Value;
            return now < until ? ($"Hàng đã về: mở kiện kiểm tra, có vấn đề thì khiếu nại {By(LastDayOf(until), now)}.", true) : ("", false);
        }
        if (Shipped is not { } shipped)
        {
            if (Accepted is not { } ok) return ("", false);
            var day = (int)(now - ok).TotalDays + 1;
            return (day <= ShipDays ? $"Sàn chấp nhận trả hàng {ok:dd'/'MM}, khách chưa gửi (ngày {Math.Max(1, day)}/{ShipDays})."
                : $"Sàn chấp nhận trả hàng {ok:dd'/'MM}, khách chưa gửi sau {day - 1} ngày. Quá {ShipDays} ngày thì sàn đóng yêu cầu, khách không được hoàn tiền.", false);
        }
        if (hasComplaint) return ($"Khách gửi {shipped:dd'/'MM}, kho chưa nhận.", false);
        if (Reviewed)
            return ("Sàn báo đã giao mà kho chưa quét nhận. Loại đơn này shop chỉ có 2 ngày để từ chối, sàn đã tự duyệt. Tìm trong kho ngay; không thấy thì vào Seller Center xem còn nút Khiếu nại không.", true);
        if (ClaimFrom is not { } from || ClaimTo is not { } to) return ($"Khách gửi {shipped:dd'/'MM}, đang về.", false);
        var sent = (Accepted is { } yes ? $"Sàn duyệt trả {yes:dd'/'MM}, khách gửi " : "Khách gửi ") + shipped.ToString("dd'/'MM", CultureInfo.InvariantCulture);
        var late = $"quá {Math.Round((from - shipped).TotalDays):0} ngày chưa giao tới shop";
        var what = Delivered ? $"Sàn báo đã giao khoảng {from:dd'/'MM} mà kho chưa quét nhận."
            : Refunded is not { } paid ? $"{sent}, {late}." : paid < from.AddHours(-1) ? $"{sent} và được hoàn tiền trước, {late}." : $"{sent}, {late} nên sàn hoàn tiền {paid:dd'/'MM}.";
        if (now >= to) return ($"{what} Hạn khiếu nại dự kiến đã qua {to:dd'/'MM}; vào Seller Center xem còn nút Khiếu nại không.", false);
        if (now >= from)
            return ($"{what} {(Delivered ? "Tìm trong kho trước, không thấy thì khiếu nại" : "Khiếu nại")} \"không nhận được hàng trả\" {By(LastDayOf(to), now)}.", true);
        var gone = (int)(now - shipped).TotalDays;
        return (gone >= SlowDays ? $"Khách gửi {shipped:dd'/'MM}, {gone} ngày chưa về, lâu hơn bình thường. Từ {from:dd'/'MM} thì khiếu nại được."
            : $"Khách gửi {shipped:dd'/'MM}, đang về (ngày {Math.Max(1, gone + 1)}). Tới {from:dd'/'MM} chưa về thì khiếu nại được.", false);
    }
}
