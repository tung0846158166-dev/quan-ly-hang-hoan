using QuanLyHangHoan.Core.Models;

namespace QuanLyHangHoan.Core.Import;

/// <summary>
/// Phát hiện kiện "có thể đã bị sàn đổi mã vận đơn" (29/11/2026, ảnh 33):
/// Shopee cấp mã vận đơn hoàn MỚI cho cùng một yêu cầu hoàn; Sheet chỉ còn mã mới, không có liên kết mã cũ,
/// nên phần mềm tạo kiện mới còn kiện mã cũ đứng yên ở "Chưa trả".
/// Quy tắc bất biến: KHÔNG tự gộp / xóa. Chỉ CẢNH BÁO kiện chưa nhận có "anh em" cùng sàn + cùng mã đơn +
/// cùng thời gian yêu cầu hoàn + cùng sản phẩm/màu/size nhưng khác mã vận đơn, để người dùng kiểm tra và tự xóa.
/// </summary>
public static class ReplacedTrackDetector
{
    /// <summary>Id kiện cần cảnh báo -> các mã vận đơn của kiện anh em.</summary>
    public static Dictionary<string, List<string>> Find(IEnumerable<Order> orders)
    {
        var groups = new Dictionary<string, List<Order>>(StringComparer.OrdinalIgnoreCase);
        foreach (var o in orders)
        {
            if (string.IsNullOrWhiteSpace(o.OrderId) || string.IsNullOrWhiteSpace(o.ReturnDate) || string.IsNullOrWhiteSpace(o.Track)) continue;
            var sig = string.Join(";", o.Items.Select(i => $"{Norm(i.Product)}|{Norm(i.Color)}|{Norm(i.Size)}").OrderBy(x => x, StringComparer.Ordinal));
            if (sig.Length == 0) continue;
            var key = $"{Norm(o.Platform)}#{Norm(o.OrderId)}#{o.ReturnDate.Trim()}#{sig}";
            if (!groups.TryGetValue(key, out var list)) groups[key] = list = new List<Order>();
            list.Add(o);
        }
        var result = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (var g in groups.Values)
        {
            if (g.Count < 2) continue;
            if (g.Select(o => Norm(o.Track)).Distinct().Count() < 2) continue;
            foreach (var o in g)
            {
                if (IsReceived(o)) continue;   // kiện đã nhận là kiện thật: không cảnh báo
                result[o.Id] = g.Where(x => !ReferenceEquals(x, o) && !Norm(x.Track).Equals(Norm(o.Track))).Select(x => x.Track.Trim()).Distinct().ToList();
            }
        }
        return result;
    }

    public static string HintText(IReadOnlyList<string> siblings)
        => $"⚠ Có thể sàn đã đổi mã vận đơn: cùng mã đơn, cùng lúc yêu cầu hoàn, cùng sản phẩm với {string.Join(", ", siblings)}. Kiểm tra lại; nếu chỉ có 1 kiện thì xóa dòng này.";

    private static bool IsReceived(Order o) => o.Status is "Hàng đã trả" or "Đã nhận" || !string.IsNullOrWhiteSpace(o.RecvDate);
    private static string Norm(string? s) => string.Join(' ', (s ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)).ToUpperInvariant();
}
