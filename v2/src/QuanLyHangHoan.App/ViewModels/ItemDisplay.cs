using QuanLyHangHoan.Core.Models;

namespace QuanLyHangHoan.App.ViewModels;

/// <summary>Elsewhere: món về ở kiện khác của cùng đơn.</summary>
public enum ItemLineKind { Neutral, Returned, NotReturned, Elsewhere }

/// <param name="Text">"Áo thun (Đen/M x2)".</param>
/// <param name="Tag">"Hoàn 1" / "Không hoàn" / "" (chỉ khi đơn hoàn MỘT PHẦN).</param>
public sealed record ItemLine(string Text, string Tag, ItemLineKind Kind)
{
    public string Full => Tag.Length == 0 ? Text : $"{Text} · {Tag}";
}

/// <summary>
/// Cách hiển thị sản phẩm của một đơn khi hoàn MỘT PHẦN (yêu cầu của chủ dự án): luôn giữ ĐỦ mọi sản phẩm,
/// sản phẩm đã hoàn (ReturnedQty &gt; 0) nổi bật, sản phẩm không hoàn xám nhưng vẫn đọc được.
/// Chỉ phân biệt khi có CẢ sản phẩm hoàn lẫn không hoàn; hoàn đủ hoặc chưa biết (không dòng nào ReturnedQty &gt; 0) thì hiển thị như thường.
/// </summary>
public static class ItemDisplay
{
    public static bool IsMixed(IReadOnlyList<OrderItem> items)
    {
        if (items.Count < 2) return false;
        var returned = items.Count(i => i.ReturnedQty > 0);
        return returned > 0 && returned < items.Count;
    }

    private static string TextOf(OrderItem i)
    {
        var variant = string.Join("/", new[] { i.Color, i.Size }.Where(s => !string.IsNullOrWhiteSpace(s)));
        var name = string.IsNullOrWhiteSpace(i.Product) ? "(chưa rõ sản phẩm)" : i.Product;
        return variant.Length == 0 ? $"{name} (x{i.Qty})" : $"{name} ({variant} x{i.Qty})";
    }

    public static IReadOnlyList<ItemLine> Build(IReadOnlyList<OrderItem> items)
    {
        if (items.Count == 0) return new[] { new ItemLine("Chưa có sản phẩm", "", ItemLineKind.Neutral) };
        var mixed = IsMixed(items);
        return items.Select(i => !mixed
            ? new ItemLine(TextOf(i), "", ItemLineKind.Neutral)
            : i.ReturnedQty > 0
                ? new ItemLine(TextOf(i), $"Hoàn {i.ReturnedQty}", ItemLineKind.Returned)
                : new ItemLine(TextOf(i), "Không hoàn", ItemLineKind.NotReturned)).ToList();
    }

    /// <summary>Như trên nhưng biết đơn gửi trả thành nhiều kiện (31/12/2026): món của kiện này đứng trước, món kia ghi rõ về ở kiện nào.</summary>
    public static IReadOnlyList<ItemLine> Build(Order o)
    {
        if (o.Siblings.Count == 0 || !IsMixed(o.Items)) return Build(o.Items);
        return o.Items.OrderBy(i => i.ReturnedQty > 0 ? 0 : 1).Select(i => i.ReturnedQty > 0
            ? new ItemLine(TextOf(i), $"Hoàn {i.ReturnedQty}", ItemLineKind.Returned)
            : SiblingParcels.Holder(i, o.Siblings) is { } other
                ? new ItemLine(TextOf(i), "Về ở kiện " + SiblingParcels.Label(other), ItemLineKind.Elsewhere)
                : new ItemLine(TextOf(i), "Không hoàn", ItemLineKind.NotReturned)).ToList();
    }

    public static string Chip(Order o) => o.Siblings.Count > 0 ? SiblingParcels.Summary(o, o.Siblings) : Chip(o.Items, o.IsPartialReturn);

    public static string Tooltip(Order o)
    {
        var chip = Chip(o);
        var body = string.Join(Environment.NewLine, Build(o).Select(l => "• " + l.Full));
        return chip.Length == 0 ? body : chip + Environment.NewLine + body;
    }

    /// <summary>Chữ để lọc theo tên sản phẩm: ĐỦ mọi món (dòng tóm tắt chỉ có món đầu và "+N món" nên trước đây lọc sót món thứ hai).</summary>
    public static string FilterBlob(IEnumerable<OrderItem> items) => Services.AlertThresholds.NormalizeForSearch(string.Join(" | ", items.Select(i => $"{i.Product} {i.Color} {i.Size}")));

    /// <summary>Món để tóm tắt một dòng: đơn nhiều kiện thì chỉ món nằm trong kiện NÀY; còn lại giữ đủ mọi món.</summary>
    public static IReadOnlyList<OrderItem> ParcelItems(Order o) => o.Siblings.Count == 0 || !o.Items.Any(i => i.ReturnedQty > 0) ? o.Items
        : o.Items.Where(i => i.ReturnedQty > 0).Select(i => new OrderItem { Product = i.Product, Color = i.Color, Size = i.Size, Qty = i.ReturnedQty, ReturnedQty = i.ReturnedQty, Sku = i.Sku, SkuId = i.SkuId }).ToList();

    /// <summary>"Hoàn 1/3 SP" khi biết sản phẩm nào hoàn; "Hoàn một phần" khi chỉ có cờ của sàn; ngược lại rỗng.</summary>
    public static string Chip(IReadOnlyList<OrderItem> items, bool isPartialFlag)
    {
        if (IsMixed(items)) return $"Hoàn {items.Count(i => i.ReturnedQty > 0)}/{items.Count} SP";
        return isPartialFlag ? "Hoàn một phần" : "";
    }

    /// <summary>
    /// Màn quét nhận hàng (29/12/2026, cùng câu với điện thoại): chỉ liệt kê món khách TRẢ và nói rõ tổng số cái,
    /// để mua 2 trả 1 hiện 1, trả cả 2 hiện 2. Sàn không ghi số trả thì nói đó là số trong kiện, không đoán.
    /// </summary>
    public static string ScanText(IReadOnlyList<OrderItem> items, bool isPartialFlag)
    {
        if (items.Count == 0) return "(Chưa có thông tin sản phẩm)";
        var known = items.Any(i => i.ReturnedQty > 0);
        var lines = (known ? items.Where(i => i.ReturnedQty > 0) : items)
            .Select(i => (Item: i, Qty: known ? i.ReturnedQty : Math.Max(1, i.Qty))).ToList();
        var total = lines.Sum(l => l.Qty);
        var head = known ? $"Hoàn về {total} sản phẩm"
            : isPartialFlag ? $"Hoàn một phần, chưa rõ món nào · kiện có {total} sản phẩm"
            : $"Trong kiện {total} sản phẩm";
        return head + ": " + string.Join(" | ", lines.Select(l =>
        {
            var variant = string.Join(" ", new[] { l.Item.Color, l.Item.Size }.Where(s => !string.IsNullOrWhiteSpace(s)));
            var name = string.IsNullOrWhiteSpace(l.Item.Product) ? "(chưa rõ sản phẩm)" : l.Item.Product;
            return variant.Length == 0 ? $"{name} x{l.Qty}" : $"{name} ({variant}) x{l.Qty}";
        }));
    }

    /// <summary>Mỗi sản phẩm một dòng (cho tooltip).</summary>
    public static string Tooltip(IReadOnlyList<OrderItem> items, bool isPartialFlag)
    {
        var chip = Chip(items, isPartialFlag);
        var body = string.Join(Environment.NewLine, Build(items).Select(l => "• " + l.Full));
        return chip.Length == 0 ? body : chip + Environment.NewLine + body;
    }

    /// <summary>Một chuỗi phẳng (tìm kiếm, danh sách chữ): "Áo (x1) · Hoàn 1 | Quần (x1) · Không hoàn".</summary>
    public static string Flat(IReadOnlyList<OrderItem> items, bool isPartialFlag)
    {
        var chip = Chip(items, isPartialFlag);
        var body = string.Join(" | ", Build(items).Select(l => l.Full));
        return chip.Length == 0 ? body : $"[{chip}] {body}";
    }
}
