namespace QuanLyHangHoan.Core.Models;

/// <summary>Hàng có vấn đề khi mở kiện (27/12/2026). Trùng danh sách `DEFECTS` của cloud và `CloudOps.defects` của iPhone.</summary>
public static class ProblemKinds
{
    public const string Wrong = "Sai hàng", Missing = "Thiếu hàng", Torn = "Rách", Dirty = "Bẩn", Empty = "Túi rỗng";
    public static readonly string[] All = { Wrong, Missing, Torn, Dirty, Empty };
}

/// <summary>
/// Soạn sẵn nội dung khiếu nại gửi sàn theo mẫu của chủ dự án (29/12/2026): một đoạn, DƯỚI 500 ký tự.
/// Chỉ dùng mã đơn, sản phẩm, giờ; KHÔNG có thông tin khách. Cùng câu chữ với iPhone `ComplaintDraft`.
/// </summary>
public static class ComplaintDraft
{
    public const int MaxLength = 499;
    /// <summary>Đã nhận kiện nhưng chưa chọn loại lỗi.</summary>
    public const string Unspecified = "Có vấn đề";

    /// <param name="problem">Loại lỗi; rỗng = kho chưa nhận được kiện.</param>
    /// <param name="shippedAt">Lúc khách gửi trả; có thì hiểu là sàn CHƯA giao tới shop (không được viết "sàn báo đã về").</param>
    public static string Build(string orderId, string track, string platform, string products, string problem, string note, string arrivedAt, string shippedAt = "")
    {
        orderId = orderId.Trim(); track = track.Trim(); products = products.Trim(); note = note.Trim().TrimEnd('.');
        var market = platform.Trim() is "" or OffPlatform.Name ? "bên vận chuyển" : platform.Trim();
        var head = orderId.Length == 0 ? $"Đơn mã hoàn {track}" : $"Đơn {orderId}" + (track.Length > 0 && track != orderId ? $" (mã hoàn {track})" : "");
        var what = problem switch
        {
            "" when shippedAt.Trim().Length > 0 => $"khách đã gửi trả hàng lúc {shippedAt.Trim()} nhưng tới nay shop chưa nhận được kiện này",
            "" => $"{market} báo kiện hoàn đã về shop{(arrivedAt.Trim().Length > 0 ? " lúc " + arrivedAt.Trim() : "")} nhưng shop chưa nhận được kiện này",
            ProblemKinds.Wrong => "kiện hoàn nguyên niêm phong bị tráo thành 1 sản phẩm khác",
            ProblemKinds.Missing => "kiện hoàn bị thiếu hàng so với đơn",
            ProblemKinds.Torn => "sản phẩm hoàn về bị rách, không bán lại được",
            ProblemKinds.Dirty => "sản phẩm hoàn về bị bẩn, không bán lại được",
            ProblemKinds.Empty => "kiện hoàn là túi rỗng, không có sản phẩm bên trong",
            ClaimReasons.Used => "sản phẩm hoàn về đã qua sử dụng, không bán lại được",
            ClaimReasons.Refunded => $"{(shippedAt.Trim().Length > 0 ? $"khách đã gửi trả hàng lúc {shippedAt.Trim()}, " : "")}{market} đã hoàn tiền cho khách nhưng tới nay shop chưa nhận được hàng trả",
            ClaimReasons.Delivered => $"{market} báo kiện hoàn đã về shop{(arrivedAt.Trim().Length > 0 ? " lúc " + arrivedAt.Trim() : "")} nhưng shop chưa nhận được kiện này",
            ClaimReasons.Lost => "kiện hoàn bị thất lạc, tới nay shop chưa nhận được",
            _ => "kiện hoàn về có vấn đề",
        };
        var opened = problem.Length > 0 && !ClaimReasons.NotReceived.Contains(problem);
        var ask = opened ? $"Đề nghị {market} kiểm tra và bồi hoàn cho shop." : $"Đề nghị {market} kiểm tra hành trình kiện hàng và bồi hoàn cho shop.";
        string Text(string p, string n) => ($"{head}: Khách đặt {(p.Length > 0 ? p : "hàng")}{(opened ? " nhưng " : ", ")}{what}. {(n.Length > 0 ? n + ". " : "")}{ask}").Normalize();
        // dài quá: rút tên sản phẩm trước (đơn nhiều món), rồi mới rút phần ghi thêm
        var over = Text(products, note).Length - MaxLength;
        if (over > 0) products = Shorten(products, Math.Max(120, products.Length - over));
        over = Text(products, note).Length - MaxLength;
        if (over > 0) note = Shorten(note, note.Length - over);
        return Shorten(Text(products, note), MaxLength);
    }

    private static string Shorten(string s, int max)
    {
        if (s.Length <= max) return s;
        if (max < 2) return "";
        var part = s[..(max - 1)];
        var space = part.LastIndexOf(' ');
        return (space > max / 2 ? part[..space] : part).TrimEnd(' ', ',', ';') + "…";
    }
}
