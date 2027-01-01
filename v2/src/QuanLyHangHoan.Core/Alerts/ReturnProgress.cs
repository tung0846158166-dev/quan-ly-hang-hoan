using System.Globalization;
using System.Text.Json;

namespace QuanLyHangHoan.Core.Alerts;

/// <summary>
/// Đường đi của kiện TikTok khách trả (chủ dự án duyệt 01/01/2027). Cloud đọc lịch sử từng bước trên Salework rồi ghi sẵn các mốc và hạn khiếu nại
/// theo quy định TikTok Shop VN (`returnProgress` ở cloud); app chỉ hiện và nhắc. Cùng câu chữ với iPhone `ReturnProgress`.
/// </summary>
/// <param name="ClaimFrom">Từ lúc này mới khiếu nại được; null = khách chưa gửi.</param>
/// <param name="Delivered">Sàn báo ĐÃ GIAO tới shop (false = quá lâu chưa giao).</param>
public sealed record ReturnProgress(DateTime? Accepted, DateTime? Shipped, DateTime? Refunded, DateTime? ClaimFrom, DateTime? ClaimTo, bool Delivered)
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
            return new(T("rtAccepted"), T("rtShipped"), T("rtRefunded"), T("claimFrom"), T("claimTo"), S("claimWhy") == "delivered");
        }
        catch (JsonException) { return None; }
    }

    public bool ClaimReached(DateTime now) => ClaimFrom is { } f && ClaimTo is not null && now >= f;

    /// <summary>Một dòng cho chi tiết đơn; rỗng = không có gì để nói. <paramref name="Urgent"/> = cần làm ngay.</summary>
    public (string Text, bool Urgent) Describe(bool pending, DateTime? receivedAt, bool hasComplaint, DateTime now)
    {
        if (!pending)
        {
            if (Shipped is null || hasComplaint || receivedAt is not { } got) return ("", false);
            var until = got.AddDays(Refunded is null ? 2 : 7);
            return now < until ? ($"Hàng đã về: mở kiện kiểm tra, còn {ClaimWindow.Words(until - now)} để {(Refunded is null ? "từ chối" : "khiếu nại")}.", true) : ("", false);
        }
        if (Shipped is not { } shipped)
        {
            if (Accepted is not { } ok) return ("", false);
            var day = (int)(now - ok).TotalDays + 1;
            return (day <= ShipDays ? $"Sàn chấp nhận trả hàng {ok:dd'/'MM}, khách chưa gửi (ngày {Math.Max(1, day)}/{ShipDays})."
                : $"Sàn chấp nhận trả hàng {ok:dd'/'MM}, khách chưa gửi sau {day - 1} ngày. Quá {ShipDays} ngày thì sàn đóng yêu cầu, khách không được hoàn tiền.", false);
        }
        if (hasComplaint) return ($"Khách gửi {shipped:dd'/'MM}, kho chưa nhận.", false);
        if (ClaimFrom is not { } from || ClaimTo is not { } to) return ($"Khách gửi {shipped:dd'/'MM}, đang về.", false);
        var what = Delivered ? $"Sàn báo đã giao {from:dd'/'MM} mà kho chưa quét nhận." : $"Khách gửi {shipped:dd'/'MM}, quá {Math.Round((from - shipped).TotalDays):0} ngày chưa giao tới shop.";
        if (now >= to) return ($"{what} Đã hết hạn khiếu nại từ {to:dd'/'MM}.", false);
        if (now >= from)
            return ($"{what} {(Delivered ? "Tìm trong kho trước, không thấy thì khiếu nại" : "Khiếu nại")} \"không nhận được hàng trả\" trước {to:HH:mm dd'/'MM} (còn {ClaimWindow.Words(to - now)}).", true);
        var gone = (int)(now - shipped).TotalDays;
        return (gone >= SlowDays ? $"Khách gửi {shipped:dd'/'MM}, {gone} ngày chưa về, lâu hơn bình thường. Từ {from:dd'/'MM} thì khiếu nại được."
            : $"Khách gửi {shipped:dd'/'MM}, đang về (ngày {Math.Max(1, gone + 1)}). Tới {from:dd'/'MM} chưa về thì khiếu nại được.", false);
    }
}
