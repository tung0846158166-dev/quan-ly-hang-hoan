using System.Globalization;
using System.Text.RegularExpressions;
using QuanLyHangHoan.Core.Import;
using QuanLyHangHoan.Core.Models;
using QuanLyHangHoan.Core.Stats;

namespace QuanLyHangHoan.Core.Stock;

/// <summary>Một ô tồn kho = một phân loại (màu + size + Premium/thường) của một mẫu trên Shopee. Khóa = Mã SP + Mã phân loại (SKU của shop gần như trống).</summary>
public sealed record StockVariant(
    string Id, string ItemId, string Product, string Color, string Size, bool Premium, int ShopeeQty, long Price, string Status)
{
    public string ColorLabel => (Color.Length == 0 ? "Mặc định" : Color) + (Premium ? " · Premium" : "");
    public string Label => Size.Length == 0 ? ColorLabel : $"{ColorLabel} / {Size}";
}

/// <summary>Một dòng hàng trong đơn bán (tab "Đơn hàng").</summary>
public sealed record SaleLine(string OrderId, string VariantId, int Qty, string Status, DateTime? CreatedAt);

/// <summary>Đơn còn nằm trong kho (Shopee đã trừ nhưng hàng chưa đi), đã rời kho, hay đã hủy.</summary>
public enum SaleStage { InWarehouse, Left, Cancelled, Unknown }

public static class StockMoveKind
{
    public const string Opening = "opening", In = "in", Sold = "sold", Count = "count", Damaged = "damaged", Undo = "undo";
    public const string Shelve = "shelve", ShelfCount = "shelfcount", Return = "return", Repaired = "repaired", Unshelve = "unshelve", Out = "out", BagLocation = "bagloc";
    public static string Text(string kind) => kind switch
    {
        Out => "Xuất kho", BagLocation => "Đổi vị trí bao", Opening => "Đầu kỳ", In => "Nhập kho", Sold => "Bán ra", Count => "Kiểm kê", Unshelve => "Xóa kệ", Damaged => "Báo hỏng", Shelve => "Ra kệ", ShelfCount => "Đếm kệ", Return => "Hàng hoàn", Repaired => "Đã xử lý hàng bẩn", Undo => "Hoàn tác", _ => kind,
    };
}

public static class StockRules
{
    private static readonly Regex PremiumWords = new(@"\s*[-–—]?\s*(cotton\s+)?premium(\s+cao\s+c[aấ]p)?\s*", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex Thousands = new(@"^-?\d{1,3}([.,]\d{3})+$", RegexOptions.CultureInvariant);
    private static readonly string[] SizeOrder = ["xxs", "xs", "s", "m", "l", "xl", "xxl", "2xl", "xxxl", "3xl", "4xl", "5xl"];

    public static readonly string[] ProductHeaders = ["Tên sản phẩm", "Phân loại", "Tồn Shopee", "Mã SP", "Mã phân loại"];
    public static readonly string[] SaleHeaders = ["Mã đơn", "Trạng thái", "SL", "Mã SP", "Mã phân loại"];

    public static string VariantId(string itemId, string modelId) => itemId.Trim() + ":" + (modelId.Trim().Length == 0 ? "0" : modelId.Trim());

    public static bool IsPremium(string? text) => (text ?? "").Contains("premium", StringComparison.OrdinalIgnoreCase);

    public static string StripPremium(string? text) =>
        string.Join(' ', PremiumWords.Replace(text ?? "", " ").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    /// <summary>"Nâu Kem,L  - Premium Cao Cấp" -> (Nâu Kem, L, true). Chỉ có một chiều thì là màu, trừ khi đúng là một size.</summary>
    public static (string Color, string Size, bool Premium) ParseVariation(string? text)
    {
        var premium = IsPremium(text);
        var parts = (text ?? "").Split(',', 2);
        var a = StripPremium(parts[0]);
        var b = parts.Length > 1 ? StripPremium(parts[1]) : "";
        return parts.Length == 1 && SizeOrder.Contains(LegacyText.Key(a)) ? ("", a, premium) : (a, b, premium);
    }

    public static int SizeRank(string size)
    {
        var i = Array.IndexOf(SizeOrder, LegacyText.Key(size));
        return i < 0 ? SizeOrder.Length : i;
    }

    /// <summary>Hàng rời kho khi đơn sang "Đang giao". Trạng thái lạ: Unknown, không trừ kho và báo ra để kiểm tra (không đoán).</summary>
    public static SaleStage Stage(string? status) => LegacyText.Key(status) switch
    {
        "chothanhtoan" or "cholayhang" or "daxuly" or "giaolai" or "danghuy" or "chohoadon" => SaleStage.InWarehouse,
        "danggiao" or "chokhachnhan" or "hoanthanh" or "trahang" => SaleStage.Left,
        "dahuy" => SaleStage.Cancelled,
        _ => SaleStage.Unknown,
    };

    public static bool NeedsPicking(string? status) => Stage(status) == SaleStage.InWarehouse && LegacyText.Key(status) is not ("chothanhtoan" or "danghuy");

    /// <summary>Số trong Sheet / Excel: "1.234", "12", "12.0". Không đọc được = null (không coi là 0).</summary>
    public static int? ParseInt(string? text)
    {
        var s = (text ?? "").Replace("₫", "").Replace(" ", "").Replace("\u00a0", "").Trim();
        if (s.Length == 0) return null;
        if (Thousands.IsMatch(s)) s = s.Replace(".", "").Replace(",", "");
        return double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var d) && Math.Abs(d) < int.MaxValue ? (int)Math.Round(d) : null;
    }

    /// <summary>Trạng thái đơn TikTok / Salework (Việt, Anh); còn lại theo <see cref="Stage"/>. Lạ thì Unknown, không đoán.</summary>
    public static SaleStage OtherStage(string? status) => LegacyText.Key(status) switch
    {
        "unpaid" or "chuathanhtoan" or "onhold" or "tamgiu" or "toship" or "awaitingshipment" or "awaitingcollection" or "cangui" or "chovanchuyen" or "chogiaohang" or "dangxuly" => SaleStage.InWarehouse,
        "shipped" or "intransit" or "delivered" or "completed" or "davanchuyen" or "dangvanchuyen" or "dagui" or "dagiao" or "dagiaohang" or "hoantat" or "dahoantat" => SaleStage.Left,
        "canceled" or "cancelled" or "dahuydon" => SaleStage.Cancelled,
        _ => Stage(status),
    };

    private static readonly string[][] OtherColumns =
    [
        ["Order ID", "Mã đơn hàng", "Mã đơn", "ID đơn hàng"], ["Order Status", "Trạng thái đơn hàng", "Trạng thái"], ["Quantity", "Số lượng", "SL"],
        ["Product Name", "Tên sản phẩm trên sàn", "Tên sản phẩm"], ["Variation", "SKU Name", "Tên phân loại trên sàn", "Tên phân loại", "Phân loại"],
        ["Seller SKU", "Mã sản phẩm Salework", "SKU phân loại"], ["Created Time", "Ngày tạo đơn", "Ngày đặt", "Thời gian tạo đơn"],
    ];

    /// <summary>Tệp có đủ mã đơn, trạng thái, số lượng, tên sản phẩm và ngày tạo thì đọc được như tệp đơn bán.</summary>
    public static bool IsOtherSales(IReadOnlyCollection<string> headers) => new[] { 0, 1, 2, 3, 6 }.All(i => OtherColumns[i].Any(headers.Contains));

    /// <summary>
    /// Đơn bán ngoài Shopee (tệp xuất từ TikTok Shop hoặc Salework). Seller SKU trùng mã phụ thì vào thẳng mã đó; không thì mỗi tên + phân loại là
    /// một "bài đăng", để ghép mã tự động hoặc gắn tay như bài Shopee.
    /// </summary>
    public static (List<StockVariant> Variants, List<SaleLine> Lines, int Skipped) ReadOtherSales(IEnumerable<Dictionary<string, string>> rows, IEnumerable<string> subs)
    {
        var bySub = subs.GroupBy(s => s, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        var variants = new Dictionary<string, StockVariant>(StringComparer.Ordinal);
        var map = new Dictionary<(string, string), SaleLine>();
        var skipped = 0;
        foreach (var r in rows)
        {
            string Get(int i) => OtherColumns[i].Select(h => Cell(r, h)).FirstOrDefault(v => v.Length > 0) ?? "";
            var (order, product, variation) = (Get(0), ProductNames.Tidy(Get(3)), Get(4));
            if (order.Length == 0 || ParseInt(Get(2)) is not (> 0 and var qty)) { skipped++; continue; }
            string id;
            if (bySub.TryGetValue(Get(5), out var sub)) id = "sku:" + sub;
            else if (product.Length == 0) { skipped++; continue; }
            else
            {
                var (color, size, premium) = ParseVariation(variation);
                id = "ngoai:" + Short(LegacyText.Key(product) + "|" + LegacyText.Key(variation));
                variants[id] = new StockVariant(id, "ngoai:" + Short(LegacyText.Key(product)), product, color, size, premium || IsPremium(product), 0, 0, "");
            }
            // trạng thái đưa về chữ của Shopee để sổ, phiếu nhặt và báo sắp hết đọc chung
            var status = OtherStage(Get(1)) switch { SaleStage.Left => "Đang giao", SaleStage.Cancelled => "Đã hủy", SaleStage.InWarehouse => LegacyText.Key(Get(1)) is "unpaid" or "chuathanhtoan" ? "Chờ thanh toán" : "Chờ lấy hàng", _ => Get(1) };
            var line = new SaleLine(order, id, qty, status, SheetPipeline.ParseFullDate(Get(6)));
            map[(order, id)] = map.TryGetValue((order, id), out var old) ? line with { Qty = old.Qty + qty } : line;
        }
        return (variants.Values.ToList(), map.Values.ToList(), skipped);
    }

    private static string Short(string text) => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(text)))[..20];

    /// <summary>Đếm lại một vòng trong bấy nhiêu ngày.</summary>
    public const int CountEveryDays = 30;

    /// <summary>Loại nên đếm hôm nay: chưa đếm bao giờ trước, rồi tới loại đã quá hạn; trong mỗi nhóm hàng bán chạy trước, rồi đếm lâu nhất trước.</summary>
    public static List<string> ToCount(IEnumerable<string> variants, IReadOnlyDictionary<string, DateTime> counted, IReadOnlyDictionary<string, int> sold30, DateTime now, int max) =>
        variants.Where(v => !counted.TryGetValue(v, out var at) || at <= now.AddDays(-CountEveryDays))
            .OrderBy(v => counted.ContainsKey(v)).ThenByDescending(v => sold30.GetValueOrDefault(v)).ThenBy(v => counted.GetValueOrDefault(v)).Take(max).ToList();

    private static string Cell(IReadOnlyDictionary<string, string> row, string name) => row.TryGetValue(name, out var v) ? (v ?? "").Trim() : "";

    /// <summary>Dòng của tab "Sản phẩm &amp; tồn". Dòng thiếu mã hoặc thiếu số tồn bị bỏ và đếm lại.</summary>
    public static (List<StockVariant> Variants, int Skipped) ReadProducts(IEnumerable<Dictionary<string, string>> rows)
    {
        var map = new Dictionary<string, StockVariant>(StringComparer.Ordinal);
        var skipped = 0;
        foreach (var r in rows)
        {
            var item = Cell(r, "Mã SP");
            if (item.Length == 0 || ParseInt(Cell(r, "Tồn Shopee")) is not { } qty) { skipped++; continue; }
            var (color, size, premium) = ParseVariation(Cell(r, "Phân loại"));
            var id = VariantId(item, Cell(r, "Mã phân loại"));
            map[id] = new StockVariant(id, item, ProductNames.Tidy(Cell(r, "Tên sản phẩm")), color, size, premium,
                Math.Max(0, qty), ParseInt(Cell(r, "Giá bán")) ?? 0, Cell(r, "Trạng thái"));
        }
        return (map.Values.ToList(), skipped);
    }

    /// <summary>Dòng của tab "Đơn hàng"; một đơn có hai dòng cùng phân loại thì cộng số lượng.</summary>
    public static (List<SaleLine> Lines, int Skipped) ReadSales(IEnumerable<Dictionary<string, string>> rows)
    {
        var map = new Dictionary<(string, string), SaleLine>();
        var skipped = 0;
        foreach (var r in rows)
        {
            var order = Cell(r, "Mã đơn");
            var item = Cell(r, "Mã SP");
            if (order.Length == 0 || item.Length == 0 || ParseInt(Cell(r, "SL")) is not (> 0 and var qty)) { skipped++; continue; }
            var line = new SaleLine(order, VariantId(item, Cell(r, "Mã phân loại")), qty, Cell(r, "Trạng thái"), SheetPipeline.ParseFullDate(Cell(r, "Ngày đặt")));
            var key = (line.OrderId, line.VariantId);
            map[key] = map.TryGetValue(key, out var old) ? line with { Qty = old.Qty + line.Qty } : line;
        }
        return (map.Values.ToList(), skipped);
    }
}

/// <summary>Hàng hoàn đã nhận vào kho sau ngày bắt đầu sổ, gắn vào đúng ô tồn.</summary>
public sealed record StockReturn(string VariantId, int Qty, bool Damaged, Order Order, OrderItem? Item = null);

public sealed record UnmatchedReturn(Order Order, string ItemText, int Qty, string Reason)
{
    /// <summary>Để gắn mã tay và nhớ cho lần sau; rỗng = chưa có bảng mã.</summary>
    public string ItemKey { get; init; } = "";

    /// <summary>Để gắn mã cho CẢ MẪU (mọi màu / size của tên đăng bán này); rỗng = đơn không ghi màu lẫn size.</summary>
    public string ModelKey { get; init; } = "";
}

public static class StockReturns
{
    /// <summary>
    /// Đếm như <see cref="ReceivedStock"/> (đơn hoàn một phần chỉ tính món đã hoàn). Tìm ô tồn: trước hết trong chính đơn bán đó, không có thì
    /// theo mã mẫu + màu + size + Premium. Nhiều ô cùng khớp hoặc không ô nào khớp: KHÔNG đoán, trả về danh sách cần kiểm tra.
    /// </summary>
    public static (List<StockReturn> Matched, List<UnmatchedReturn> Unmatched) Match(
        IEnumerable<Order> orders, IReadOnlyList<StockVariant> variants, ILookup<string, string> variantsByOrder, DateTime since, Func<string?, DateTime?>? parseDate = null, Func<string, string>? unit = null,
        Func<Order, OrderItem, string?>? chosen = null, Func<OrderItem, string?>? byCatalog = null)
    {
        var parse = parseDate ?? ProductLookup.ParseDate;
        var byId = variants.ToDictionary(v => v.Id, StringComparer.Ordinal);
        var byName = variants.ToLookup(v => Key(v.Product, v.Color, v.Size, v.Premium));
        var ok = new List<StockReturn>();
        var bad = new List<UnmatchedReturn>();
        foreach (var o in orders)
        {
            if (!ProductLookup.IsReceived(o) || parse(o.RecvDate) is not { } at || at < since) continue;
            var mixed = o.Items.Any(i => i.ReturnedQty > 0) && o.Items.Any(i => i.ReturnedQty <= 0);
            foreach (var item in o.Items)
            {
                if (mixed && item.ReturnedQty <= 0) continue;
                var qty = mixed ? item.ReturnedQty : item.Qty > 0 ? item.Qty : 1;
                if (chosen?.Invoke(o, item) is { } picked) { ok.Add(new StockReturn(picked, qty, o.Defect.Length > 0, o, item)); continue; }
                var premium = StockRules.IsPremium(item.Product) || StockRules.IsPremium(item.Color) || StockRules.IsPremium(item.Size);
                var color = StockRules.StripPremium(item.Color);
                var size = StockRules.StripPremium(item.Size);
                var product = StockRules.StripPremium(item.Product);
                var hits = variantsByOrder[o.OrderId].Distinct().Where(byId.ContainsKey).Select(id => byId[id])
                    .Where(v => LegacyText.Key(v.Color) == LegacyText.Key(color) && LegacyText.Key(v.Size) == LegacyText.Key(size) && v.Premium == premium).ToList();
                if (hits.Count > 1) hits = hits.Where(v => ProductNames.FamilyKey(v.Product) == ProductNames.FamilyKey(product)).ToList();
                if (hits.Count == 0) hits = byName[Key(product, color, size, premium)].ToList();
                if (unit is not null) hits = hits.DistinctBy(v => unit(v.Id)).ToList();   // nhiều bài đăng của cùng một mã phụ là một loại hàng
                // bài đăng tìm được đã gắn mã thì dùng; chưa thì hỏi thẳng bảng mã (đơn sàn khác, tên khác bài đăng Shopee)
                var listed = hits.Count == 1 ? hits[0].Id : null;
                if (listed is not null && (unit is null || unit(listed) != listed)) ok.Add(new StockReturn(listed, qty, o.Defect.Length > 0, o, item));
                else if (byCatalog?.Invoke(item) is { } code) ok.Add(new StockReturn(code, qty, o.Defect.Length > 0, o, item));
                else if (listed is not null) ok.Add(new StockReturn(listed, qty, o.Defect.Length > 0, o, item));
                else bad.Add(new UnmatchedReturn(o, $"{item.Product} {item.Color} {item.Size}".Trim(), qty,
                    hits.Count == 0 ? "Không tìm thấy mẫu / màu / size này trong kho" : $"Khớp {hits.Count} mẫu, chưa rõ mẫu nào") { ItemKey = byCatalog is null ? "" : SkuMatch.AliasKey(o, item), ModelKey = byCatalog is null || (color.Length == 0 && size.Length == 0) ? "" : SkuMatch.ModelKey(item) });
            }
        }
        return (ok, bad);
    }

    private static string Key(string product, string color, string size, bool premium) =>
        ProductNames.FamilyKey(product) + "|" + LegacyText.Key(color) + "|" + LegacyText.Key(size) + "|" + (premium ? "p" : "");
}

/// <summary>Số liệu của một ô tồn tại thời điểm xem.</summary>
public sealed record StockCell(StockVariant Variant, int OnHand, int Damaged, int Pending, int Sold7, int Sold30)
{
    /// <summary>Số ngày còn lại dưới mức này là sắp hết.</summary>
    public const int LowDays = 7;

    /// <summary>Số cái trên kệ và trong các bao; phần còn lại của OnHand là "chưa xếp".</summary>
    /// <summary>Mã chính (mẫu) và mã phụ (màu + size) theo bảng mã SKU; "" = chưa ghép được.</summary>
    public string ModelSku { get; init; } = "";
    public string Sku { get; init; } = "";
    /// <summary>Phải nhặt bây giờ: đơn đã chốt, chưa gửi (không tính chờ thanh toán, đang hủy).</summary>
    public int ToPick { get; init; }
    public int Shelf { get; init; }
    public int Bagged { get; init; }
    public int Loose => OnHand - Shelf - Bagged;
    /// <summary>Kệ cần lấy thêm khi còn dưới mức đủ bán 3 ngày (ít nhất 5 cái).</summary>
    public int ShelfMin => Math.Max(5, (int)Math.Ceiling(Sold30 / 10.0));
    public bool ShelfLow => Shelf < ShelfMin;
    /// <summary>Còn bán được = trong kho trừ hàng của đơn chưa gửi.</summary>
    public int Available => OnHand - Pending;
    public int ShopeeDiff => Variant.ShopeeQty - Available;
    /// <summary>Số ngày đủ bán theo nhịp 30 ngày; null = 30 ngày qua không bán cái nào.</summary>
    public int? DaysLeft => Sold30 <= 0 ? null : (int)Math.Floor(Math.Max(0, Available) / (Sold30 / 30.0));
    public bool IsOut => Available <= 0 && Sold30 > 0;
    public bool IsLow => !IsOut && DaysLeft is < LowDays;
    public bool IsIdle => OnHand > 0 && Sold30 == 0;
    /// <summary>Gợi ý nhập đủ bán 30 ngày.</summary>
    public int SuggestIn => IsOut || IsLow ? Math.Max(0, Sold30 - Available) : 0;
}
