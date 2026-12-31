namespace QuanLyHangHoan.App.ViewModels;

/// <summary>Một bước trên dải hành trình của kiện (Giao đi → Yêu cầu hoàn → Về shop → Nhận kho).</summary>
public sealed record JourneyStep(string Label, string Date, bool Done, bool IsLast);

/// <summary>Một dòng thông tin thêm (chỉ hiện ô có dữ liệu).</summary>
public sealed record InfoRow(string Label, string Value);

/// <summary>
/// Chi tiết đơn gọn hơn (02/12/2026, chủ dự án: "rối, chưa gọn, chưa thông minh"):
/// dải hành trình theo bước, chỉ liệt kê mã/thông tin CÓ giá trị (bỏ các ô "—"), màu trạng thái để nhìn là hiểu.
/// </summary>
public sealed partial class OrderDetailViewModel
{
    private static bool Has(string? s) => !string.IsNullOrWhiteSpace(s) && s.Trim() != "—" && s.Trim() != "-";

    public IReadOnlyList<JourneyStep> Journey
    {
        get
        {
            var steps = new List<(string, string)>
            {
                ("Giao đi", ShipDate),
                ("Khách yêu cầu hoàn", ReturnDate),
                ("Hàng về shop", ReturnedAt),
                ("Nhận vào kho", RecvDate),
            };
            return steps.Select((s, i) => new JourneyStep(s.Item1, Has(s.Item2) ? s.Item2 : "Chưa có", Has(s.Item2), i == steps.Count - 1)).ToList();
        }
    }

    /// <summary>Chỉ các mã có giá trị.</summary>
    public IReadOnlyList<OrderCodeRow> CodeRowsCompact => CodeRows.Where(r => Has(r.DisplayValue)).ToList();

    public IReadOnlyList<InfoRow> InfoRows
    {
        get
        {
            var list = new List<InfoRow>();
            void Add(string l, string? v) { if (Has(v)) list.Add(new InfoRow(l, v!.Trim())); }
            Add("Loại đơn", OrderType);
            Add("Trạng thái trên sàn", PlatformStatus);
            Add("Đơn vị vận chuyển", Carrier);
            Add("ĐVVC giao đi", ForwardCarrier);
            Add("ĐVVC hoàn về", ReturnCarrier);
            Add("Đặt trước", PreOrder);
            Add("Người đóng gói", PackedText);
            Add("Sàn hoàn tiền cho khách", _order.RefundedAt);
            Add("Hạn khiếu nại", Deadline);
            Add("Tuần nhập", ImportWeek);
            Add("Giờ nhập", ImportedAt);
            return list;
        }
    }

    public bool HasNoteText => Has(Note);
    public bool HasBuyerNoteText => Has(BuyerNote);
    public bool HasUserNoteText => Has(UserNote);
    public bool HasAnyNote => HasNoteText || HasBuyerNoteText || HasUserNoteText;

    /// <summary>Màu nhãn trạng thái nhận kho: xanh đã nhận, đỏ/vàng theo cảnh báo, xám còn lại.</summary>
    public string StatusAccentHex =>
        HeaderStatus.Contains("trả", StringComparison.OrdinalIgnoreCase) && !HeaderStatus.Contains("Chưa", StringComparison.OrdinalIgnoreCase) ? "#10B981"
        : AlertLevel.ToString() == "Red" ? "#EF4444"
        : AlertLevel.ToString() == "Yellow" ? "#F59E0B"
        : "#64748B";
}
