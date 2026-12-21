using QuanLyHangHoan.Core.Stock;
using QuanLyHangHoan.Data.Import;

namespace QuanLyHangHoan.Data;

/// <summary>File Excel mẫu nhập kho: mỗi dòng một loại hàng, điền "Bao", "Vị trí", "Số lượng".</summary>
public static class BagSheet
{
    private static readonly string[] Columns = ["Bao", "Vị trí", "Số lượng", "Tên sản phẩm", "Phân loại", "Mã SP", "Mã phân loại"];
    private static readonly string[] Required = ["Bao", "Số lượng", "Mã SP", "Mã phân loại"];

    public static byte[] Template(IEnumerable<StockVariant> variants)
    {
        var rows = new List<List<object?>> { Columns.Cast<object?>().ToList() };
        foreach (var v in variants.OrderBy(v => v.Product, StringComparer.CurrentCultureIgnoreCase).ThenBy(v => v.ColorLabel, StringComparer.CurrentCultureIgnoreCase)
                     .ThenBy(v => StockRules.SizeRank(v.Size)))
        {
            var id = v.Id.Split(':', 2);
            rows.Add(["", "", "", v.Product, v.Label, id[0], id[1]]);
        }
        return OrderExporter.RowsToXlsx(rows, "Nhập kho");
    }

    /// <summary>
    /// Đọc file đã điền. Dòng không ghi số lượng thì bỏ qua; cùng chữ ở cột "Bao" là cùng một bao (để trống = chung một bao).
    /// Có bất kỳ dòng sai nào thì không nhận gì cả, trả về danh sách lỗi.
    /// </summary>
    public static (List<NewBag> Bags, List<string> Errors) Read(string fileName, byte[] bytes, IReadOnlySet<string> known)
    {
        var errors = new List<string>();
        var table = SpreadsheetReader.ReadTableWith(fileName, bytes, Required);
        if (table is null) return ([], ["Không đúng file mẫu: cần các cột " + string.Join(", ", Required) + "."]);

        var bags = new Dictionary<string, (string Location, Dictionary<string, int> Lines)>(StringComparer.OrdinalIgnoreCase);
        var n = 0;
        foreach (var row in table)
        {
            n++;
            string Cell(string name) => row.TryGetValue(name, out var v) ? (v ?? "").Trim() : "";
            var text = Cell("Số lượng");
            if (text.Length == 0) continue;
            if (StockRules.ParseInt(text) is not { } qty || qty < 0 || qty > 99999) { errors.Add($"Dòng {n}: số lượng \"{text}\" không đúng."); continue; }
            if (qty == 0) continue;
            var id = StockRules.VariantId(Cell("Mã SP"), Cell("Mã phân loại"));
            if (!known.Contains(id)) { errors.Add($"Dòng {n}: không có loại hàng này trong kho ({Cell("Tên sản phẩm")} {Cell("Phân loại")})."); continue; }
            var key = Cell("Bao");
            var bag = bags.TryGetValue(key, out var old) ? old : (Location: "", Lines: new Dictionary<string, int>());
            if (bag.Location.Length == 0) bag.Location = Cell("Vị trí");
            bag.Lines[id] = bag.Lines.GetValueOrDefault(id) + qty;
            bags[key] = bag;
        }
        if (errors.Count == 0 && bags.Count == 0) errors.Add("File chưa điền số lượng nào.");
        return errors.Count > 0
            ? ([], errors)
            : (bags.Values.Select(b => new NewBag(b.Location, b.Lines.Select(l => new BagLine(l.Key, l.Value)).ToList())).ToList(), errors);
    }
}
