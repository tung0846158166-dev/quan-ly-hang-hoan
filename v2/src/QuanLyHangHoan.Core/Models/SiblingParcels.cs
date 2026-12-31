namespace QuanLyHangHoan.Core.Models;

/// <summary>
/// Khách TikTok gửi trả một đơn thành nhiều kiện, mỗi kiện một mã vận đơn hoàn (chủ dự án 31/12/2026: "khách hoàn 2 mà app báo 1").
/// CHỈ để hiển thị: kiện nào vẫn nhận riêng kiện đó. Cùng quy tắc và câu chữ với iPhone `SiblingParcels`.
/// </summary>
public static class SiblingParcels
{
    /// <summary>Các kiện KHÁC của cùng đơn. Thiếu mã vận đơn hoàn hoặc trùng mã thì không tính là kiện riêng.</summary>
    public static IReadOnlyList<Order> Of(Order order, IEnumerable<Order> all)
    {
        var code = order.OrderId.Trim();
        if (order.Platform != "TikTok" || code.Length == 0 || order.ReturnTrack.Trim().Length == 0) return [];
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { order.ReturnTrack.Trim() };
        return all.Where(o => o.Id != order.Id && o.Platform == "TikTok" && o.OrderId.Trim() == code
                              && o.ReturnTrack.Trim().Length > 0 && seen.Add(o.ReturnTrack.Trim())).ToList();
    }

    /// <summary>Gán <see cref="Order.Siblings"/> cho mọi đơn của `targets` (mặc định: chính `all`), tra trong `all`. Đơn không còn kiện khác thì xóa dấu cũ.</summary>
    public static void Link(IReadOnlyList<Order> all, IEnumerable<Order>? targets = null)
    {
        var groups = all.Where(o => o.Platform == "TikTok" && o.ReturnTrack.Trim().Length > 0 && o.OrderId.Trim().Length > 0)
            .GroupBy(o => o.OrderId.Trim()).Where(g => g.Skip(1).Any()).ToDictionary(g => g.Key, g => g.ToList(), StringComparer.Ordinal);
        foreach (var o in targets ?? all) o.Siblings = groups.TryGetValue(o.OrderId.Trim(), out var g) ? Of(o, g) : [];
    }

    private static bool Received(Order o) => o.Status is "Hàng đã trả" or "Đã nhận";

    /// <summary>"Khách gửi 2 kiện, đã nhận 1/2"; rỗng khi chỉ có một kiện.</summary>
    public static string Summary(Order order, IReadOnlyList<Order> siblings) => siblings.Count == 0 ? ""
        : $"Khách gửi {siblings.Count + 1} kiện, đã nhận {siblings.Append(order).Count(Received)}/{siblings.Count + 1}";

    /// <summary>"854180172575 · đã nhận 31/12" / "854180172575 · chưa nhận".</summary>
    public static string Label(Order s)
    {
        var day = s.RecvDate.Trim();
        return s.ReturnTrack.Trim() + (!Received(s) ? " · chưa nhận" : " · đã nhận" + (day.Length >= 5 && day[2] == '/' ? " " + day[..5] : ""));
    }

    /// <summary>Món không có trong kiện này về ở kiện nào; null khi không rõ (khi đó mới ghi "Không hoàn").</summary>
    public static Order? Holder(OrderItem item, IReadOnlyList<Order> siblings) => item.ReturnedQty > 0 ? null
        : siblings.FirstOrDefault(s => s.Items.Any(i => i.ReturnedQty > 0 && i.Product == item.Product && i.Color == item.Color && i.Size == item.Size));
}
