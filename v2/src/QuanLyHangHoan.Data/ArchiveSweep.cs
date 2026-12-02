using System.Globalization;
using Microsoft.Data.Sqlite;
using QuanLyHangHoan.Core.Alerts;
using QuanLyHangHoan.Core.Models;

namespace QuanLyHangHoan.Data;

/// <summary>Tự dời lưu trữ: đặt cờ is_archived + archived_at cho đơn đủ điều kiện. Không xóa, không đụng đơn đã xóa/đã lưu trữ.</summary>
public static class ArchiveSweep
{
    /// <summary>Đủ MỌI cột ArchivePolicy cần: thiếu cột khiếu nại thì đơn đang khiếu nại bị dời sau 24h (lỗi sửa 03/12/2026).</summary>
    private const string PolicyColumns = "status, recv_date, platform, complaint_status, complaint_done_at, user_note, is_watchlist, watchlist_reason";

    private static Order ReadForPolicy(SqliteDataReader r) => new()
    {
        Status = r.GetString(1), RecvDate = r.GetString(2), Platform = r.GetString(3), ComplaintStatus = r.GetString(4), ComplaintDoneAt = r.GetString(5), UserNote = r.GetString(6), IsWatchlist = r.GetInt64(7) != 0, WatchlistReason = r.GetString(8),
    };

    /// <summary>Chỉ ĐỌC: mã (id) các đơn đủ điều kiện dời vào lưu trữ. Chế độ cloud gửi thao tác "archive" lên cloud thay vì sửa máy.</summary>
    public static IReadOnlyList<string> DueIds(string dbPath, DateTime now, ArchivePolicy? policy = null)
    {
        var due = new List<string>();
        if (!File.Exists(dbPath)) return due;
        policy ??= ArchivePolicy.Default;
        using var conn = new SqliteConnection($"Data Source={dbPath};Pooling=False");
        conn.Open();
        using var q = conn.CreateCommand();
        q.CommandText = "SELECT id, " + PolicyColumns + " FROM orders WHERE is_archived=0 AND is_deleted=0";
        using var r = q.ExecuteReader();
        while (r.Read())
            if (policy.Check(ReadForPolicy(r), now)) due.Add(r.GetString(0));
        return due;
    }

    /// <returns>Số đơn vừa được dời.</returns>
    public static int Run(string dbPath, DateTime now, ArchivePolicy? policy = null)
    {
        if (!File.Exists(dbPath)) return 0;
        policy ??= ArchivePolicy.Default;

        using var conn = new SqliteConnection($"Data Source={dbPath};Pooling=False");
        conn.Open();
        using var tx = conn.BeginTransaction();

        var due = new List<string>();
        using (var q = conn.CreateCommand())
        {
            q.Transaction = tx;
            q.CommandText = "SELECT source_key, " + PolicyColumns + " FROM orders WHERE is_archived=0 AND is_deleted=0";
            using var r = q.ExecuteReader();
            while (r.Read())
                if (policy.Check(ReadForPolicy(r), now)) due.Add(r.GetString(0));
        }

        var stamp = now.ToString("dd/MM/yyyy HH:mm:ss", CultureInfo.InvariantCulture);
        foreach (var key in due)
        {
            using var u = conn.CreateCommand();
            u.Transaction = tx;
            u.CommandText = "UPDATE orders SET is_archived=1, archived_at=$t, v2_modified=1 WHERE source_key=$k AND is_archived=0 AND is_deleted=0";
            u.Parameters.AddWithValue("$t", stamp);
            u.Parameters.AddWithValue("$k", key);
            u.ExecuteNonQuery();
        }
        tx.Commit();
        return due.Count;
    }
}
