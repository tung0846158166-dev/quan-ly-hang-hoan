using System.Text.Json.Nodes;
using Microsoft.Data.Sqlite;
using QuanLyHangHoan.Core.Stock;

namespace QuanLyHangHoan.Data;

/// <summary>
/// Một sổ chung cho máy tính và điện thoại (27/12/2026): mỗi phiếu có số riêng, hai bên gửi phiếu cho nhau và mỗi phiếu chỉ được ghi một lần.
/// Hàng hoàn không đi đường này: đã trao đổi theo từng kiện (stock_returns).
/// </summary>
public sealed partial class StockStore
{
    private const string PostedKinds = "'in','out','sold','count','damaged','shelve','shelfcount','unshelve','bagloc'";

    private static void CreateSharedColumns(SqliteConnection c)
    {
        var have = Rows(c, null, "SELECT name FROM pragma_table_info('stock_docs')", r => r.GetString(0));
        if (!have.Contains("who")) Exec(c, null, "ALTER TABLE stock_docs ADD COLUMN who TEXT NOT NULL DEFAULT ''");
        if (!have.Contains("extra")) Exec(c, null, "ALTER TABLE stock_docs ADD COLUMN extra TEXT NOT NULL DEFAULT ''");
        if (!have.Contains("shared")) Exec(c, null, "ALTER TABLE stock_docs ADD COLUMN shared INTEGER NOT NULL DEFAULT 0");   // 1 = cloud đã có
    }

    /// <summary>Tên người đang làm ở máy này, ghi vào mỗi phiếu mới.</summary>
    public string Who
    {
        get { lock (_lock) { using var c = Open(); return Meta(c, null, "who") ?? ""; } }
        set => Write((c, tx) => { SetMeta(c, tx, "who", value.Trim()); return ""; });
    }

    private static JsonObject BagJson(int no, string location) => new() { ["no"] = no, ["location"] = location.Trim().ToUpperInvariant() };

    private static void SetExtra(SqliteConnection c, SqliteTransaction tx, string doc, string name, IEnumerable<JsonNode> values) =>
        Exec(c, tx, "UPDATE stock_docs SET extra=$e WHERE id=$d", ("$e", new JsonObject { [name] = new JsonArray(values.ToArray()) }.ToJsonString()), ("$d", doc));

    private static Dictionary<string, DateTime> LastCounted(SqliteConnection c, Func<string, string> unit) =>
        Rows(c, null, "SELECT m.variant_id, MAX(d.at) FROM stock_moves m JOIN stock_docs d ON d.id=m.doc_id WHERE d.kind IN ('count','shelfcount') AND d.undone_at IS NULL GROUP BY m.variant_id",
            r => (Unit: unit(r.GetString(0)), At: P(r.GetString(1))!.Value)).GroupBy(x => x.Unit).ToDictionary(g => g.Key, g => g.Max(x => x.At), StringComparer.Ordinal);

    public long CloudDocsSince
    {
        get { lock (_lock) { using var c = Open(); return long.TryParse(Meta(c, null, "cloud_docs"), out var v) ? v : 0; } }
    }

    /// <summary>Phiếu ở máy này mà cloud chưa có, cũ trước. Hoàn tác phiếu hàng hoàn đi đường riêng nên không nằm ở đây.</summary>
    public IReadOnlyList<(string Id, JsonObject Op)> CloudDocs()
    {
        lock (_lock)
        {
            using var c = Open();
            if (Rows(c, null, "SELECT 1 FROM stock_skus LIMIT 1", r => 1).Count == 0) return [];   // chưa có bảng mã thì cloud chưa có sổ
            var docs = Rows(c, null, $"""
                SELECT id, kind, at, note, who, extra FROM stock_docs d WHERE shared=0 AND (kind IN ({PostedKinds})
                    OR kind='undo' AND EXISTS (SELECT 1 FROM stock_moves m JOIN stock_docs o ON o.id=m.ref WHERE m.doc_id=d.id AND o.kind IN ({PostedKinds})))
                ORDER BY rowid LIMIT 200
                """, r => (Id: r.GetString(0), Kind: r.GetString(1), At: P(r.GetString(2))!.Value, Note: r.GetString(3), Who: r.GetString(4), Extra: r.GetString(5)));
            return docs.Select(d => (d.Id, new JsonObject
            {
                ["opId"] = "doc-" + d.Id, ["type"] = "postDoc", ["docId"] = d.Id, ["kind"] = d.Kind, ["at"] = new DateTimeOffset(d.At).ToUnixTimeMilliseconds(),
                ["note"] = d.Note, ["who"] = d.Who, ["extra"] = d.Extra.Length > 0 ? JsonNode.Parse(d.Extra) : new JsonObject(),
                ["moves"] = new JsonArray(Rows(c, null, "SELECT variant_id, good, damaged, place, ref FROM stock_moves WHERE doc_id=$d ORDER BY id", r => (JsonNode)new JsonObject
                {
                    ["sub"] = CloudKey(r.GetString(0)), ["good"] = r.GetInt32(1), ["damaged"] = r.GetInt32(2), ["place"] = r.GetString(3), ["ref"] = r.GetString(4),
                }, ("$d", d.Id)).ToArray()),
            })).ToList();
        }
    }

    public void CloudDocSent(string id) => Write((c, tx) => Exec(c, tx, "UPDATE stock_docs SET shared=1 WHERE id=$d", ("$d", id)));

    // cloud ghi mã phụ trần; phân loại chưa nhận ra mã thì "v:<phân loại>", ghép xong tự cộng vào mã
    private static string CloudKey(string variant) => variant.StartsWith(SkuPrefix, StringComparison.Ordinal) ? variant[SkuPrefix.Length..] : "v:" + variant;
    private static string LocalKey(string sub) => sub.StartsWith("v:", StringComparison.Ordinal) ? sub[2..] : SkuPrefix + sub;

    /// <summary>Ghi phiếu của điện thoại hoặc máy khác vào sổ này. Phiếu đã có (kể cả của chính máy này) thì bỏ qua.</summary>
    private static int ApplyDocs(SqliteConnection c, SqliteTransaction tx, JsonArray? docs)
    {
        var changed = 0;
        foreach (var d in docs ?? [])
        {
            var id = d!["id"]!.GetValue<string>();
            var moves = d["moves"]!.AsArray();
            // tên loại phiếu của cloud -> của máy này; đếm trên điện thoại là đếm một kệ
            var fromPc = Rows(c, tx, "SELECT 1 FROM stock_docs WHERE id=$d", r => 1, ("$d", id)).Count > 0;
            if (!fromPc)
            {
                var kind = d["kind"]!.GetValue<string>() switch { "receive" => StockMoveKind.In, "count" when id.Contains(':') => StockMoveKind.ShelfCount, var k => k };
                Exec(c, tx, "INSERT INTO stock_docs (id, kind, at, note, who, extra, shared) VALUES ($i,$k,$a,$n,$w,$e,1)", ("$i", id), ("$k", kind),
                    ("$a", T(DateTimeOffset.FromUnixTimeMilliseconds(d["at"]!.GetValue<long>()).LocalDateTime)), ("$n", d["note"]?.GetValue<string>() ?? ""),
                    ("$w", d["who"]?.GetValue<string>() ?? ""), ("$e", d["extra"]?.ToJsonString() ?? ""));
                foreach (var m in moves)
                    Move(c, tx, id, LocalKey(m!["sub"]!.GetValue<string>()), m["good"]!.GetValue<int>(), m["damaged"]!.GetValue<int>(), m["ref"]?.GetValue<string>() ?? "", m["place"]!.GetValue<string>());
                foreach (var b in d["extra"]?["bags"] as JsonArray ?? [])
                    Exec(c, tx, "INSERT INTO stock_bags VALUES ($n,$l,$a) ON CONFLICT(no) DO UPDATE SET location=$l", ("$n", b!["no"]!.GetValue<int>()),
                        ("$l", b["location"]?.GetValue<string>() ?? ""), ("$a", T(DateTimeOffset.FromUnixTimeMilliseconds(d["at"]!.GetValue<long>()).LocalDateTime)));
                foreach (var code in d["extra"]?["removed"] as JsonArray ?? [])
                    Exec(c, tx, "DELETE FROM stock_shelves WHERE code=$c", ("$c", code!.GetValue<string>()));
                if (kind == StockMoveKind.Undo && moves.Count > 0)
                    Exec(c, tx, "UPDATE stock_docs SET undone_at=$t WHERE id=$d AND undone_at IS NULL", ("$t", T(DateTimeOffset.FromUnixTimeMilliseconds(d["at"]!.GetValue<long>()).LocalDateTime)), ("$d", moves[0]!["ref"]!.GetValue<string>()));
                changed++;
            }
            SetMeta(c, tx, "cloud_docs", d["seq"]!.GetValue<long>().ToString(System.Globalization.CultureInfo.InvariantCulture));
        }
        return changed;
    }
}
