using System.Globalization;
using Microsoft.Data.Sqlite;
using QuanLyHangHoan.Core.Models;
using QuanLyHangHoan.Core.Stats;
using QuanLyHangHoan.Core.Stock;

namespace QuanLyHangHoan.Data;

public sealed record StockImportResult(bool First, int Variants, int NewVariants, int SoldUnits, int SoldOrders, IReadOnlyList<string> UnknownStatuses);

public sealed record StockDoc(string Id, string Kind, DateTime At, string Note, int Variants, int Units, int DamagedUnits, DateTime? UndoneAt, string Who = "")
{
    public string KindText => StockMoveKind.Text(Kind);
    public string NoteText => Who.Length == 0 ? Note : Note.Length == 0 ? Who : $"{Note} · {Who}";
    public bool CanUndo => UndoneAt is null && Kind is StockMoveKind.In or StockMoveKind.Count or StockMoveKind.Damaged
        or StockMoveKind.Out or StockMoveKind.Shelve or StockMoveKind.ShelfCount or StockMoveKind.Return or StockMoveKind.Repaired;
}

public sealed record UnknownVariant(string VariantId, string Product, string Label, int ToPick, int Sold30);

public sealed record StockSnapshot(IReadOnlyList<StockCell> Cells, IReadOnlyList<UnmatchedReturn> Unmatched, DateTime? Baseline, DateTime? LastImport)
{
    /// <summary>Các mã phụ trong bảng mã (rỗng = chưa nhập bảng mã, kho theo danh sách Shopee).</summary>
    public IReadOnlyList<string> SubCodes { get; init; } = [];
    /// <summary>Phân loại Shopee chưa nhận ra mã phụ mà đang có đơn hoặc hàng hoàn: không nằm trong kho, chờ gắn mã.</summary>
    public IReadOnlyList<UnknownVariant> Unknown { get; init; } = [];
    /// <summary>Lần đếm gần nhất của từng loại (kiểm kê hoặc đếm kệ, trừ phiếu đã hoàn tác).</summary>
    public IReadOnlyDictionary<string, DateTime> Counted { get; init; } = new Dictionary<string, DateTime>();
    /// <summary>Bao còn hàng, số nhỏ (cũ) trước.</summary>
    public IReadOnlyList<StockBag> Bags { get; init; } = [];
    public IReadOnlyList<StockShelf> Shelves { get; init; } = [];
    /// <summary>Hàng hoàn đã nhận, chờ xác nhận tình trạng (chưa cộng vào kho).</summary>
    public IReadOnlyList<PendingReturn> ReturnQueue { get; init; } = [];
    /// <summary>Hàng bẩn / rách chờ xử lý và hàng sai / thiếu / lỗi giữ riêng.</summary>
    public IReadOnlyList<DecidedReturn> Held { get; init; } = [];
}

/// <summary>Một dòng phiếu. Kiểm kê: Qty = số đếm được, OnHand = số sổ đang thấy.</summary>
public sealed record StockLine(string VariantId, int Qty, int OnHand);

/// <summary>
/// Sổ kho (19/12/2026), tệp RIÊNG stock.db: không chung với dữ liệu hàng hoàn (data.db bị bản sao cloud ghi đè).
/// Mọi thay đổi là một dòng cộng/trừ; không sửa, không xóa dòng cũ (hoàn tác = thêm dòng ngược dấu).
/// Đầu kỳ = tồn Shopee + hàng của đơn chưa gửi (Shopee đã trừ nhưng hàng còn trong kho).
/// </summary>
public sealed partial class StockStore
{
    private readonly string _cs;
    private readonly object _lock = new();

    public StockStore(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        _cs = $"Data Source={path};Pooling=False";
        using var c = Open();
        Exec(c, null, """
            CREATE TABLE IF NOT EXISTS stock_meta (k TEXT PRIMARY KEY, v TEXT NOT NULL);
            CREATE TABLE IF NOT EXISTS stock_variants (id TEXT PRIMARY KEY, item_id TEXT NOT NULL, product TEXT NOT NULL, color TEXT NOT NULL, size TEXT NOT NULL,
                premium INTEGER NOT NULL, shopee_qty INTEGER NOT NULL, price INTEGER NOT NULL, status TEXT NOT NULL);
            CREATE TABLE IF NOT EXISTS stock_sales (order_id TEXT NOT NULL, variant_id TEXT NOT NULL, qty INTEGER NOT NULL, status TEXT NOT NULL, created_at TEXT,
                booked INTEGER NOT NULL DEFAULT 0, PRIMARY KEY (order_id, variant_id));
            CREATE TABLE IF NOT EXISTS stock_docs (id TEXT PRIMARY KEY, kind TEXT NOT NULL, at TEXT NOT NULL, note TEXT NOT NULL, undone_at TEXT);
            CREATE TABLE IF NOT EXISTS stock_moves (id INTEGER PRIMARY KEY AUTOINCREMENT, doc_id TEXT NOT NULL, variant_id TEXT NOT NULL,
                good INTEGER NOT NULL, damaged INTEGER NOT NULL DEFAULT 0, ref TEXT NOT NULL DEFAULT '');
            CREATE INDEX IF NOT EXISTS ix_stock_moves_variant ON stock_moves(variant_id);
            CREATE INDEX IF NOT EXISTS ix_stock_moves_doc ON stock_moves(doc_id);
            """);
        CreatePlaceTables(c);
        Exec(c, null, SkuTables);
        Exec(c, null, LowTables);
        Exec(c, null, CloudTables);
        CreateSharedColumns(c);
    }

    /// <summary>
    /// Nạp hai tab của Sheet trong MỘT giao dịch. Chạy lại cùng dữ liệu không trừ kho hai lần: mỗi dòng đơn chỉ được trừ một lần khi rời kho.
    /// Đơn đã rời kho trước ngày bắt đầu sổ không bị trừ (đầu kỳ đã không gồm nó).
    /// </summary>
    public StockImportResult Import(IReadOnlyList<StockVariant> variants, IReadOnlyList<SaleLine> sales, DateTime now)
    {
        if (variants.Count == 0) throw new InvalidOperationException("Không đọc được sản phẩm nào, sổ kho giữ nguyên.");
        return Import(variants, sales, now, hasOpening: true);
    }

    /// <summary>
    /// Đơn bán ngoài Shopee (27/12/2026). Tệp này không có số tồn nên không tạo đầu kỳ: chỉ đơn tạo sau ngày mở sổ mới bị trừ, kể cả khi mẫu mới gặp lần đầu.
    /// </summary>
    public StockImportResult ImportSales(IReadOnlyList<StockVariant> variants, IReadOnlyList<SaleLine> sales, DateTime now)
    {
        if (sales.Count == 0) throw new InvalidOperationException("Tệp không có đơn bán nào đọc được, sổ kho giữ nguyên.");
        if (SubCodes().Count == 0) throw new InvalidOperationException("Nhập bảng mã SKU trước rồi mới nạp đơn bán ngoài Shopee.");
        return Import(variants, sales, now, hasOpening: false);
    }

    /// <summary>Mọi mã phụ trong bảng mã.</summary>
    public IReadOnlyList<string> SubCodes() { lock (_lock) { using var c = Open(); return Rows(c, null, "SELECT sub FROM stock_skus", r => r.GetString(0)); } }

    private StockImportResult Import(IReadOnlyList<StockVariant> variants, IReadOnlyList<SaleLine> sales, DateTime now, bool hasOpening)
    {
        lock (_lock)
        {
            using var c = Open();
            using var tx = c.BeginTransaction();
            var first = Meta(c, tx, "baseline") is null;
            if (first) SetMeta(c, tx, "baseline", T(now));
            var baseline = P(Meta(c, tx, "baseline")!)!.Value;
            var known = new HashSet<string>(Rows(c, tx, "SELECT id FROM stock_variants", r => r.GetString(0)), StringComparer.Ordinal);
            var booked = Rows(c, tx, "SELECT order_id, variant_id, booked FROM stock_sales", r => (Key: (r.GetString(0), r.GetString(1)), Booked: r.GetInt32(2)))
                .ToDictionary(x => x.Key, x => x.Booked);
            var fresh = variants.Where(v => !known.Contains(v.Id)).Select(v => v.Id).ToHashSet(StringComparer.Ordinal);

            foreach (var v in variants)
                Exec(c, tx, """
                    INSERT INTO stock_variants VALUES ($id,$item,$p,$c,$s,$pr,$q,$g,$st)
                    ON CONFLICT(id) DO UPDATE SET product=$p, color=$c, size=$s, premium=$pr, shopee_qty=$q, price=$g, status=$st
                    """, ("$id", v.Id), ("$item", v.ItemId), ("$p", v.Product), ("$c", v.Color), ("$s", v.Size), ("$pr", v.Premium ? 1 : 0),
                    ("$q", v.ShopeeQty), ("$g", v.Price), ("$st", v.Status));

            RefreshUnits(c, tx);
            var units = ReadUnits(c, tx);
            var pendingFresh = new Dictionary<string, int>(StringComparer.Ordinal);
            var sold = new List<(string Variant, int Qty, string Order)>();
            var unknown = new SortedSet<string>(StringComparer.Ordinal);
            foreach (var s in sales)
            {
                var stage = StockRules.Stage(s.Status);
                if (stage == SaleStage.Unknown) unknown.Add(s.Status);
                var seen = booked.TryGetValue((s.OrderId, s.VariantId), out var state);   // 0 = chưa rời kho, 1 = rời trước khi có sổ, 2 = đã trừ kho
                if (hasOpening && stage == SaleStage.InWarehouse && fresh.Contains(s.VariantId))
                    pendingFresh[s.VariantId] = pendingFresh.GetValueOrDefault(s.VariantId) + s.Qty;
                if (stage == SaleStage.Left && state == 0)
                {
                    var before = hasOpening && fresh.Contains(s.VariantId) || !seen && (s.CreatedAt is null || s.CreatedAt < baseline);
                    state = before ? 1 : 2;
                    if (!before) sold.Add((s.VariantId, s.Qty, s.OrderId));
                }
                Exec(c, tx, """
                    INSERT INTO stock_sales VALUES ($o,$v,$q,$s,$a,$b)
                    ON CONFLICT(order_id, variant_id) DO UPDATE SET status=$s, booked=$b, qty=CASE WHEN booked=2 THEN qty ELSE $q END
                    """, ("$o", s.OrderId), ("$v", s.VariantId), ("$q", s.Qty), ("$s", s.Status), ("$a", s.CreatedAt is { } d ? T(d) : DBNull.Value), ("$b", state));
            }

            var opening = variants.Where(v => fresh.Contains(v.Id)).Select(v => (v.Id, Qty: v.ShopeeQty + pendingFresh.GetValueOrDefault(v.Id))).Where(x => x.Qty != 0).ToList();
            if (opening.Count > 0 && Rows(c, tx, "SELECT 1 FROM stock_skus LIMIT 1", r => 1).Count == 0)
            {
                var doc = NewDoc(c, tx, StockMoveKind.Opening, now, first ? "Lấy theo tồn Shopee + hàng của đơn chưa gửi" : "Phân loại mới trên Shopee");
                foreach (var (id, qty) in opening) Move(c, tx, doc, id, qty, 0, "");
            }
            var soldOrders = sold.Select(x => x.Order).Distinct().Count();
            if (sold.Count > 0)
            {
                var doc = NewDoc(c, tx, StockMoveKind.Sold, now, $"{soldOrders:N0} đơn đã giao cho vận chuyển");
                foreach (var x in sold) Draw(c, tx, doc, units.GetValueOrDefault(x.Variant, x.Variant), x.Qty, x.Order, SoldOrder);
            }
            SetMeta(c, tx, "last_import", T(now));
            tx.Commit();
            return new StockImportResult(first, variants.Count, fresh.Count, sold.Sum(x => x.Qty), soldOrders, unknown.ToList());
        }
    }

    /// <summary>Phiếu nhập / báo hỏng: số cái của từng ô. Kiểm kê: ghi phần chênh giữa số đếm được và số sổ (kể cả chênh 0, để biết đã đếm).</summary>
    public string Post(string kind, IReadOnlyList<StockLine> lines, string note, DateTime now)
    {
        if (kind is not (StockMoveKind.In or StockMoveKind.Count or StockMoveKind.Damaged or StockMoveKind.Out)) throw new ArgumentException("Loại phiếu không hợp lệ.", nameof(kind));
        if (lines.Count == 0) throw new InvalidOperationException("Phiếu chưa có dòng nào.");
        if (lines.Any(l => l.Qty < 0 || kind != StockMoveKind.Count && l.Qty == 0)) throw new InvalidOperationException("Số lượng phải lớn hơn 0.");
        lock (_lock)
        {
            using var c = Open();
            using var tx = c.BeginTransaction();
            var doc = NewDoc(c, tx, kind, now, note.Trim());
            foreach (var l in lines)
                switch (kind)
                {
                    case StockMoveKind.In: Move(c, tx, doc, l.VariantId, l.Qty, 0, ""); break;
                    case StockMoveKind.Out:
                        if (l.Qty > l.OnHand) throw new InvalidOperationException($"Trong kho chỉ còn {l.OnHand} cái, không xuất được {l.Qty}.");
                        Draw(c, tx, doc, l.VariantId, l.Qty, "", SoldOrder);
                        break;
                    case StockMoveKind.Damaged:
                        Draw(c, tx, doc, l.VariantId, l.Qty, "", SoldOrder);
                        Move(c, tx, doc, l.VariantId, 0, l.Qty, "");
                        break;
                    default:
                        var note2 = $"đếm {l.Qty}, sổ {l.OnHand}";
                        if (l.Qty < l.OnHand) Draw(c, tx, doc, l.VariantId, l.OnHand - l.Qty, note2, CountOrder);
                        else Move(c, tx, doc, l.VariantId, l.Qty - l.OnHand, 0, note2);
                        break;
                }
            tx.Commit();
            return doc;
        }
    }

    /// <summary>Hoàn tác một phiếu tay: thêm dòng ngược dấu, phiếu gốc giữ nguyên. Bấm hai lần chỉ có tác dụng một lần.</summary>
    public bool Undo(string docId, DateTime now)
    {
        lock (_lock)
        {
            using var c = Open();
            using var tx = c.BeginTransaction();
            if (Exec(c, tx, "UPDATE stock_docs SET undone_at=$t WHERE id=$d AND undone_at IS NULL AND kind IN ('in','out','count','damaged','shelve','shelfcount','return','repaired')", ("$t", T(now)), ("$d", docId)) != 1) return false;
            var kind = Rows(c, tx, "SELECT kind FROM stock_docs WHERE id=$d", r => r.GetString(0), ("$d", docId)).Single();
            var undo = NewDoc(c, tx, StockMoveKind.Undo, now, "Hoàn tác phiếu " + StockMoveKind.Text(kind).ToLowerInvariant());
            Exec(c, tx, "INSERT INTO stock_moves (doc_id, variant_id, good, damaged, ref, place) SELECT $u, variant_id, -good, -damaged, $d, place FROM stock_moves WHERE doc_id=$d", ("$u", undo), ("$d", docId));
            UndoPlaces(c, tx, kind, docId, undo);
            tx.Commit();
            return true;
        }
    }

    public StockSnapshot Load(IEnumerable<Order> orders, DateTime now)
    {
        lock (_lock)
        {
            using var c = Open();
            var variants = ReadVariants(c, null);
            var units = ReadUnits(c, null);
            string Unit(string id) => units.GetValueOrDefault(id, id);
            var baseline = Meta(c, null, "baseline") is { } b ? P(b) : null;
            var moves = Rows(c, null, $"SELECT variant_id, SUM(good), SUM(damaged) FROM stock_moves WHERE {NoOpening} GROUP BY variant_id", r => (Id: r.GetString(0), Good: r.GetInt32(1), Damaged: r.GetInt32(2)))
                .GroupBy(x => Unit(x.Id)).ToDictionary(g => g.Key, g => (Good: g.Sum(x => x.Good), Damaged: g.Sum(x => x.Damaged)));
            var toPick = new Dictionary<string, int>();
            var pending = new Dictionary<string, int>(); var s7 = new Dictionary<string, int>(); var s30 = new Dictionary<string, int>();
            var links = new List<(string Order, string Variant)>();
            foreach (var (order, variant, qty, status, at) in Rows(c, null, "SELECT order_id, variant_id, qty, status, created_at FROM stock_sales",
                         r => (r.GetString(0), r.GetString(1), r.GetInt32(2), r.GetString(3), r.IsDBNull(4) ? null : P(r.GetString(4)))))
            {
                links.Add((order, variant));
                var key = Unit(variant);
                var stage = StockRules.Stage(status);
                if (StockRules.NeedsPicking(status)) toPick[key] = toPick.GetValueOrDefault(key) + qty;
                if (stage == SaleStage.InWarehouse) pending[key] = pending.GetValueOrDefault(key) + qty;
                if (stage is SaleStage.Cancelled or SaleStage.Unknown || at is null) continue;
                if (at >= now.AddDays(-30)) s30[key] = s30.GetValueOrDefault(key) + qty;
                if (at >= now.AddDays(-7)) s7[key] = s7.GetValueOrDefault(key) + qty;
            }
            IReadOnlyList<StockReturn> matched = []; IReadOnlyList<UnmatchedReturn> unmatched = [];
            if (baseline is { } since)
            {
                var catalog = ReadCodes(c, null);
                var aliases = Rows(c, null, "SELECT key, sub FROM stock_item_aliases", r => (r.GetString(0), r.GetString(1))).ToDictionary(x => x.Item1, x => x.Item2);
                var found = catalog.Count == 0 ? [] : SkuMatch.Items(orders.Where(ProductLookup.IsReceived).SelectMany(o => o.Items), catalog);
                (matched, unmatched) = StockReturns.Match(orders, variants, links.ToLookup(x => x.Order, x => x.Variant), since, unit: Unit,
                    chosen: catalog.Count == 0 ? null : (o, i) => (aliases.GetValueOrDefault(SkuMatch.AliasKey(o, i)) ?? SkuMatch.Sibling(i, aliases, catalog) ?? SkuMatch.ByModel(i, aliases, catalog)) is { } s ? SkuPrefix + s : null,
                    byCatalog: catalog.Count == 0 ? null : i => found.TryGetValue(SkuMatch.ItemKey(i), out var s) ? SkuPrefix + s : null);
            }
            matched = matched.Select(x => x with { VariantId = Unit(x.VariantId) }).ToList();
            var places = LoadPlaces(c, Unit);
            var codes = ReadCodes(c, null);
            var listing = variants.ToDictionary(v => v.Id, StringComparer.Ordinal);
            var members = variants.ToLookup(v => Unit(v.Id), StringComparer.Ordinal);
            StockCell Cell(string id, StockVariant v, string main, string sub) =>
                new(v, moves.GetValueOrDefault(id).Good, moves.GetValueOrDefault(id).Damaged, pending.GetValueOrDefault(id), s7.GetValueOrDefault(id), s30.GetValueOrDefault(id))
                    { ToPick = toPick.GetValueOrDefault(id), ModelSku = main, Sku = sub, Shelf = places.Shelf.GetValueOrDefault(id), Bagged = places.Bagged.GetValueOrDefault(id) };

            List<StockCell> cells;
            var unknown = new List<UnknownVariant>();
            if (codes.Count == 0) cells = variants.Select(v => Cell(v.Id, v, "", "")).ToList();
            else
            {
                // danh sách mã là gốc: mỗi mã phụ một ô, dù Shopee có đăng hay không
                cells = codes.Select(x =>
                {
                    var id = SkuPrefix + x.Sub;
                    var (color, size) = SkuMatch.Attributes(x);
                    var posted = members[id].ToList();
                    var v = new StockVariant(id, x.Main, x.Name, color, size, false, posted.Sum(p => p.ShopeeQty), posted.Count > 0 ? posted[0].Price : 0, "");
                    return Cell(id, v, x.Main, x.Sub);
                }).ToList();
                var returned = matched.Select(x => x.VariantId).ToHashSet(StringComparer.Ordinal);
                unknown = variants.Where(v => !units.ContainsKey(v.Id) && (toPick.ContainsKey(v.Id) || s30.ContainsKey(v.Id) || returned.Contains(v.Id)))
                    .Select(v => new UnknownVariant(v.Id, v.Product, v.Label, toPick.GetValueOrDefault(v.Id), s30.GetValueOrDefault(v.Id)))
                    .OrderByDescending(x => x.ToPick).ThenByDescending(x => x.Sold30).ToList();
                unmatched = unmatched.Concat(matched.Where(x => !x.VariantId.StartsWith(SkuPrefix, StringComparison.Ordinal)).Select(x =>
                    new UnmatchedReturn(x.Order, $"{listing[x.VariantId].Product} {listing[x.VariantId].Label}", x.Qty, "Chưa nhận ra mã phụ") { ItemKey = x.Item is null ? "" : SkuMatch.AliasKey(x.Order, x.Item), ModelKey = x.Item is null ? "" : SkuMatch.ModelKey(x.Item) })).ToList();
                matched = matched.Where(x => x.VariantId.StartsWith(SkuPrefix, StringComparison.Ordinal)).ToList();
            }
            var (queue, held) = SplitReturns(c, matched);
            return new StockSnapshot(cells, unmatched, baseline, Meta(c, null, "last_import") is { } l ? P(l) : null)
                { Counted = LastCounted(c, Unit), SubCodes = codes.Select(x => x.Sub).OrderBy(x => x, StringComparer.OrdinalIgnoreCase).ToList(), Unknown = unknown, Bags = places.Bags, Shelves = places.Shelves, ReturnQueue = queue, Held = held };
        }
    }

    public IReadOnlyList<StockDoc> Docs(int limit = 300)
    {
        lock (_lock)
        {
            using var c = Open();
            return Rows(c, null, $"""
                SELECT d.id, d.kind, d.at, d.note, COUNT(DISTINCT m.variant_id), COALESCE(SUM(m.good),0), COALESCE(SUM(m.damaged),0), d.undone_at, d.who
                FROM stock_docs d LEFT JOIN stock_moves m ON m.doc_id=d.id GROUP BY d.id ORDER BY d.at DESC, d.rowid DESC LIMIT {limit}
                """, r => new StockDoc(r.GetString(0), r.GetString(1), P(r.GetString(2))!.Value, r.GetString(3), r.GetInt32(4), r.GetInt32(5), r.GetInt32(6), r.IsDBNull(7) ? null : P(r.GetString(7)), r.GetString(8)));
        }
    }

    // ---- SQLite
    private SqliteConnection Open() { var c = new SqliteConnection(_cs); c.Open(); return c; }
    private static string T(DateTime d) => d.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
    private static DateTime? P(string s) => DateTime.TryParseExact(s, "yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d : null;

    private static string NewDoc(SqliteConnection c, SqliteTransaction tx, string kind, DateTime at, string note)
    {
        var id = Guid.NewGuid().ToString("N");
        Exec(c, tx, "INSERT INTO stock_docs (id, kind, at, note, who) VALUES ($i,$k,$a,$n,(SELECT COALESCE((SELECT v FROM stock_meta WHERE k='who'),'')))", ("$i", id), ("$k", kind), ("$a", T(at)), ("$n", note));
        return id;
    }

    private static void Move(SqliteConnection c, SqliteTransaction tx, string doc, string variant, int good, int damaged, string reference, string place = "") =>
        Exec(c, tx, "INSERT INTO stock_moves (doc_id, variant_id, good, damaged, ref, place) VALUES ($d,$v,$g,$b,$r,$p)", ("$d", doc), ("$v", variant), ("$g", good), ("$b", damaged), ("$r", reference), ("$p", place));

    private static string? Meta(SqliteConnection c, SqliteTransaction? tx, string k) => Rows(c, tx, "SELECT v FROM stock_meta WHERE k=$k", r => r.GetString(0), ("$k", k)).FirstOrDefault();
    private static void SetMeta(SqliteConnection c, SqliteTransaction tx, string k, string v) =>
        Exec(c, tx, "INSERT INTO stock_meta VALUES ($k,$v) ON CONFLICT(k) DO UPDATE SET v=$v", ("$k", k), ("$v", v));

    private static int Exec(SqliteConnection c, SqliteTransaction? tx, string sql, params (string, object)[] args)
    {
        using var cmd = c.CreateCommand(); cmd.Transaction = tx; cmd.CommandText = sql;
        foreach (var (n, v) in args) cmd.Parameters.AddWithValue(n, v);
        return cmd.ExecuteNonQuery();
    }

    private static List<TRow> Rows<TRow>(SqliteConnection c, SqliteTransaction? tx, string sql, Func<SqliteDataReader, TRow> map, params (string, object)[] args)
    {
        using var cmd = c.CreateCommand(); cmd.Transaction = tx; cmd.CommandText = sql;
        foreach (var (n, v) in args) cmd.Parameters.AddWithValue(n, v);
        using var r = cmd.ExecuteReader();
        var list = new List<TRow>();
        while (r.Read()) list.Add(map(r));
        return list;
    }
}
