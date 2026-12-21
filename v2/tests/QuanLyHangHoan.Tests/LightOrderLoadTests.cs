using System.IO;
using Microsoft.Data.Sqlite;
using QuanLyHangHoan.Data;

namespace QuanLyHangHoan.Tests;

/// <summary>Bản đọc để HIỂN THỊ bỏ ảnh cũ base64 (photoHistory) cho nhẹ; bản đọc đầy đủ và dữ liệu trong CSDL giữ nguyên.</summary>
public sealed class LightOrderLoadTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("qlhh-light").FullName;
    public void Dispose() { SqliteConnection.ClearAllPools(); Directory.Delete(_folder, true); }

    [Fact]
    public void Shared_read_drops_old_inline_photos_but_the_database_and_full_read_keep_them()
    {
        var db = Path.Combine(_folder, "data.db");
        var extra = "{\"photoHistory\":[{\"photo\":\"" + new string('A', 30000) + "\"}],\"deadline\":\"giu\"}";
        using (var c = new SqliteConnection($"Data Source={db};Pooling=False"))
        {
            c.Open();
            using var cmd = c.CreateCommand();
            string[] text = ["source_key", "id", "order_id", "return_order_id", "track", "return_track", "alt_track", "forward_track", "platform",
                "order_type", "platform_status", "pre_order", "status", "carrier", "ship_date", "return_date", "recv_date", "returned_at", "deadline",
                "note", "buyer_note", "user_note", "import_week", "imported_at", "watchlist_reason", "photo_id", "archived_at", "deleted_at",
                "deleted_from", "complaint_status", "complaint_at", "complaint_note", "complaint_done_at"];
            string[] number = ["price", "is_watchlist", "is_partial_return", "is_archived", "is_deleted"];
            cmd.CommandText = "CREATE TABLE order_items (source_key, line_no, product, color, size, qty, sku, sku_id);" +
                $"CREATE TABLE orders ({string.Join(",", text.Concat(number))}, tracking_codes, scan_aliases, extra_json);" +
                $"INSERT INTO orders VALUES ({string.Join(",", text.Select(_ => "''").Concat(number.Select(_ => "0")))}, '[]', '[]', $e)";
            cmd.Parameters.AddWithValue("$e", extra);
            cmd.ExecuteNonQuery();
        }

        var shown = Assert.Single(OrderRepository.LoadShared(db)).Order.ExtraJson;
        Assert.Equal("{\"deadline\":\"giu\"}", shown);
        Assert.Equal(extra, Assert.Single(OrderRepository.Load(db)).Order.ExtraJson);
    }
}
