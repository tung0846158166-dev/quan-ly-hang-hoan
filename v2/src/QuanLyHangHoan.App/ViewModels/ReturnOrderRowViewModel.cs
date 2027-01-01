using System.Globalization;
using QuanLyHangHoan.App.Services;
using QuanLyHangHoan.Core.Alerts;
using QuanLyHangHoan.Core.Models;

namespace QuanLyHangHoan.App.ViewModels;

/// <summary>
/// Bản chiếu đọc nhanh cho từng dòng trên DataGrid (tính sẵn AlertLevel, chuỗi tìm kiếm không dấu, định dạng hiển thị)
/// giúp lọc & cuộn 50.000 dòng mượt mà không giật UI.
/// </summary>
public sealed class ReturnOrderRowViewModel
{
    private static readonly CultureInfo ViCulture = CultureInfo.GetCultureInfo("vi-VN");

    /// <summary>Dấu nội dung đơn lúc dựng dòng: nạp lại mà đơn không đổi thì DÙNG LẠI dòng cũ (bảng không vẽ lại, giữ chỗ cuộn/dòng chọn).</summary>
    public string Fingerprint { get; }
    /// <summary>Lúc dựng (cảnh báo vàng/đỏ tính theo giờ: dòng dùng lại tối đa vài phút rồi dựng mới).</summary>
    public DateTime BuiltAt { get; }

    /// <summary>Dấu nội dung đơn (mọi trường bảng hiển thị/lọc).</summary>
    public static string FingerprintOf(Order o)
    {
        var sb = new System.Text.StringBuilder(256);
        void A(string? v) { sb.Append(v).Append('\u001f'); }
        A(o.Id); A(o.OrderId); A(o.ReturnOrderId); A(o.Track); A(o.ReturnTrack); A(o.AltTrack); A(o.ForwardTrack); A(string.Join(",", o.TrackingCodes));
        A(o.Platform); A(o.OrderType); A(o.PlatformStatus); A(o.PreOrder); A(o.Status); A(o.Carrier); A(o.ShipDate); A(o.ReturnDate); A(o.RecvDate);
        A(o.ReturnedAt); A(o.Deadline); A(o.Price.ToString(CultureInfo.InvariantCulture)); A(o.Note); A(o.BuyerNote); A(o.UserNote); A(o.ImportWeek);
        A(o.ImportedAt); A(o.IsWatchlist ? "1" : "0"); A(o.WatchlistReason); A(o.ComplaintStatus); A(o.ComplaintAt); A(o.ComplaintNote); A(o.IsPartialReturn ? "1" : "0"); A(o.PhotoId); A(o.Defect); A(o.PackedText); A(o.RefundedAt); A(o.Progress.ToString());
        if (o.Siblings.Count > 0) { A(ItemDisplay.Chip(o)); foreach (var l in ItemDisplay.Build(o)) A(l.Tag); }   // kiện kia vừa nhận: dòng này phải dựng lại
        foreach (var i in o.Items) { A(i.Product); A(i.Color); A(i.Size); A(i.Qty.ToString(CultureInfo.InvariantCulture)); A(i.ReturnedQty.ToString(CultureInfo.InvariantCulture)); A(i.Sku); }
        return sb.ToString();
    }

    public ReturnOrderRowViewModel(Order source, int stt, DateTime now, AlertPolicy? policy = null, string? fingerprint = null)
    {
        Source = source;
        Stt = stt;
        Fingerprint = fingerprint ?? FingerprintOf(source);
        BuiltAt = now;
        ArrivedAtDate = AlertThresholds.AlertAnchor(source);   // đơn hủy: giờ xác nhận hủy
        ShipDateParsed = AlertThresholds.TryParseVietnamDateTime(source.ShipDate);
        ReturnDateParsed = AlertThresholds.TryParseVietnamDateTime(source.ReturnDate);
        RecvDateParsed = AlertThresholds.TryParseVietnamDateTime(source.RecvDate);
        ImportedAtParsed = AlertThresholds.TryParseVietnamDateTime(source.ImportedAt);
        AlertLevel = AlertThresholds.EvaluateOrder(source, now, policy);
        EvaluatedAt = now;

        if (ArrivedAtDate is not null && AlertLevel is AlertLevel.Safe or AlertLevel.Yellow or AlertLevel.Red)
        {
            var elapsed = now - ArrivedAtDate.Value;
            ElapsedHours = Math.Max(0, elapsed.TotalHours);
            ElapsedText = FormatElapsed(elapsed);
        }
        else
        {
            ElapsedHours = 0;
            ElapsedText = string.Empty;
        }

        AlertBadgeText = AlertLevel switch
        {
            AlertLevel.Red => $"🚨 Quá {AlertThresholds.RedHours:0}h ({ElapsedText})",
            AlertLevel.Yellow => $"⚠️ Quá {AlertThresholds.YellowHours:0}h ({ElapsedText})",
            AlertLevel.Safe => $"⏳ An toàn ({ElapsedText})",
            AlertLevel.Done => "✅ Đã xử lý",
            _ => "—"
        };

        AlertPriority = AlertLevel switch
        {
            AlertLevel.Red => 4,
            AlertLevel.Yellow => 3,
            AlertLevel.Safe => 2,
            AlertLevel.None => 1,
            AlertLevel.Done => 0,
            _ => 0
        };

        DisplayTracking = BuildTrackingDisplay(source);
        ItemsSummary = BuildItemsSummary(source);
        ItemLines = ItemDisplay.Build(source);
        PartialChip = ItemDisplay.Chip(source);
        ItemsTooltip = ItemDisplay.Tooltip(source);
        TotalQty = source.Items.Count > 0 ? source.Items.Sum(i => Math.Max(i.Qty, 0)) : 0;
        PriceFormatted = string.Format(ViCulture, "{0:N0} đ", source.Price);
        PhotoIndicator = string.IsNullOrWhiteSpace(source.PhotoId) ? "—" : "📷 Có ảnh";
        NoteDisplay = !string.IsNullOrWhiteSpace(source.UserNote)
            ? $"{source.UserNote} • {source.Note}".Trim(' ', '•')
            : source.Note;

        ItemsBlob = ItemDisplay.FilterBlob(ItemDisplay.ParcelItems(source));
        SearchBlob = AlertThresholds.NormalizeForSearch(
            $"{source.OrderId} {source.ReturnOrderId} {source.Track} {source.ReturnTrack} {source.ForwardTrack} {source.AltTrack} " +
            $"{source.Platform} {source.Carrier} {source.Status} {source.PlatformStatus} {(source.PackedBy.Length > 0 ? source.PlatformStatusText : "")} {source.OrderType} " +
            $"{ItemsSummary} {source.Note} {source.BuyerNote} {source.UserNote}");
    }

    public Order Source { get; }
    public int Stt { get; }

    public string OrderId => Source.OrderId;
    public string ReturnOrderId => Source.ReturnOrderId;
    public string Platform => Source.Platform;
    public string OrderType => Source.OrderType;
    public string PlatformStatus => Source.PlatformStatusText;
    public string Status => Source.Status;
    public string Carrier => Source.Carrier;
    public string ShipDate => Source.ShipDate;
    public string ReturnDate => Source.ReturnDate;
    public string ReturnedAt => AlertThresholds.ArrivedText(Source);
    /// <summary>Người và giờ quét đóng gói trên Salework.</summary>
    public string PackedText => Source.PackedText;
    public string RecvDate => Source.RecvDate;
    public decimal Price => Source.Price;
    public bool IsWatchlist => Source.IsWatchlist;
    /// <summary>Nhãn cột ⭐ (trống nếu không theo dõi) và lời nhắc khi rê chuột: lý do theo dõi.</summary>
    public string WatchMark => Source.IsWatchlist ? "⭐" : "";
    public string ComplaintMark => Source.ComplaintStatus.Length > 0 ? "⚖️" : "";
    public string ComplaintStatus => Source.ComplaintStatus;
    /// <summary>Lời nhắc khi rê chuột vào cột nhãn: lý do theo dõi + trạng thái khiếu nại.</summary>
    public string? WatchTooltip
    {
        get
        {
            var parts = new List<string>();
            if (Source.IsWatchlist) parts.Add("⭐ Đang theo dõi" + (string.IsNullOrWhiteSpace(Source.WatchlistReason) ? "" : ": " + Source.WatchlistReason.Trim()));
            if (Source.ComplaintStatus.Length > 0) parts.Add("⚖️ Khiếu nại: " + Source.ComplaintStatus + (Source.ComplaintNote.Length > 0 ? " — " + Source.ComplaintNote : ""));
            return parts.Count == 0 ? null : string.Join("\n", parts);
        }
    }
    public bool IsPartialReturn => Source.IsPartialReturn;

    public string DisplayTracking { get; }
    /// <summary>Cảnh báo nghi sàn đổi mã vận đơn (rỗng = không). Xem ReplacedTrackDetector.</summary>
    public string ReplacedHint { get; init; } = "";
    public bool HasReplacedHint => ReplacedHint.Length > 0;
    public string TrackingTooltip => HasReplacedHint ? DisplayTracking + Environment.NewLine + ReplacedHint : DisplayTracking;
    public string ItemsSummary { get; }
    public IReadOnlyList<ItemLine> ItemLines { get; }
    public string PartialChip { get; }
    public string ItemsTooltip { get; }
    public int TotalQty { get; }
    public string PriceFormatted { get; }
    public string PhotoId => Source.PhotoId;
    public bool HasPhoto => !string.IsNullOrWhiteSpace(Source.PhotoId);
    public string PhotoIndicator { get; }
    public string NoteDisplay { get; }

    public DateTime? ArrivedAtDate { get; }
    /// <summary>Lúc tính cảnh báo cho dòng này.</summary>
    public DateTime EvaluatedAt { get; }
    public DateTime? ShipDateParsed { get; }
    public DateTime? ReturnDateParsed { get; }
    /// <summary>Ngày nhận tại kho (cột RecvDate), dùng cho bộ lọc "Nhận kho từ/đến".</summary>
    public DateTime? RecvDateParsed { get; }
    /// <summary>Giờ nạp đơn (ISO của dữ liệu cũ hoặc giờ Việt Nam của đơn tạo mới).</summary>
    public DateTime? ImportedAtParsed { get; }
    /// <summary>Khóa "mới nạp": giờ nạp; đơn cũ không có giờ nạp thì dùng ngày hoàn, rồi ngày giao.</summary>
    public DateTime? NewestKey => ImportedAtParsed ?? ReturnDateParsed ?? ShipDateParsed;

    public AlertLevel AlertLevel { get; }
    public int AlertPriority { get; }
    public double ElapsedHours { get; }
    public string ElapsedText { get; }
    public string AlertBadgeText { get; }

    /// <summary>Mã vận đơn không kèm chú thích (Hoàn/Giao) cho cột gọn; rê chuột vẫn xem đủ.</summary>
    public string TrackingShort => DisplayTracking.Split(" (")[0].Trim();

    /// <summary>Cột "Về shop được" của màn Hàng hoàn: thời gian chờ ghi đủ chữ, hoặc trạng thái khi không còn chờ.</summary>
    public string WaitText => AlertLevel is AlertLevel.Red or AlertLevel.Yellow or AlertLevel.Safe && ArrivedAtDate is not null
        ? WaitWords(TimeSpan.FromHours(ElapsedHours))
        : AlertThresholds.IsOrderPending(Status) ? "Chưa về" : Status.Equals(ReceiveStatus.Received, StringComparison.OrdinalIgnoreCase) ? "Đã nhận" : Status;

    /// <summary>Cột "Hạn khiếu nại" của danh sách Cần khiếu nại: còn bao lâu trong 2 ngày kể từ lúc hàng về.</summary>
    public DateTime? ClaimDue => Core.Alerts.ClaimWindow.DueOf(AlertThresholds.IsOrderPending(Status), AlertThresholds.IsCancelledOrder(Source), OffPlatform.Is(Source), Source.ComplaintStatus.Length > 0, ArrivedAtDate, Source.Progress, EvaluatedAt);
    public string ClaimText => ClaimDue is not { } due ? "" : Source.Progress.ClaimTo is null ? Core.Alerts.ClaimWindow.LeftUntil(due, EvaluatedAt) : Core.Alerts.ReturnProgress.DueText(due, EvaluatedAt);
    public bool ClaimOpen => ClaimDue is { } due && EvaluatedAt < due;
    public bool NeedsClaim => ClaimDue is not null;
    /// <summary>Kiện TikTok khách trả chưa về kho, đang trong hạn khiếu nại (01/01/2027).</summary>
    public bool ClaimTikTokOpen => ClaimOpen && Source.Progress.ClaimTo is not null;

    private static string WaitWords(TimeSpan t) =>
        t.TotalDays >= 1 ? (t.Hours == 0 ? $"{(int)t.TotalDays} ngày" : $"{(int)t.TotalDays} ngày {t.Hours} giờ")
        : t.TotalHours >= 1 ? $"{(int)t.TotalHours} giờ"
        : t.TotalMinutes >= 1 ? $"{(int)t.TotalMinutes} phút" : "Vừa về";

    /// <summary>Dòng đầu khung chi tiết: vì sao kiện này đáng chú ý.</summary>
    public string DetailHeadline => AlertLevel switch
    {
        AlertLevel.Red => $"Quá {AlertThresholds.RedHours:0} giờ chưa nhận",
        AlertLevel.Yellow => $"Quá {AlertThresholds.YellowHours:0} giờ chưa nhận",
        AlertLevel.Safe => "Đã về shop, chờ nhận",
        _ => AlertThresholds.IsOrderPending(Status) ? "Đang trên đường về" : Status
    };

    /// <summary>Chuỗi đã bỏ dấu tiếng Việt & viết thường để tìm kiếm siêu nhanh.</summary>
    public string SearchBlob { get; }

    /// <summary>Tên sản phẩm đã bỏ dấu, dùng cho bộ lọc "Sản phẩm".</summary>
    public string ItemsBlob { get; }

    private static string BuildTrackingDisplay(Order o)
    {
        var ret = string.IsNullOrWhiteSpace(o.ReturnTrack) ? o.Track : o.ReturnTrack;
        if (!string.IsNullOrWhiteSpace(ret) && !string.IsNullOrWhiteSpace(o.ForwardTrack)
            && !ret.Equals(o.ForwardTrack, StringComparison.OrdinalIgnoreCase))
        {
            return $"{ret}  (Giao: {o.ForwardTrack})";
        }

        if (!string.IsNullOrWhiteSpace(ret)) return ret;
        if (!string.IsNullOrWhiteSpace(o.ForwardTrack)) return $"Giao: {o.ForwardTrack}";
        return "Chưa có MVĐ";
    }

    private static string BuildItemsSummary(Order o)
    {
        var items = ItemDisplay.ParcelItems(o);
        if (items.Count == 0) return "Chưa có sản phẩm";
        var first = items[0];
        var variant = string.Join("/", new[] { first.Color, first.Size }.Where(s => !string.IsNullOrWhiteSpace(s)));
        var firstText = string.IsNullOrWhiteSpace(variant)
            ? $"{first.Product} (x{first.Qty})"
            : $"{first.Product} ({variant} x{first.Qty})";
        var partialPrefix = o.IsPartialReturn && o.Siblings.Count == 0 ? "[1 phần] " : string.Empty;
        return items.Count == 1
            ? $"{partialPrefix}{firstText}"
            : $"{partialPrefix}{firstText} +{items.Count - 1} món";
    }

    private static string FormatElapsed(TimeSpan elapsed)
    {
        if (elapsed.TotalMinutes < 1) return "vừa về";
        var totalHours = (int)elapsed.TotalHours;
        var days = totalHours / 24;
        var hours = totalHours % 24;
        var mins = elapsed.Minutes;
        if (days > 0) return $"{days}n {hours}h";
        if (totalHours > 0) return $"{totalHours}h {mins}p";
        return $"{mins}p";
    }
}
