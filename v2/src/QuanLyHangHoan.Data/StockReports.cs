using System.Text;
using QuanLyHangHoan.Core.Stock;

namespace QuanLyHangHoan.Data;

/// <summary>Một dòng phiếu nhặt hàng.</summary>
public sealed record PickLine(StockCell Cell, string Where, string ShelfCode)
{
    public int Need => Cell.ToPick;
    public int Missing => Math.Max(0, Cell.ToPick - Math.Max(0, Cell.OnHand));
}

public static class StockReports
{
    /// <summary>Loại nào cần nhặt, lấy ở đâu (cùng thứ tự sổ trừ: kệ, chưa xếp, bao cũ trước). Xếp theo số kệ để đi một vòng.</summary>
    public static IReadOnlyList<PickLine> PickList(StockSnapshot snap)
    {
        var shelves = snap.Shelves.ToDictionary(s => s.VariantId, s => s.Code, StringComparer.Ordinal);
        return snap.Cells.Where(c => c.ToPick > 0).Select(c =>
        {
            var id = c.Variant.Id;
            var code = shelves.GetValueOrDefault(id, "");
            var places = new List<string>();
            if (c.Shelf > 0) places.Add($"Kệ {code}: {c.Shelf}");
            if (c.Loose > 0) places.Add($"Chưa xếp: {c.Loose}");
            places.AddRange(snap.Bags.SelectMany(b => b.Lines.Where(l => l.VariantId == id && l.Qty > 0).Select(l => $"Bao {b.No} ({b.Location}): {l.Qty}")));
            return new PickLine(c, string.Join(" · ", places), code);
        }).OrderBy(p => p.ShelfCode.Length == 0).ThenBy(p => p.ShelfCode.Length).ThenBy(p => p.ShelfCode, StringComparer.Ordinal)
          .ThenBy(p => p.Cell.Sku.Length == 0).ThenBy(p => p.Cell.Sku, StringComparer.Ordinal).ThenBy(p => p.Cell.Variant.Product, StringComparer.Ordinal).ToList();
    }

    private static readonly string[] ItemHeaders = ["Mã phụ", "Tên sản phẩm", "Màu", "Size"];
    private static object[] Item(StockCell c) => [c.Sku, c.Variant.Product, c.Variant.ColorLabel, c.Variant.Size];

    public static byte[] PickCsv(IReadOnlyList<PickLine> lines) =>
        Csv([.. ItemHeaders, "Cần nhặt", "Lấy ở", "Thiếu"], lines.Select(p => (object[])[.. Item(p.Cell), p.Need, p.Where, p.Missing]));

    public static byte[] ReorderCsv(IEnumerable<StockCell> cells) =>
        Csv([.. ItemHeaders, "Trong kho", "Chờ gửi", "Bán 30 ngày", "Gợi ý nhập"],
            cells.Where(c => c.SuggestIn > 0).OrderByDescending(c => c.SuggestIn).Select(c => (object[])[.. Item(c), c.OnHand, c.Pending, c.Sold30, c.SuggestIn]));

    public static byte[] StockCsv(IEnumerable<StockCell> cells) =>
        Csv([.. ItemHeaders, "Trong kho", "Trên kệ", "Trong bao", "Chưa xếp", "Chờ gửi", "Hỏng", "Bán 30 ngày"],
            cells.OrderBy(c => c.ModelSku, StringComparer.Ordinal).ThenBy(c => c.Sku, StringComparer.Ordinal).ThenBy(c => c.Variant.Product, StringComparer.Ordinal)
                .Select(c => (object[])[.. Item(c), c.OnHand, c.Shelf, c.Bagged, c.Loose, c.Pending, c.Damaged, c.Sold30]));

    /// <summary>CSV có BOM để Excel đọc đúng tiếng Việt. Chữ bắt đầu bằng = + - @ được chặn để Excel không chạy như công thức.</summary>
    private static byte[] Csv(IEnumerable<string> headers, IEnumerable<object[]> rows)
    {
        static string Field(object v)
        {
            var s = v?.ToString() ?? "";
            if (v is string && s.Length > 0 && "=+-@".Contains(s[0])) s = "'" + s;
            return "\"" + s.Replace("\"", "\"\"") + "\"";
        }
        var text = new StringBuilder(string.Join(",", headers.Select(h => Field(h)))).Append("\r\n");
        foreach (var row in rows) text.Append(string.Join(",", row.Select(Field))).Append("\r\n");
        return [.. Encoding.UTF8.GetPreamble(), .. Encoding.UTF8.GetBytes(text.ToString())];
    }
}
