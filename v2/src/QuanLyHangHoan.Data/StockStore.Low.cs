namespace QuanLyHangHoan.Data;

public sealed partial class StockStore
{
    private const string LowTables = "CREATE TABLE IF NOT EXISTS stock_low (key TEXT PRIMARY KEY);";

    /// <summary>Ghi lại danh sách đang sắp hết và trả về các loại MỚI vào danh sách, để mỗi loại chỉ báo một lần cho tới khi đủ hàng lại.</summary>
    public IReadOnlyList<string> NewLowStock(IReadOnlyList<string> low) => Write((c, tx) =>
    {
        var known = Rows(c, tx, "SELECT key FROM stock_low", r => r.GetString(0)).ToHashSet(StringComparer.Ordinal);
        var fresh = low.Where(k => !known.Contains(k)).ToList();
        Exec(c, tx, "DELETE FROM stock_low");
        foreach (var key in low) Exec(c, tx, "INSERT OR IGNORE INTO stock_low VALUES ($k)", ("$k", key));
        return (IReadOnlyList<string>)fresh;
    });
}
