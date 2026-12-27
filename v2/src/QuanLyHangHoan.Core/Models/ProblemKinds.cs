namespace QuanLyHangHoan.Core.Models;

/// <summary>Hàng có vấn đề khi mở kiện (27/12/2026). Trùng danh sách `DEFECTS` của cloud và `CloudOps.defects` của iPhone.</summary>
public static class ProblemKinds
{
    public const string Wrong = "Sai hàng", Missing = "Thiếu hàng", Torn = "Rách", Dirty = "Bẩn", Empty = "Túi rỗng";
    public static readonly string[] All = { Wrong, Missing, Torn, Dirty, Empty };
}

/// <summary>Soạn sẵn nội dung khiếu nại gửi sàn. Chỉ dùng mã đơn, sản phẩm, giờ; KHÔNG có thông tin khách. Cùng câu chữ với iPhone `ComplaintDraft`.</summary>
public static class ComplaintDraft
{
    /// <param name="problem">Loại lỗi; rỗng = kho chưa nhận được kiện.</param>
    public static string Build(string orderId, string track, string products, string problem, string note, string arrivedAt, string receivedAt)
    {
        var what = problem switch
        {
            "" => "Sàn báo kiện hàng hoàn đã về shop nhưng shop chưa nhận được kiện này.",
            ProblemKinds.Wrong => "Shop mở kiện hàng hoàn và thấy sai hàng: sản phẩm trong kiện không đúng với đơn.",
            ProblemKinds.Missing => "Shop mở kiện hàng hoàn và thấy thiếu hàng so với đơn.",
            ProblemKinds.Torn => "Shop mở kiện hàng hoàn và thấy sản phẩm bị rách.",
            ProblemKinds.Dirty => "Shop mở kiện hàng hoàn và thấy sản phẩm bị bẩn.",
            ProblemKinds.Empty => "Shop mở kiện hàng hoàn và thấy túi rỗng, không có sản phẩm bên trong.",
            _ => "Shop mở kiện hàng hoàn và thấy hàng có vấn đề: " + problem + ".",
        };
        var lines = new List<string> { what };
        void Add(string label, string value) { if (value.Trim().Length > 0) lines.Add($"- {label}: {value.Trim()}"); }
        Add("Mã đơn hàng", orderId);
        Add("Mã vận đơn", track);
        Add("Sản phẩm trên đơn", products);
        Add("Sàn báo hàng về lúc", arrivedAt);
        if (problem.Length > 0) Add("Shop nhận kiện lúc", receivedAt);
        Add("Chi tiết", note);
        lines.Add(problem.Length > 0 ? "Shop gửi kèm ảnh chụp kiện hàng. Nhờ sàn kiểm tra và bồi thường cho shop." : "Nhờ sàn kiểm tra hành trình kiện hàng và bồi thường cho shop nếu kiện thất lạc.");
        return string.Join("\n", lines);
    }
}
