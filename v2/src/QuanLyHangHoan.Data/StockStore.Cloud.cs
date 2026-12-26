using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.Data.Sqlite;
using QuanLyHangHoan.Core.Models;
using QuanLyHangHoan.Core.Stock;

namespace QuanLyHangHoan.Data;

/// <summary>
/// Dùng chung sổ với cloud cho phần điện thoại cần khi máy tính tắt: bảng mã, mã đã chọn tay, số kệ và hàng hoàn đã xử lý.
/// Bảng stock_cloud nhớ món nào hai bên đã biết, để không cộng hai lần và để hoàn tác ở máy tính truyền lên được.
/// </summary>
public sealed partial class StockStore
{
    internal const string CloudTables = "CREATE TABLE IF NOT EXISTS stock_cloud (key TEXT PRIMARY KEY, outcome INTEGER NOT NULL);";
    private static readonly string[] Outcomes = ["clean", "dirty", "claim"];

    /// <summary>Thứ cần gửi lên (PUT /stock/catalog); null = chưa có bảng mã hoặc cloud đã có đúng bản này.</summary>
    public (JsonObject Body, string Hash)? CloudCatalog()
    {
        lock (_lock)
        {
            using var c = Open();
            var codes = ReadCodes(c, null);
            if (codes.Count == 0) return null;
            var skus = new JsonArray(codes.OrderBy(x => x.Sub, StringComparer.Ordinal)
                .Select(x => (JsonNode)new JsonObject { ["sub"] = x.Sub, ["main"] = x.Main, ["color"] = x.Color, ["size"] = x.Size, ["name"] = x.Name }).ToArray());
            var map = new JsonArray(ReadUnits(c, null).Where(x => x.Value.StartsWith(SkuPrefix, StringComparison.Ordinal)).OrderBy(x => x.Key, StringComparer.Ordinal)
                .Select(x => (JsonNode)new JsonObject { ["variantId"] = x.Key, ["sub"] = x.Value[SkuPrefix.Length..] }).ToArray());
            var aliases = new JsonArray(Rows(c, null, "SELECT key, sub FROM stock_item_aliases ORDER BY key", r => (JsonNode)new JsonObject { ["key"] = r.GetString(0), ["sub"] = r.GetString(1) }).ToArray());
            var shelves = new JsonArray(Rows(c, null, "SELECT code, variant_id FROM stock_shelves ORDER BY code", r => (Code: r.GetString(0), Variant: r.GetString(1)))
                .Where(x => x.Variant.StartsWith(SkuPrefix, StringComparison.Ordinal))
                .Select(x => (JsonNode)new JsonObject { ["code"] = x.Code, ["sub"] = x.Variant[SkuPrefix.Length..] }).ToArray());
            var body = new JsonObject { ["skus"] = skus, ["map"] = map, ["aliases"] = aliases, ["shelves"] = shelves };
            if (Meta(c, null, "baseline") is { } b) body["baseline"] = new DateTimeOffset(P(b)!.Value).ToUnixTimeMilliseconds();
            var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(body.ToJsonString())));
            return Meta(c, null, "cloud_catalog") == hash ? null : (body, hash);
        }
    }

    public void CloudCatalogSent(string hash) => Write((c, tx) => { SetMeta(c, tx, "cloud_catalog", hash); return ""; });

    public long CloudSince
    {
        get { lock (_lock) { using var c = Open(); return long.TryParse(Meta(c, null, "cloud_since"), out var v) ? v : 0; } }
    }

    /// <summary>Áp những gì làm trên điện thoại (GET /stock/decisions). Trả về số thay đổi ở máy này.</summary>
    public int ApplyCloud(JsonObject page, IReadOnlyDictionary<string, Order> orders, DateTime now)
    {
        var changed = 0;
        Write((c, tx) =>
        {
            var known = ReadCodes(c, tx).Select(x => x.Sub).ToHashSet(StringComparer.Ordinal);
            foreach (var a in page["aliases"] as JsonArray ?? [])
            {
                var (key, sub) = (a!["key"]!.GetValue<string>(), a["sub"]!.GetValue<string>());
                if (known.Contains(sub)) changed += Exec(c, tx, "INSERT INTO stock_item_aliases VALUES ($k,$s) ON CONFLICT(key) DO UPDATE SET sub=$s WHERE sub<>$s", ("$k", key), ("$s", sub));
            }
            foreach (var s in page["shelves"] as JsonArray ?? [])
            {
                var (code, sub) = (s!["code"]!.GetValue<string>(), s["sub"]!.GetValue<string>());
                if (!known.Contains(sub) || Rows(c, tx, "SELECT 1 FROM stock_docs WHERE kind='unshelve' AND extra LIKE $x LIMIT 1", x => 1, ("$x", $"%\"{code}\"%")).Count > 0) continue;   // đã xóa ở máy này; số trùng hoặc mã đã có kệ thì giữ của máy tính, lần gửi sau cloud theo
                changed += Exec(c, tx, "INSERT INTO stock_shelves (code, variant_id) SELECT $c,$v WHERE NOT EXISTS (SELECT 1 FROM stock_shelves WHERE code=$c OR variant_id=$v)",
                    ("$c", code), ("$v", SkuPrefix + sub));
            }
            long since = long.TryParse(Meta(c, tx, "cloud_since"), out var v) ? v : 0;
            foreach (var r in page["returns"] as JsonArray ?? [])
            {
                var (parcel, sub) = (r!["parcelId"]!.GetValue<string>(), r["sub"]!.GetValue<string>());
                if (!known.Contains(sub)) break;   // bảng mã máy này cũ hơn: để lần sau, không nhảy qua
                var variant = SkuPrefix + sub;
                var key = parcel + "|" + variant;
                var qty = r["qty"]!.GetValue<int>();
                var outcome = (ReturnOutcome)Math.Max(0, Array.IndexOf(Outcomes, r["outcome"]!.GetValue<string>()));
                if (Rows(c, tx, "SELECT 1 FROM stock_returns WHERE key=$k", x => 1, ("$k", key)).Count == 0)
                {
                    var order = orders.GetValueOrDefault(parcel);
                    var orderId = order?.OrderId ?? parcel;
                    var tracking = order is null ? "" : order.ReturnTrack.Length > 0 ? order.ReturnTrack : order.Track;
                    var doc = NewDoc(c, tx, StockMoveKind.Return, now, $"Xử lý trên điện thoại (đơn {orderId})");
                    if (outcome == ReturnOutcome.Clean) { ShelfOf(c, tx, variant); Move(c, tx, doc, variant, qty, 0, orderId, ShelfPlace); }
                    else Move(c, tx, doc, variant, 0, outcome == ReturnOutcome.Dirty ? qty : 0, orderId);
                    Exec(c, tx, "INSERT INTO stock_returns (key, variant_id, qty, outcome, order_id, tracking, at, doc_id) VALUES ($k,$v,$q,$o,$i,$t,$a,$d)",
                        ("$k", key), ("$v", variant), ("$q", qty), ("$o", (int)outcome), ("$i", orderId), ("$t", tracking), ("$a", T(now)), ("$d", doc));
                    changed++;
                }
                Exec(c, tx, "INSERT OR IGNORE INTO stock_cloud VALUES ($k,$o)", ("$k", key), ("$o", (int)outcome));
                since = Math.Max(since, r["at"]!.GetValue<long>());
            }
            changed += ApplyDocs(c, tx, page["docs"] as JsonArray);
            SetMeta(c, tx, "cloud_since", since.ToString(System.Globalization.CultureInfo.InvariantCulture));
            return "";
        });
        return changed;
    }

    /// <summary>Việc làm ở máy tính mà cloud chưa biết. Outcome -1 = đã hoàn tác.</summary>
    public IReadOnlyList<(string Key, int Outcome, JsonObject Op)> CloudPending()
    {
        lock (_lock)
        {
            using var c = Open();
            var sent = Rows(c, null, "SELECT key, outcome FROM stock_cloud", r => (r.GetString(0), r.GetInt32(1))).ToDictionary(x => x.Item1, x => x.Item2);
            var local = Rows(c, null, "SELECT key, qty, outcome FROM stock_returns ORDER BY at", r => (Key: r.GetString(0), Qty: r.GetInt32(1), Outcome: r.GetInt32(2)));
            var result = new List<(string, int, JsonObject)>();
            void Add(string key, int outcome, string type, Action<JsonObject>? more = null)
            {
                var at = key.LastIndexOf("|" + SkuPrefix, StringComparison.Ordinal);
                if (at <= 0) return;   // hàng ghi theo phân loại Shopee (chưa có bảng mã): cloud không biết
                var op = new JsonObject { ["opId"] = Guid.NewGuid().ToString(), ["type"] = type, ["parcelId"] = key[..at], ["sub"] = key[(at + 1 + SkuPrefix.Length)..] };
                more?.Invoke(op);
                result.Add((key, outcome, op));
            }
            foreach (var x in local)
                if (!sent.TryGetValue(x.Key, out var old)) Add(x.Key, x.Outcome, "returnIn", op => { op["qty"] = x.Qty; op["outcome"] = Outcomes[x.Outcome]; });
                else if (old == (int)ReturnOutcome.Dirty && x.Outcome == (int)ReturnOutcome.Clean) Add(x.Key, x.Outcome, "returnRepair");
            var here = local.Select(x => x.Key).ToHashSet(StringComparer.Ordinal);
            foreach (var key in sent.Keys.Where(k => !here.Contains(k))) Add(key, -1, "returnUndo");
            return result;
        }
    }

    public void CloudSent(string key, int outcome) => Write((c, tx) =>
    {
        if (outcome < 0) Exec(c, tx, "DELETE FROM stock_cloud WHERE key=$k", ("$k", key));
        else Exec(c, tx, "INSERT OR REPLACE INTO stock_cloud VALUES ($k,$o)", ("$k", key), ("$o", outcome));
        return "";
    });
}
