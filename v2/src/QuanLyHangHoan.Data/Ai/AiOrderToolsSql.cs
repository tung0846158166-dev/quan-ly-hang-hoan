using System.Text.Json.Nodes;
using QuanLyHangHoan.Core.Models;

namespace QuanLyHangHoan.Data.Ai;

/// <summary>Công cụ tra cứu chính của AI (01/01/2027): một câu SELECT trên bản sao chỉ đọc <see cref="AiDatabase"/>.</summary>
public sealed partial class AiOrderTools
{
    private AiDatabase? _sqlDb;

    private static IEnumerable<JsonObject> SqlTools()
    {
        yield return Tool("tra_cuu", "Chạy câu SELECT SQLite (nhiều câu thì cách nhau bằng ;) trên dữ liệu đơn (bảng kien, mon, nhat_ky, da_xoa). Dùng cho mọi số liệu và danh sách.",
            new JsonObject { ["sql"] = Prop("string", "câu SELECT") }, "sql");
    }

    private AiToolResult RunSql(JsonObject a)
    {
        _sqlDb ??= new AiDatabase(Load(), _activity?.Invoke(3000, "", "") ?? Array.Empty<AuditEntry>(), _clock());
        var found = new List<Order>();
        var json = _sqlDb.Query(Str(a, "sql"), found);
        foreach (var o in found) _seen[o.Id] = o;
        return new(json, found.Select(o => new AiOrderRef(o.Id, o.OrderId, string.IsNullOrEmpty(o.Track) ? o.ReturnTrack : o.Track, o.Status)).ToList());
    }
}
