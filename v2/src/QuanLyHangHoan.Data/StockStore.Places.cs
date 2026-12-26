using System.Globalization;
using Microsoft.Data.Sqlite;
using QuanLyHangHoan.Core.Models;
using QuanLyHangHoan.Core.Stock;

namespace QuanLyHangHoan.Data;

public sealed record BagLine(string VariantId, int Qty);

/// <summary>Một bao sắp nhập.</summary>
public sealed record NewBag(string Location, IReadOnlyList<BagLine> Lines);

public sealed record StockBag(int No, string Location, DateTime At, IReadOnlyList<BagLine> Lines)
{
    public int Units => Lines.Sum(l => l.Qty);
}

public sealed record StockShelf(string Code, string VariantId, int Qty);

public enum ReturnOutcome { Clean, Dirty, Claim }

public sealed record PendingReturn(string Key, string VariantId, int Qty, bool LooksDamaged, Order Order);

public sealed record DecidedReturn(string Key, string VariantId, int Qty, ReturnOutcome Outcome, string OrderId, string Tracking, DateTime At);

/// <summary>
/// Vị trí hàng (19/12/2026, theo quy trình chủ shop vẽ): "B{số}" = bao trong kho, "K" = kệ (mỗi phân loại một kệ), "" = chưa xếp.
/// Tổng tồn = cộng mọi vị trí. Bán ra lấy trên kệ trước, rồi hàng chưa xếp, rồi bao cũ nhất.
/// </summary>
public sealed partial class StockStore
{
    private const string ShelfPlace = "K";
    private static readonly string[] SoldOrder = [ShelfPlace, ""];
    private static readonly string[] CountOrder = ["", ShelfPlace];

    private static void CreatePlaceTables(SqliteConnection c)
    {
        if (!Rows(c, null, "SELECT name FROM pragma_table_info('stock_moves')", r => r.GetString(0)).Contains("place"))
            Exec(c, null, "ALTER TABLE stock_moves ADD COLUMN place TEXT NOT NULL DEFAULT ''");
        Exec(c, null, """
            CREATE TABLE IF NOT EXISTS stock_bags (no INTEGER PRIMARY KEY, location TEXT NOT NULL, at TEXT NOT NULL);
            CREATE TABLE IF NOT EXISTS stock_shelves (code TEXT PRIMARY KEY, variant_id TEXT NOT NULL UNIQUE);
            CREATE TABLE IF NOT EXISTS stock_returns (key TEXT PRIMARY KEY, variant_id TEXT NOT NULL, qty INTEGER NOT NULL, outcome INTEGER NOT NULL,
                order_id TEXT NOT NULL, tracking TEXT NOT NULL, at TEXT NOT NULL, doc_id TEXT NOT NULL, prev_doc TEXT NOT NULL DEFAULT '');
            """);
    }

    private static int PlaceQty(SqliteConnection c, SqliteTransaction? tx, string variant, string place) =>
        Rows(c, tx, $"SELECT COALESCE(SUM(good),0) FROM stock_moves WHERE variant_id IN {SameUnit} AND place=$p AND {NoOpening}", r => r.GetInt32(0), ("$v", variant), ("$p", place)).Single();

    /// <summary>Trừ hàng theo thứ tự vị trí rồi tới bao cũ nhất; thiếu thì ghi âm vào "chưa xếp" để còn thấy mà kiểm kê.</summary>
    private static void Draw(SqliteConnection c, SqliteTransaction tx, string doc, string variant, int qty, string reference, string[] order)
    {
        var bags = Rows(c, tx, $"SELECT place FROM stock_moves WHERE variant_id IN {SameUnit} AND place LIKE 'B%' GROUP BY place HAVING SUM(good)>0 ORDER BY CAST(SUBSTR(place,2) AS INTEGER)",
            r => r.GetString(0), ("$v", variant));
        foreach (var place in order.Concat(bags))
        {
            var take = Math.Min(qty, Math.Max(0, PlaceQty(c, tx, variant, place)));
            if (take == 0) continue;
            Move(c, tx, doc, variant, -take, 0, reference, place);
            if ((qty -= take) == 0) return;
        }
        if (qty > 0) Move(c, tx, doc, variant, -qty, 0, reference);
    }

    private static void RequireVariant(SqliteConnection c, SqliteTransaction tx, string variant)
    {
        if (Rows(c, tx, "SELECT 1 FROM stock_variants WHERE id=$v UNION ALL SELECT 1 FROM stock_skus WHERE $prefix || sub=$v", r => 1, ("$v", variant), ("$prefix", SkuPrefix)).Count == 0)
            throw new InvalidOperationException("Không có loại hàng này trong sổ kho: " + variant);
    }

    private T Write<T>(Func<SqliteConnection, SqliteTransaction, T> work)
    {
        lock (_lock)
        {
            using var c = Open();
            using var tx = c.BeginTransaction();
            var result = work(c, tx);
            tx.Commit();
            return result;
        }
    }

    // ---- bao

    /// <summary>Nhập bao (một phiếu cho nhiều bao). Trả về số bao app tự đánh.</summary>
    public IReadOnlyList<int> ReceiveBags(IReadOnlyList<NewBag> bags, bool existing, string note, DateTime now)
    {
        if (bags.Count == 0 || bags.Any(b => b.Lines.Count == 0)) throw new InvalidOperationException("Có bao chưa có số lượng.");
        if (bags.Any(b => b.Lines.Any(l => l.Qty <= 0))) throw new InvalidOperationException("Số lượng phải lớn hơn 0.");
        if (bags.Any(b => b.Location.Trim().Length == 0)) throw new InvalidOperationException("Có bao chưa ghi vị trí.");
        return Write((c, tx) =>
        {
            var doc = NewDoc(c, tx, StockMoveKind.In, now, note.Trim());
            var no = Rows(c, tx, "SELECT COALESCE(MAX(no),0) FROM stock_bags", r => r.GetInt32(0)).Single();
            var numbers = new List<int>();
            foreach (var bag in bags)
            {
                Exec(c, tx, "INSERT INTO stock_bags VALUES ($n,$l,$a)", ("$n", ++no), ("$l", bag.Location.Trim().ToUpperInvariant()), ("$a", T(now)));
                numbers.Add(no);
                foreach (var l in bag.Lines)
                {
                    RequireVariant(c, tx, l.VariantId);
                    if (existing && Math.Min(l.Qty, Math.Max(0, PlaceQty(c, tx, l.VariantId, ""))) is > 0 and var had)
                        Move(c, tx, doc, l.VariantId, -had, 0, "xếp vào bao " + no);
                    Move(c, tx, doc, l.VariantId, l.Qty, 0, "", "B" + no);
                }
            }
            SetExtra(c, tx, doc, "bags", bags.Select((b, i) => (System.Text.Json.Nodes.JsonNode)BagJson(numbers[i], b.Location)));
            return (IReadOnlyList<int>)numbers;
        });
    }

    public void SetBagLocation(int no, string location, DateTime? now = null)
    {
        if (location.Trim().Length == 0) throw new InvalidOperationException("Chưa ghi vị trí.");
        Write((c, tx) =>
        {
            if (Exec(c, tx, "UPDATE stock_bags SET location=$l WHERE no=$n AND location<>$l", ("$l", location.Trim().ToUpperInvariant()), ("$n", no)) == 0) return 0;
            var doc = NewDoc(c, tx, StockMoveKind.BagLocation, now ?? DateTime.Now, $"Bao {no} chuyển tới {location.Trim().ToUpperInvariant()}");
            SetExtra(c, tx, doc, "bags", [BagJson(no, location)]);
            return 1;
        });
    }

    // ---- kệ

    /// <summary>Kệ của một loại hàng; chưa có thì tạo (mã K-01, K-02…).</summary>
    public string AddShelf(string variantId) => Write((c, tx) => ShelfOf(c, tx, variantId));

    private static string ShelfOf(SqliteConnection c, SqliteTransaction tx, string variantId)
    {
        if (Rows(c, tx, $"SELECT code FROM stock_shelves WHERE variant_id IN {SameUnit}", r => r.GetString(0), ("$v", variantId)).FirstOrDefault() is { } code) return code;
        RequireVariant(c, tx, variantId);
        // số kệ đã xóa không cấp lại, để tem cũ không chỉ nhầm sang loại hàng khác
        var next = Math.Max(Rows(c, tx, "SELECT COALESCE(MAX(CAST(SUBSTR(code,3) AS INTEGER)),0) FROM stock_shelves", r => r.GetInt32(0)).Single(),
            int.TryParse(Meta(c, tx, "last_shelf"), out var last) ? last : 0) + 1;
        code = $"K-{next:00}";
        Exec(c, tx, "INSERT INTO stock_shelves VALUES ($c,$v)", ("$c", code), ("$v", variantId));
        return code;
    }

    /// <summary>Xóa kệ. Hàng còn trên kệ chuyển về "chưa xếp", tổng tồn không đổi. Trả về số cái đã chuyển.</summary>
    public int RemoveShelf(string variantId, DateTime now) => Write((c, tx) =>
    {
        var codes = Rows(c, tx, $"SELECT code FROM stock_shelves WHERE variant_id IN {SameUnit}", r => r.GetString(0), ("$v", variantId));
        if (codes.Count == 0) return 0;
        var qty = PlaceQty(c, tx, variantId, ShelfPlace);
        var doc = NewDoc(c, tx, StockMoveKind.Unshelve, now, $"Xóa kệ {string.Join(", ", codes)}" + (qty > 0 ? $", {qty} cái về chưa xếp" : ""));
        if (qty != 0)
        {
            Move(c, tx, doc, variantId, -qty, 0, codes[0], ShelfPlace);
            Move(c, tx, doc, variantId, qty, 0, codes[0]);
        }
        SetExtra(c, tx, doc, "removed", codes.Select(x => (System.Text.Json.Nodes.JsonNode)System.Text.Json.Nodes.JsonValue.Create(x)!));
        var used = Math.Max(codes.Max(x => int.Parse(x[2..])), int.TryParse(Meta(c, tx, "last_shelf"), out var last) ? last : 0);
        SetMeta(c, tx, "last_shelf", used.ToString(CultureInfo.InvariantCulture));
        Exec(c, tx, $"DELETE FROM stock_shelves WHERE variant_id IN {SameUnit}", ("$v", variantId));
        return qty;
    });

    /// <summary>Lấy từ bao ra kệ của đúng loại hàng đó. Tổng tồn không đổi.</summary>
    public string MoveToShelf(int bagNo, string variantId, int qty, DateTime now)
    {
        if (qty <= 0) throw new InvalidOperationException("Số lượng phải lớn hơn 0.");
        return Write((c, tx) =>
        {
            var has = PlaceQty(c, tx, variantId, "B" + bagNo);
            if (qty > has) throw new InvalidOperationException($"Bao {bagNo} chỉ còn {has} cái loại này.");
            var code = ShelfOf(c, tx, variantId);
            var doc = NewDoc(c, tx, StockMoveKind.Shelve, now, $"{qty} cái từ bao {bagNo} ra kệ {code}");
            Move(c, tx, doc, variantId, -qty, 0, code, "B" + bagNo);
            Move(c, tx, doc, variantId, qty, 0, code, ShelfPlace);
            return doc;
        });
    }

    /// <summary>Bỏ hàng vào kệ: lấy từ bao cũ nhất trước, thiếu thì lấy hàng chưa xếp. Tổng tồn không đổi.</summary>
    public string FillShelf(string variantId, int qty, DateTime now)
    {
        if (qty <= 0) throw new InvalidOperationException("Số lượng phải lớn hơn 0.");
        return Write((c, tx) =>
        {
            var code = ShelfOf(c, tx, variantId);
            var bags = Rows(c, tx, $"SELECT place FROM stock_moves WHERE variant_id IN {SameUnit} AND place LIKE 'B%' GROUP BY place HAVING SUM(good)>0 ORDER BY CAST(SUBSTR(place,2) AS INTEGER)",
                r => r.GetString(0), ("$v", variantId));
            var sources = bags.Append("").Select(p => (Place: p, Has: Math.Max(0, PlaceQty(c, tx, variantId, p)))).Where(x => x.Has > 0).ToList();
            var all = sources.Sum(x => x.Has);
            if (qty > all) throw new InvalidOperationException($"Ngoài kệ chỉ còn {all} cái loại này (trong bao và chưa xếp).");
            var doc = NewDoc(c, tx, StockMoveKind.Shelve, now, $"{qty} cái vào kệ {code}");
            var left = qty;
            foreach (var (place, has) in sources)
            {
                var take = Math.Min(left, has);
                Move(c, tx, doc, variantId, -take, 0, code, place);
                Move(c, tx, doc, variantId, take, 0, code, ShelfPlace);
                if ((left -= take) == 0) break;
            }
            return doc;
        });
    }

    /// <summary>Đếm lại một kệ. Nhiều hơn sổ: lấy từ "chưa xếp" trước, phần dư là hàng thừa. Ít hơn: tổng tồn giảm.</summary>
    public string? CountShelf(string variantId, int counted, DateTime now)
    {
        if (counted < 0) throw new InvalidOperationException("Số đếm không được âm.");
        return Write((c, tx) =>
        {
            var code = ShelfOf(c, tx, variantId);
            var diff = counted - PlaceQty(c, tx, variantId, ShelfPlace);
            // đếm đúng bằng sổ vẫn ghi phiếu (chênh 0) để biết kệ này đã đếm
            var doc = NewDoc(c, tx, StockMoveKind.ShelfCount, now, $"Kệ {code}: đếm {counted}");
            if (diff > 0 && Math.Min(diff, Math.Max(0, PlaceQty(c, tx, variantId, ""))) is > 0 and var loose)
                Move(c, tx, doc, variantId, -loose, 0, code);
            Move(c, tx, doc, variantId, diff, 0, code, ShelfPlace);
            return doc;
        });
    }

    // ---- hàng hoàn

    /// <summary>Ghi tình trạng một món hàng hoàn. Một món chỉ ghi được một lần (bấm hai lần không cộng hai lần).</summary>
    public string? DecideReturn(PendingReturn item, ReturnOutcome outcome, DateTime now) => Write((c, tx) =>
    {
        if (Rows(c, tx, "SELECT 1 FROM stock_returns WHERE key=$k", r => 1, ("$k", item.Key)).Count > 0) return null;
        RequireVariant(c, tx, item.VariantId);
        var note = outcome switch { ReturnOutcome.Clean => "Sạch đẹp, vào kệ " + ShelfOf(c, tx, item.VariantId), ReturnOutcome.Dirty => "Rách, bẩn, chờ xử lý", _ => "Sai, thiếu, lỗi, giữ riêng" };
        var doc = NewDoc(c, tx, StockMoveKind.Return, now, $"{note} (đơn {item.Order.OrderId})");
        if (outcome == ReturnOutcome.Clean) Move(c, tx, doc, item.VariantId, item.Qty, 0, item.Order.OrderId, ShelfPlace);
        else if (outcome == ReturnOutcome.Dirty) Move(c, tx, doc, item.VariantId, 0, item.Qty, item.Order.OrderId);
        else Move(c, tx, doc, item.VariantId, 0, 0, item.Order.OrderId);
        var tracking = item.Order.ReturnTrack.Length > 0 ? item.Order.ReturnTrack : item.Order.Track;
        Exec(c, tx, "INSERT INTO stock_returns (key, variant_id, qty, outcome, order_id, tracking, at, doc_id) VALUES ($k,$v,$q,$o,$i,$t,$a,$d)",
            ("$k", item.Key), ("$v", item.VariantId), ("$q", item.Qty), ("$o", (int)outcome), ("$i", item.Order.OrderId), ("$t", tracking), ("$a", T(now)), ("$d", doc));
        return doc;
    });

    /// <summary>Hàng rách / bẩn đã xử lý xong: đưa vào kệ.</summary>
    public string? Repair(string key, DateTime now) => Write((c, tx) =>
    {
        var row = Rows(c, tx, "SELECT variant_id, qty, order_id, doc_id FROM stock_returns WHERE key=$k AND outcome=$o",
            r => (Variant: r.GetString(0), Qty: r.GetInt32(1), Order: r.GetString(2), Doc: r.GetString(3)), ("$k", key), ("$o", (int)ReturnOutcome.Dirty));
        if (row.Count == 0) return null;
        var x = row[0];
        var doc = NewDoc(c, tx, StockMoveKind.Repaired, now, $"Vào kệ {ShelfOf(c, tx, x.Variant)} (đơn {x.Order})");
        Move(c, tx, doc, x.Variant, 0, -x.Qty, x.Order);
        Move(c, tx, doc, x.Variant, x.Qty, 0, x.Order, ShelfPlace);
        Exec(c, tx, "UPDATE stock_returns SET outcome=$o, doc_id=$d, prev_doc=$p WHERE key=$k", ("$o", (int)ReturnOutcome.Clean), ("$d", doc), ("$p", x.Doc), ("$k", key));
        return doc;
    });

    /// <summary>Chạy trong giao dịch hoàn tác, sau khi đã ghi các dòng ngược dấu. Ném lỗi = hủy cả hoàn tác.</summary>
    private static void UndoPlaces(SqliteConnection c, SqliteTransaction tx, string kind, string docId, string undoDoc)
    {
        if (kind == StockMoveKind.Return && Exec(c, tx, "DELETE FROM stock_returns WHERE doc_id=$d", ("$d", docId)) == 0)
            throw new InvalidOperationException("Hàng này đã xử lý tiếp. Hoàn tác phiếu mới hơn trước.");
        if (kind == StockMoveKind.Repaired && Exec(c, tx, "UPDATE stock_returns SET outcome=$o, doc_id=prev_doc, prev_doc='' WHERE doc_id=$d", ("$o", (int)ReturnOutcome.Dirty), ("$d", docId)) == 0)
            throw new InvalidOperationException("Không hoàn tác được phiếu này.");
        var short_ = Rows(c, tx, """
            SELECT m.variant_id FROM stock_moves m WHERE m.place<>'' AND EXISTS (SELECT 1 FROM stock_moves u WHERE u.doc_id=$u AND COALESCE((SELECT unit FROM stock_units s WHERE s.variant_id=u.variant_id), u.variant_id)=COALESCE((SELECT unit FROM stock_units s WHERE s.variant_id=m.variant_id), m.variant_id) AND u.place=m.place AND u.good<0)
            GROUP BY COALESCE((SELECT unit FROM stock_units s WHERE s.variant_id=m.variant_id), m.variant_id), m.place HAVING SUM(m.good)<0
            """, r => r.GetString(0), ("$u", undoDoc));
        if (short_.Count > 0) throw new InvalidOperationException("Hàng của phiếu này đã được lấy đi (ra kệ hoặc đã bán), không hoàn tác được. Dùng Kiểm kê để chỉnh số.");
    }

    // ---- đọc

    private static (Dictionary<string, int> Shelf, Dictionary<string, int> Bagged, List<StockBag> Bags, List<StockShelf> Shelves) LoadPlaces(SqliteConnection c, Func<string, string> unit)
    {
        var rows = Rows(c, null, "SELECT variant_id, place, SUM(good) FROM stock_moves WHERE place<>'' GROUP BY variant_id, place HAVING SUM(good)<>0",
            r => (Variant: r.GetString(0), Place: r.GetString(1), Qty: r.GetInt32(2)))
            .GroupBy(x => (Variant: unit(x.Variant), x.Place)).Select(g => (g.Key.Variant, g.Key.Place, Qty: g.Sum(x => x.Qty))).Where(x => x.Qty != 0).ToList();
        var shelf = rows.Where(x => x.Place == ShelfPlace).ToDictionary(x => x.Variant, x => x.Qty);
        var bagged = rows.Where(x => x.Place != ShelfPlace).GroupBy(x => x.Variant).ToDictionary(g => g.Key, g => g.Sum(x => x.Qty));
        var lines = rows.Where(x => x.Place != ShelfPlace).ToLookup(x => x.Place, x => new BagLine(x.Variant, x.Qty));
        var bags = Rows(c, null, "SELECT no, location, at FROM stock_bags ORDER BY no", r => new StockBag(r.GetInt32(0), r.GetString(1), P(r.GetString(2))!.Value, []))
            .Select(b => b with { Lines = lines["B" + b.No].ToList() }).Where(b => b.Lines.Count > 0).ToList();
        var shelves = Rows(c, null, "SELECT code, variant_id FROM stock_shelves ORDER BY CAST(SUBSTR(code,3) AS INTEGER)",
            r => (Code: r.GetString(0), Variant: unit(r.GetString(1))))
            .DistinctBy(x => x.Variant).Select(x => new StockShelf(x.Code, x.Variant, shelf.GetValueOrDefault(x.Variant))).ToList();
        return (shelf, bagged, bags, shelves);
    }

    private static (List<PendingReturn> Queue, List<DecidedReturn> Held) SplitReturns(SqliteConnection c, IReadOnlyList<StockReturn> matched)
    {
        var decided = Rows(c, null, "SELECT key, variant_id, qty, outcome, order_id, tracking, at FROM stock_returns ORDER BY at DESC",
            r => new DecidedReturn(r.GetString(0), r.GetString(1), r.GetInt32(2), (ReturnOutcome)r.GetInt32(3), r.GetString(4), r.GetString(5), P(r.GetString(6))!.Value));
        var done = decided.Select(d => d.Key).ToHashSet(StringComparer.Ordinal);
        var queue = matched.GroupBy(m => m.Order.Id + "|" + m.VariantId)
            .Where(g => !done.Contains(g.Key))
            .Select(g => new PendingReturn(g.Key, g.First().VariantId, g.Sum(x => x.Qty), g.Any(x => x.Damaged), g.First().Order)).ToList();
        // kiện đã xác nhận dưới mã khác (luật nhận mã / mã chọn tay đổi sau đó) mà đủ số cái: không hỏi lại, không cộng tồn lần hai
        var current = matched.Select(m => m.Order.Id + "|" + m.VariantId).ToHashSet(StringComparer.Ordinal);
        var elsewhere = decided.Where(d => !current.Contains(d.Key) && d.Key.EndsWith("|" + d.VariantId, StringComparison.Ordinal))
            .GroupBy(d => d.Key[..^(d.VariantId.Length + 1)]).ToDictionary(g => g.Key, g => g.Sum(d => d.Qty), StringComparer.Ordinal);
        queue = queue.GroupBy(q => q.Order.Id).Where(g => g.Sum(q => q.Qty) > elsewhere.GetValueOrDefault(g.Key)).SelectMany(g => g).ToList();
        return (queue, decided.Where(d => d.Outcome != ReturnOutcome.Clean).ToList());
    }
}
