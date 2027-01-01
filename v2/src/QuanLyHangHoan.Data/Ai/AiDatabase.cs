using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;
using QuanLyHangHoan.Core.Alerts;
using QuanLyHangHoan.Core.Import;
using QuanLyHangHoan.Core.Models;
using QuanLyHangHoan.Core.Stats;
using QuanLyHangHoan.Data.Sync;

namespace QuanLyHangHoan.Data.Ai;

/// <summary>
/// Bản sao trong BỘ NHỚ của toàn bộ đơn để AI tự viết câu tra cứu (chủ dự án 01/01/2027: "hỏi gì cũng trả lời được").
/// Chỉ có các cột ghi trong <see cref="AiShared.Rules"/>: KHÔNG có tên/SĐT/địa chỉ khách, không có ghi chú người mua, ghi chú bị che số điện thoại.
/// Chỉ nhận một câu SELECT; CSDL thật không bao giờ được nối vào đây nên AI không thể sửa hay đọc gì khác.
/// Cùng lược đồ với iPhone `AIDatabase.swift` (sửa một bên phải sửa bên kia).
/// </summary>
public sealed class AiDatabase : IDisposable
{
    public const int MaxRows = 40;
    private const int MaxStatements = 5;
    /// <summary>Từ bao nhiêu cột thì trả từng giá trị kèm tên.</summary>
    private const int WideColumns = 9;
    private const int MaxCell = 160;

    private static readonly string[] Cols =
    {
        "id", "ma_don", "ma_van_don", "ma_van_don_tra", "ma_khac", "san", "nhom", "loai", "trang_thai", "trang_thai_san", "van_chuyen", "ngay_hoan", "ve_shop", "ngay_nhan", "ngay_nap",
        "tien", "so_luong", "ly_do", "ghi_chu", "theo_doi", "canh_bao", "nghi_that_lac", "nen_khieu_nai", "han_khieu_nai", "khieu_nai", "khieu_nai_luc", "khieu_nai_xong",
        "khieu_nai_ghi_chu", "hang_loi", "nguoi_dong_goi", "dong_goi_luc", "huy_sau_dong_goi", "san_hoan_tien_luc", "hoan_mot_phan", "chap_nhan_tra_luc", "khach_gui_luc", "luu_tru",
    };
    private static readonly HashSet<string> Numeric = new() { "tien", "so_luong", "theo_doi", "nghi_that_lac", "nen_khieu_nai", "huy_sau_dong_goi", "hoan_mot_phan", "luu_tru" };

    private readonly SqliteConnection _db;
    private readonly Dictionary<string, Order> _byCode = new(StringComparer.OrdinalIgnoreCase);

    public AiDatabase(IReadOnlyList<StoredOrder> orders, IReadOnlyList<AuditEntry> activity, DateTime now)
    {
        _db = new SqliteConnection("Data Source=:memory:");
        _db.Open();
        _db.CreateFunction<string?, string?, bool>("like", (pattern, text) => Like(pattern, text), isDeterministic: true);   // LIKE không phân biệt hoa/thường tiếng Việt
        var defs = string.Join(",", Cols.Select(c => c + (Numeric.Contains(c) ? " INTEGER" : " TEXT")));
        Exec($"CREATE TABLE kien({defs}); CREATE TABLE da_xoa({defs}); CREATE TABLE mon(kien_id TEXT, mau_ma TEXT, ten TEXT, premium INTEGER, mau TEXT, size TEXT, sl_mua INTEGER, sl_hoan INTEGER, tien INTEGER, sku TEXT); CREATE TABLE nhat_ky(luc TEXT, loai TEXT, chi_tiet TEXT)");
        using (var tx = _db.BeginTransaction())
        {
            Fill(orders, now, tx);
            using var log = Insert("nhat_ky", 3, tx);
            foreach (var a in activity) Run(log, Day(a.Time), string.IsNullOrEmpty(a.Label) ? a.Type : a.Label, AiOrderTools.MaskPhones(a.Detail));
            tx.Commit();
        }
        Exec("CREATE INDEX mon_kien ON mon(kien_id); CREATE INDEX kien_id ON kien(id); PRAGMA query_only=ON");
    }

    private static string Text(DateTime? t) => t?.ToString("dd/MM/yyyy HH:mm", CultureInfo.InvariantCulture) ?? "";

    private void Fill(IReadOnlyList<StoredOrder> orders, DateTime now, SqliteTransaction tx)
    {
        using var live = Insert("kien", Cols.Length, tx);
        using var gone = Insert("da_xoa", Cols.Length, tx);
        using var items = Insert("mon", 10, tx);
        var families = ProductFamilies.Build(orders.Select(s => s.Order).ToList());
        foreach (var s in orders)
        {
            var o = s.Order;
            var cancelled = (o.OrderType ?? "").Trim() is "Đơn hủy" or "Đơn huỷ";
            var pending = PhoneSnapshot.IsPending(o);
            var arrived = PhoneSnapshot.ArrivedAt(o);
            var level = pending ? AlertPolicy.MainTable.Evaluate(arrived, received: false, now) : AlertLevel.None;
            var claim = ClaimWindow.DueOf(pending, cancelled, OffPlatform.Is(o), !string.IsNullOrEmpty(o.ComplaintStatus), arrived, o.Progress, now);
            if (claim is not null && o.Progress.LastDay is { } lastDay) claim = lastDay.AddDays(1).AddMinutes(-1);   // TikTok: hạn dự kiến, cùng ngày app đang nhắc
            var track = string.IsNullOrEmpty(o.Track) ? o.ReturnTrack : o.Track;
            var others = new[] { o.ReturnTrack, o.AltTrack, o.ForwardTrack, o.ReturnOrderId }.Concat(o.TrackingCodes).Concat(o.ScanAliases)
                .Where(c => !string.IsNullOrWhiteSpace(c) && c != track).Distinct();
            var partial = o.Items.Any(i => i.ReturnedQty > 0);
            Run(s.IsDeleted ? gone : live,
                o.Id, o.OrderId, track, o.ReturnTrack == track ? "" : o.ReturnTrack, string.Join(" ", others), o.Platform, cancelled ? "hủy" : "hoàn", o.OrderType,
                PhoneSnapshot.IsReceived(o) ? "Đã nhận" : pending ? "Đang chờ" : o.Status, o.PlatformStatusText, o.Carrier,
                Day(o.ReturnDate), arrived is { } at && !cancelled ? at.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture) : "", Day(o.RecvDate), Day(o.ImportedAt),
                (long)o.Price, o.Items.Sum(i => Math.Max(1, i.Qty)), Reason(o.Note), AiOrderTools.MaskPhones(string.Join(" · ", new[] { o.Note, o.UserNote, o.WatchlistReason }.Where(x => !string.IsNullOrWhiteSpace(x)).Distinct())),
                o.IsWatchlist, level switch { AlertLevel.Red => "đỏ", AlertLevel.Yellow => "vàng", _ => "" },
                LongWait.IsSuspectLost(pending, cancelled, arrived, now, o.RefundedAt.Length > 0 || o.Progress.ClaimReached(now)) && !OffPlatform.Is(o), claim is not null,
                claim?.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture) ?? "",
                o.ComplaintStatus, Day(o.ComplaintAt), Day(o.ComplaintDoneAt), AiOrderTools.MaskPhones(o.ComplaintNote), o.Defect,
                o.PackedBy, Day(o.PackedAt), cancelled && o.PackedBy.Length > 0, pending ? Day(o.RefundedAt.Length > 0 ? o.RefundedAt : Text(o.Progress.Refunded)) : "", partial && o.Items.Any(i => i.ReturnedQty < Math.Max(1, i.Qty)),
                Day(Text(o.Progress.Accepted)), Day(Text(o.Progress.Shipped)), s.IsArchived);
            if (!s.IsDeleted)
            {
                foreach (var c in new[] { o.Id, o.ReturnTrack, track, o.OrderId }) if (!string.IsNullOrWhiteSpace(c)) _byCode.TryAdd(c, o);
                long units = o.Items.Sum(i => Returned(i, partial)), before = 0, price = (long)o.Price;
                foreach (var i in o.Items)
                {
                    var name = (i.Product ?? "").Trim();
                    var plain = ProductStatistics.StripPremium(name);
                    var shown = families.Display(families.Key(plain));
                    var back = Returned(i, partial);
                    var share = units == 0 ? 0 : price * (before + back) / units - price * before / units;   // chia hết tiền của kiện, cộng lại đúng bằng kiện
                    before += back;
                    Run(items, o.Id, string.IsNullOrEmpty(shown) ? plain : shown, name, ProductStatistics.IsPremium(name, i), ReceivedStock.StripPremiumWords(i.Color), ReceivedStock.StripPremiumWords(i.Size), Math.Max(1, i.Qty), back, share, i.Sku ?? "");
                }
            }
        }
    }

    private string ItemsOf(string parcelId)
    {
        using var c = _db.CreateCommand();
        c.CommandText = "SELECT group_concat(ten || ', màu ' || mau || ', size ' || size || ', mua ' || sl_mua || ', hoàn ' || sl_hoan, ' ; ') FROM mon WHERE kien_id=$id";
        c.Parameters.AddWithValue("$id", parcelId);
        return c.ExecuteScalar() as string ?? "";
    }

    private static int Returned(OrderItem i, bool partial) => partial ? i.ReturnedQty : Math.Max(1, i.Qty);

    /// <summary>Chạy một câu SELECT. Trả JSON {cot, dong, tong_dong} hoặc {error}; đơn có trong kết quả được đưa vào <paramref name="found"/>.</summary>
    public string Query(string? sql, List<Order> found)
    {
        // mô hình hay gửi vài câu SELECT một lượt: chạy lần lượt cho đỡ một vòng hỏi; có câu nào không phải SELECT thì từ chối hết
        var parts = Regex.Split((sql ?? "").Trim(), @";(?=(?:[^']*'[^']*')*[^']*$)").Select(p => p.Trim()).Where(p => p.Length > 0).Take(MaxStatements + 1).ToList();
        if (parts.Count == 0) return Error("Thiếu câu SQL.");
        if (parts.Count > MaxStatements) return Error($"Mỗi lượt tối đa {MaxStatements} câu SELECT.");
        foreach (var p in parts) if (Reject(p) is { } why) return Error(why);
        return parts.Count == 1 ? RunOne(parts[0], found) : new JsonObject { ["ket_qua"] = new JsonArray(parts.Select(p => JsonNode.Parse(RunOne(p, found))).ToArray()) }.ToJsonString(AiOrderTools.Json);
    }

    private string RunOne(string q, List<Order> found)
    {
        var ticks = 0;
        SQLitePCL.raw.sqlite3_progress_handler(_db.Handle, 100_000, _ => ++ticks > 3_000 ? 1 : 0, null);   // câu chạy quá lâu (vd lặp vô tận): dừng
        try
        {
            using var cmd = _db.CreateCommand();
            cmd.CommandText = q;
            using var r = cmd.ExecuteReader();
            var head = new JsonArray();
            for (var i = 0; i < r.FieldCount; i++) head.Add(r.GetName(i));
            var codeCols = Enumerable.Range(0, r.FieldCount).Where(i => r.GetName(i).ToLowerInvariant() is "id" or "kien_id" or "ma_van_don_tra" or "ma_van_don" or "ma_don").ToList();
            var rows = new JsonArray();
            var total = 0;
            var seen = new HashSet<string>(StringComparer.Ordinal);
            while (r.Read())
            {
                if (++total > MaxRows) { if (total >= 20_000) break; continue; }
                var row = new JsonArray();
                for (var i = 0; i < r.FieldCount; i++) row.Add(Cell(r.GetValue(i)));
                rows.Add(row);
                foreach (var c in codeCols)
                    if (_byCode.TryGetValue(Convert.ToString(r.GetValue(c), CultureInfo.InvariantCulture) ?? "", out var o)) { if (seen.Add(o.Id)) found.Add(o); break; }
            }
            // câu có LIMIT mà đầy dòng: đếm lại không giới hạn để AI không lấy số dòng hiện làm tổng
            if (Regex.Match(q, @"^(?<body>[\s\S]*\S)\s+limit\s+(?<n>\d+)$", RegexOptions.IgnoreCase) is { Success: true } lim && total == int.Parse(lim.Groups["n"].Value, CultureInfo.InvariantCulture) && total > 1)
            {
                r.Close();
                cmd.CommandText = $"SELECT COUNT(*) FROM ({lim.Groups["body"].Value})";
                total = Convert.ToInt32(cmd.ExecuteScalar(), CultureInfo.InvariantCulture);
            }
            // tổng từng cột số nguyên, tính sẵn vì mô hình cộng nhẩm hay sai
            JsonObject? sums = null;
            if (rows.Count > 1 && total == rows.Count && head.Count < WideColumns)
                for (var i = 0; i < head.Count; i++)
                    if (rows.All(x => x![i] is JsonValue v && v.TryGetValue<long>(out _))) (sums ??= new())[head[i]!.ToString()] = rows.Sum(x => x![i]!.GetValue<long>());
            if (head.Count >= WideColumns)   // hàng dài nhiều cột: mô hình đọc lệch cột rồi nói sai (01/01/2027), nên ghi kèm tên từng giá trị và bỏ mục trống
            {
                var named = new JsonArray();
                foreach (var row in rows)
                {
                    var o = new JsonObject();
                    for (var i = 0; i < head.Count; i++)
                    {
                        var key = head[i]!.ToString();
                        if (row![i] is not { } v || v.ToString() is "") continue;
                        var flag = Numeric.Contains(key) && key is not ("tien" or "so_luong");   // cột 0/1: chỉ ghi khi có
                        if (!flag) o[AiShared.Labels.GetValueOrDefault(key, key)] = v.DeepClone();
                        else if (v.ToString() == "1") o[AiShared.Labels[key]] = "có";
                    }
                    if (rows.Count <= 3 && o["id"] is { } id) o["sản phẩm trong kiện"] = ItemsOf(id.ToString());   // xem chi tiết một mã: kèm luôn sản phẩm, đỡ một lượt hỏi AI
                    named.Add(o);
                }
                rows = named;
                head = new JsonArray("mỗi dòng ghi kèm tên; mục không có tên = trống");
            }
            var res = new JsonObject { ["cot"] = head, ["dong"] = rows, ["tong_dong"] = total };
            if (sums is not null) res["cong_cot"] = sums;
            if (total > rows.Count) res["luu_y"] = $"Chỉ hiện {rows.Count} dòng đầu trong {total}. Cần tổng thì dùng COUNT/SUM, đừng cộng tay.";
            return res.ToJsonString(AiOrderTools.Json);
        }
        catch (SqliteException ex)
        {
            return Error(ticks > 3_000 ? "Câu tra cứu chạy quá lâu, hãy viết gọn hơn." : ex.Message + " Xem lại tên cột trong lược đồ rồi gọi lại.");
        }
        finally { SQLitePCL.raw.sqlite3_progress_handler(_db.Handle, 0, null, null); }
    }

    private static string? Reject(string q)
    {
        var bare = Regex.Replace(q, "'(?:[^']|'')*'", "''");
        if (!Regex.IsMatch(bare, @"^(select|with)\b", RegexOptions.IgnoreCase)) return "Chỉ được dùng câu SELECT (chỉ đọc).";
        return Regex.IsMatch(bare, @"\b(insert|update|delete|drop|alter|create|attach|detach|pragma|vacuum)\b", RegexOptions.IgnoreCase) ? "Chỉ được đọc, không được sửa dữ liệu." : null;
    }

    private static string Error(string m) => new JsonObject { ["error"] = m }.ToJsonString(AiOrderTools.Json);

    private static JsonNode? Cell(object v) => v switch
    {
        DBNull => null,
        long l => l,
        double d => Math.Round(d, 2),
        string s => s.Length > MaxCell ? s[..MaxCell] + "…" : s,
        _ => Convert.ToString(v, CultureInfo.InvariantCulture),
    };

    /// <summary>Ngày giờ về dạng so sánh được: "yyyy-MM-dd HH:mm", nguồn chỉ có ngày thì "yyyy-MM-dd"; không đọc được thì trống.</summary>
    internal static string Day(string? s)
    {
        s = (s ?? "").Trim();
        if (s.Length == 0) return "";
        var hasTime = s.Contains(':');
        var d = hasTime ? SheetPipeline.ParseFullDate(Regex.Replace(s, @"^(\d{1,2}:\d{2}(?::\d{2})?)\s+(\d{1,2}[/\-.]\d{1,2}[/\-.]\d{2,4})$", "$2 $1")) ?? ArchivePolicy.ParseRecvDate(s)
            : ArchivePolicy.ParseRecvDate(s) ?? SheetPipeline.ParseFullDate(s);
        return d is { } x ? x.ToString(hasTime ? "yyyy-MM-dd HH:mm" : "yyyy-MM-dd", CultureInfo.InvariantCulture) : "";
    }

    /// <summary>Lý do của khách: bỏ tiền tố hệ thống; dòng do app/hãng vận chuyển ghi không phải lý do thì để trống.</summary>
    internal static string Reason(string? note)
    {
        var s = Regex.Replace((note ?? "").Trim(), @"^THẤT THOÁT\s*(\|\s*|\(Trạng thái Salework\)\s*)", "").Trim();
        s = Regex.Replace(s, @"^Hủy bởi người mua\s+lí do là:\s*", "").Trim();
        if (s.StartsWith("Đơn đổi hàng Viettel", StringComparison.Ordinal) || s.StartsWith("Đơn ngoài sàn", StringComparison.Ordinal) || s.Contains("Viettel Post ·", StringComparison.Ordinal) || s.StartsWith("Khách gửi trả thành nhiều kiện", StringComparison.Ordinal)) return "";
        // cùng nghĩa, khác chữ theo từng nguồn (Shopee, TikTok, Salework): gộp để đếm đúng; chữ gốc vẫn còn ở ghi_chu
        var k = LegacyText.RemoveTones(s).ToLowerInvariant();
        if (k.StartsWith("doi y", StringComparison.Ordinal) || k.Contains("khong con nhu cau") || k == "khac / doi y") return "Đổi ý";
        if (k.Contains("mo ta")) return "Khác mô tả";
        if (k.Contains("giao") && k.Contains("that bai")) return "Giao thất bại";
        if (k.Contains("nham size")) return "Đặt nhầm size";
        return AiOrderTools.MaskPhones(s);
    }

    /// <summary>LIKE không phân biệt hoa/thường tiếng Việt; mẫu gõ KHÔNG dấu thì so không dấu ("ao den" khớp "Áo Đen").</summary>
    internal static bool Like(string? pattern, string? text)
    {
        if (pattern is null || text is null) return false;
        var p = pattern.Normalize(NormalizationForm.FormC).ToLowerInvariant();
        var t = text.Normalize(NormalizationForm.FormC).ToLowerInvariant();
        if (LegacyText.RemoveTones(p) == p) t = LegacyText.RemoveTones(t);
        return Match(p, t);
    }

    private static bool Match(string p, string t)
    {
        int i = 0, j = 0, star = -1, mark = 0;
        while (j < t.Length)
        {
            if (i < p.Length && p[i] == '%') { star = i++; mark = j; }
            else if (i < p.Length && (p[i] == '_' || p[i] == t[j])) { i++; j++; }
            else if (star >= 0) { i = star + 1; j = ++mark; }
            else return false;
        }
        while (i < p.Length && p[i] == '%') i++;
        return i == p.Length;
    }

    private void Exec(string sql) { using var c = _db.CreateCommand(); c.CommandText = sql; c.ExecuteNonQuery(); }

    private SqliteCommand Insert(string table, int n, SqliteTransaction tx)
    {
        var c = _db.CreateCommand();
        c.Transaction = tx;
        c.CommandText = $"INSERT INTO {table} VALUES ({string.Join(",", Enumerable.Range(0, n).Select(i => "$" + i))})";
        for (var i = 0; i < n; i++) c.Parameters.Add(new SqliteParameter("$" + i, DBNull.Value));
        return c;
    }

    private static void Run(SqliteCommand c, params object?[] values)
    {
        for (var i = 0; i < values.Length; i++) c.Parameters[i].Value = values[i] is bool b ? (b ? 1L : 0L) : values[i] ?? "";
        c.ExecuteNonQuery();
    }

    public void Dispose() => _db.Dispose();
}
