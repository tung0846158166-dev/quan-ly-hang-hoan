using QuanLyHangHoan.Core.Models;

namespace QuanLyHangHoan.Data.Ai;

/// <summary>
/// AI tự rà dữ liệu bằng mã (24/12/2026): báo bất thường mà không cần người hỏi và không tốn lượt gọi mô hình.
/// Quy tắc: thiếu hàng để lấy cho đơn; mã hết hàng vẫn đang bán; mã vận đơn trùng giữa các mã đơn KHÁC nhau (kiện A/B/C cùng mã đơn không tính);
/// đơn đã nhận mà thiếu ngày nhận. Chỉ đọc, không sửa dữ liệu.
/// </summary>
public static class AiWatchdog
{
    public enum Severity { Info, Yellow, Red }

    public sealed record Finding(string Key, Severity Severity, string Title, string Detail);

    public static IReadOnlyList<Finding> Scan(IReadOnlyList<StoredOrder> orders, StockSnapshot? stock)
    {
        var list = new List<Finding>();

        if (stock is not null)
        {
            var shortCells = stock.Cells.Where(c => c.ToPick > Math.Max(0, c.OnHand)).OrderByDescending(c => c.ToPick - Math.Max(0, c.OnHand)).ToList();
            if (shortCells.Count > 0)
                list.Add(new("stock-short", Severity.Red, $"Thiếu hàng để lấy cho đơn: {shortCells.Count} mã",
                    string.Join("; ", shortCells.Take(6).Select(c => $"{Label(c)} cần {c.ToPick}, có {Math.Max(0, c.OnHand)}"))));
            var gone = stock.Cells.Where(c => c.IsOut && !(c.ToPick > Math.Max(0, c.OnHand))).OrderByDescending(c => c.Sold30).ToList();
            if (gone.Count > 0)
                list.Add(new("stock-out", Severity.Yellow, $"{gone.Count} mã hết hàng nhưng vẫn đang bán",
                    string.Join("; ", gone.Take(6).Select(c => $"{Label(c)} (bán {c.Sold30}/30 ngày)"))));
        }

        var active = orders.Where(s => !s.IsDeleted && !s.IsArchived).Select(s => s.Order).ToList();

        var dups = active.Where(o => !string.IsNullOrWhiteSpace(o.Track))
            .GroupBy(o => o.Track.Trim().ToUpperInvariant())
            .Where(g => g.Select(o => o.OrderId.Trim().ToUpperInvariant()).Distinct().Count() > 1)
            .Select(g => g.Key).OrderBy(k => k, StringComparer.Ordinal).ToList();
        if (dups.Count > 0)
            list.Add(new("dup-track", Severity.Yellow, $"{dups.Count} mã vận đơn bị trùng giữa các mã đơn khác nhau",
                string.Join(", ", dups.Take(8)) + (dups.Count > 8 ? ", ..." : "") + " — cần kiểm tra, không tự gộp."));

        var noRecv = active.Count(o => o.Status == ReceiveStatus.Received && string.IsNullOrWhiteSpace(o.RecvDate));
        if (noRecv > 0)
            list.Add(new("no-recv-date", Severity.Info, $"{noRecv} đơn đã nhận nhưng thiếu ngày nhận", "Mở mục Kiểm tra dữ liệu để xem danh sách."));

        return list;
    }

    private static string Label(QuanLyHangHoan.Core.Stock.StockCell c) => c.Sku.Length > 0 ? c.Sku : c.Variant.Product + " " + c.Variant.Label;
}
