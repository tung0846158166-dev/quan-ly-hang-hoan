using Microsoft.Data.Sqlite;
using QuanLyHangHoan.Core.Stock;
using QuanLyHangHoan.Data.Import;

namespace QuanLyHangHoan.Data;

public sealed partial class StockStore
{
    private static readonly string[] SkuHeaders = ["Mã SKU chính", "Mã phụ", "Tên sản phẩm"];

    // Tên chép từ trình duyệt hay kèm ký tự biểu tượng ở đầu, làm sai loại sản phẩm khi ghép.
    private static readonly System.Text.RegularExpressions.Regex LeadingMarks = new(@"^[^\p{L}\p{N}\p{Cs}\[]+");

    private const string SkuTables = """
        CREATE TABLE IF NOT EXISTS stock_skus (sub TEXT PRIMARY KEY, main TEXT NOT NULL, color TEXT NOT NULL, size TEXT NOT NULL, name TEXT NOT NULL);
        CREATE TABLE IF NOT EXISTS stock_variant_skus (variant_id TEXT PRIMARY KEY, sub TEXT NOT NULL);
        CREATE TABLE IF NOT EXISTS stock_item_aliases (key TEXT PRIMARY KEY, sub TEXT NOT NULL);
        CREATE TABLE IF NOT EXISTS stock_units (variant_id TEXT PRIMARY KEY, unit TEXT NOT NULL);
        """;

    /// <summary>Đọc tệp bảng mã (CSV / Excel); null nếu tệp không đúng cột.</summary>
    public static List<SkuCode>? ReadSkuFile(string fileName, byte[] bytes)
    {
        var table = SpreadsheetReader.ReadTableWith(fileName, bytes, SkuHeaders);
        if (table is null) return null;
        string Cell(Dictionary<string, string> r, string name) => r.TryGetValue(name, out var v) ? (v ?? "").Trim() : "";
        return table.Select(r => new SkuCode(Cell(r, "Mã SKU chính"), Cell(r, "Mã phụ"), Cell(r, "Màu"), Cell(r, "Size"), LeadingMarks.Replace(Cell(r, "Tên sản phẩm"), "")))
            .Where(s => s.Main.Length > 0 && s.Sub.Length > 0).ToList();
    }

    /// <summary>Thay toàn bộ bảng mã (chỉ là bảng tra, không đụng số tồn). Lựa chọn tay của người dùng giữ nguyên.</summary>
    public void SaveSkus(IReadOnlyList<SkuCode> codes, DateTime? startAt = null)
    {
        if (codes.Count == 0) throw new InvalidOperationException("Tệp không có mã nào, bảng mã cũ giữ nguyên.");
        Write((c, tx) =>
        {
            Exec(c, tx, "DELETE FROM stock_skus");
            foreach (var s in codes)
                Exec(c, tx, "INSERT OR REPLACE INTO stock_skus VALUES ($s,$m,$c,$z,$n)", ("$s", s.Sub), ("$m", s.Main), ("$c", s.Color), ("$z", s.Size), ("$n", s.Name));
            RefreshUnits(c, tx);
            // chỉ có bảng mã (chưa nạp Sheet) vẫn nhận được hàng hoàn: mốc bắt đầu sổ là lúc nhập bảng mã
            if (startAt is { } start && Meta(c, tx, "baseline") is null) SetMeta(c, tx, "baseline", T(start));
            return "";
        });
    }

    /// <summary>Người dùng tự gắn một phân loại Shopee vào mã phụ (khi máy không nhận ra). Mã rỗng = bỏ gắn.</summary>
    public void SetVariantSku(string variantId, string sub) => Write((c, tx) =>
    {
        if (sub.Length == 0) Exec(c, tx, "DELETE FROM stock_variant_skus WHERE variant_id=$v", ("$v", variantId));
        else if (Rows(c, tx, "SELECT 1 FROM stock_skus WHERE sub=$s", r => 1, ("$s", sub)).Count == 0) throw new InvalidOperationException("Không có mã phụ " + sub + " trong bảng mã.");
        else Exec(c, tx, "INSERT OR REPLACE INTO stock_variant_skus VALUES ($v,$s)", ("$v", variantId), ("$s", sub));
        RefreshUnits(c, tx);
        return "";
    });

    /// <summary>Người dùng chọn mã cho một món hàng hoàn không nhận ra; mọi đơn sau ghi giống vậy tự nhận.</summary>
    public void SetItemAlias(string itemKey, string sub) => Write((c, tx) =>
    {
        if (itemKey.Length == 0 || Rows(c, tx, "SELECT 1 FROM stock_skus WHERE sub=$s", r => 1, ("$s", sub)).Count == 0) throw new InvalidOperationException("Không có mã phụ " + sub + " trong bảng mã.");
        Exec(c, tx, "INSERT OR REPLACE INTO stock_item_aliases VALUES ($k,$s)", ("$k", itemKey), ("$s", sub));
        return "";
    });

    // ---- một mã phụ = một loại hàng
    // Sổ ghi theo phân loại Shopee và KHÔNG sửa lịch sử; các phân loại cùng mã phụ được cộng chung lúc đọc qua bảng stock_units.

    /// <summary>Mọi phân loại Shopee thuộc cùng loại hàng với $v ($v là phân loại đại diện).</summary>
    private const string SameUnit = "(SELECT $v UNION SELECT variant_id FROM stock_units WHERE unit=$v)";

    private static List<StockVariant> ReadVariants(SqliteConnection c, SqliteTransaction? tx) =>
        Rows(c, tx, "SELECT id, item_id, product, color, size, premium, shopee_qty, price, status FROM stock_variants",
            r => new StockVariant(r.GetString(0), r.GetString(1), r.GetString(2), r.GetString(3), r.GetString(4), r.GetInt32(5) == 1, r.GetInt32(6), r.GetInt64(7), r.GetString(8)));

    /// <summary>Khóa của một loại hàng theo bảng mã (không phụ thuộc bài đăng Shopee).</summary>
    private const string SkuPrefix = "sku:";

    /// <summary>Có bảng mã thì tồn bắt đầu từ 0 và chỉ đổi theo nhập / đếm / bán / hoàn: bỏ qua phiếu đầu kỳ lấy theo tồn Shopee.</summary>
    private const string NoOpening = "doc_id NOT IN (SELECT id FROM stock_docs WHERE kind='opening' AND EXISTS (SELECT 1 FROM stock_skus))";

    private static List<SkuCode> ReadCodes(SqliteConnection c, SqliteTransaction? tx) =>
        Rows(c, tx, "SELECT main, sub, color, size, name FROM stock_skus", r => new SkuCode(r.GetString(0), r.GetString(1), r.GetString(2), r.GetString(3), r.GetString(4)));

    /// <summary>variantId của Shopee -> mã phụ: người dùng gắn tay thắng, còn lại ghép theo tên.</summary>
    private static Dictionary<string, SkuCode> ReadMatch(SqliteConnection c, SqliteTransaction? tx, IReadOnlyList<SkuCode> codes, IReadOnlyList<StockVariant> variants)
    {
        var subs = SkuMatch.Variants(variants, codes, SkuMatch.Models(variants, codes, new Dictionary<string, string>()));
        var bySub = codes.ToDictionary(x => x.Sub, StringComparer.Ordinal);
        foreach (var (id, sub) in Rows(c, tx, "SELECT variant_id, sub FROM stock_variant_skus", r => (r.GetString(0), r.GetString(1))))
            if (bySub.TryGetValue(sub, out var code)) subs[id] = code;
        return subs;
    }

    private static Dictionary<string, string> ReadUnits(SqliteConnection c, SqliteTransaction? tx) =>
        Rows(c, tx, "SELECT variant_id, unit FROM stock_units", r => (r.GetString(0), r.GetString(1))).ToDictionary(x => x.Item1, x => x.Item2);

    /// <summary>Tính lại phân loại Shopee nào thuộc mã phụ nào, sau khi đổi sản phẩm hoặc bảng mã.</summary>
    private static void RefreshUnits(SqliteConnection c, SqliteTransaction tx)
    {
        var subs = ReadMatch(c, tx, ReadCodes(c, tx), ReadVariants(c, tx));
        Exec(c, tx, "DELETE FROM stock_units");
        foreach (var (id, code) in subs) Exec(c, tx, "INSERT INTO stock_units VALUES ($v,$u)", ("$v", id), ("$u", SkuPrefix + code.Sub));
    }
}
