using System.Text.RegularExpressions;
using QuanLyHangHoan.Core.Models;

namespace QuanLyHangHoan.Core.Import;

public enum ImportProductMode
{
    /// <summary>"Nhập bổ sung": giữ sản phẩm không có trong file mới (mặc định của app cũ).</summary>
    Supplement,
    /// <summary>"Thay toàn bộ sản phẩm của từng kiện có trong file".</summary>
    Replace,
}

/// <summary>
/// Gộp dòng sản phẩm khi nhập lại: dedupeOrderItems + mergeImportedItems của app cũ. Cùng một mặt hàng mà mỗi nguồn ghi khác
/// (tên đầy đủ/rút gọn, có/không màu-size) thì gộp thành MỘT, lấy tên dài nhất, số lượng LỚN NHẤT (không cộng).
/// </summary>
public static class ItemMerge
{
    private static string Nm(string? v) => Regex.Replace(LegacyText.RemoveTones(v ?? ""), "[^a-z0-9]+", " ").Trim();
    private static bool Compat(string a, string b) => a.Length == 0 || b.Length == 0 || a == b || a.Contains(b) || b.Contains(a);
    /// <summary>it.sku || it.sellerSku || it.skuId (v2 lưu sellerSku vào Sku).</summary>
    public static string SkuOf(OrderItem it) => ((!string.IsNullOrEmpty(it.Sku) ? it.Sku : it.SkuId) ?? "").Trim();

    private sealed class Info
    {
        public required OrderItem It { get; init; }
        public string Name { get; set; } = "";
        public string Color { get; init; } = "";
        public string Size { get; init; } = "";
        public string Sku { get; init; } = "";
        public int Qty { get; set; }
        public bool HasVariant => Color.Length > 0 || Size.Length > 0;
        /// <summary>Chữ "Premium" có thể nằm ở tên, màu hoặc size tùy nguồn: so sánh sau khi bỏ chữ đó, kèm cờ Premium (bản thường và bản Premium vẫn là hai dòng).</summary>
        public bool Premium { get; set; }
    }

    public static OrderItem Copy(OrderItem i) => new()
    {
        Product = i.Product, Color = i.Color, Size = i.Size, Qty = i.Qty, ReturnedQty = i.ReturnedQty, Sku = i.Sku, SkuId = i.SkuId,
        ImportPrices = i.ImportPrices is null ? null : new(i.ImportPrices),
    };

    private static readonly Regex Placeholder = new("^(Chưa rõ sản phẩm|Sản phẩm mới)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex PlusMore = new(@"\(\+(\d+)\)\s*$");

    /// <summary>27/12/2026: bỏ dòng tạm lúc quét khi đã biết hàng thật, và dòng tổng "(+n)" khi các dòng chi tiết đã đủ số cái (= dropExtra của cloud).</summary>
    private static List<OrderItem> DropExtra(List<OrderItem> items)
    {
        static bool Bare(OrderItem i) => string.IsNullOrEmpty(i.Color) && string.IsNullOrEmpty(i.Size) && SkuOf(i).Length == 0;
        var kept = items.Any(i => !string.IsNullOrEmpty(i.Product) && !Placeholder.IsMatch(i.Product))
            ? items.Where(i => !(Bare(i) && Placeholder.IsMatch(i.Product ?? ""))).ToList() : items;
        if (kept.Count > 1 && kept.FirstOrDefault(i => Bare(i) && PlusMore.IsMatch(i.Product ?? "")) is { } total)
        {
            var rest = kept.Where(i => !ReferenceEquals(i, total)).ToList();
            var n = int.TryParse(PlusMore.Match(total.Product).Groups[1].Value, out var more) ? more + 1 : -1;
            if (rest.Sum(i => i.Qty > 0 ? i.Qty : 1) == n && rest.Sum(i => i.ReturnedQty) >= total.ReturnedQty) kept = rest;
        }
        return kept.Count == items.Count ? items : kept;
    }

    public static List<OrderItem> Dedupe(List<OrderItem> all)
    {
        var items = DropExtra(all);
        if (items.Count < 2) return items;
        var info = items.Select(it => new Info
        {
            It = it, Name = Nm(Stock.StockRules.StripPremium(it.Product)), Color = Nm(Stock.StockRules.StripPremium(it.Color)), Size = Nm(Stock.StockRules.StripPremium(it.Size)), Sku = SkuOf(it),
            Premium = Stock.StockRules.IsPremium(it.Product) || Stock.StockRules.IsPremium(it.Color) || Stock.StockRules.IsPremium(it.Size),
        }).ToList();
        var output = new List<Info>();
        // 30/11/2026: dòng CÓ SKU và dòng KHÔNG SKU cùng tên/màu/size là MỘT sản phẩm (2 nguồn nạp cùng đơn) — trước đây thành 2 dòng, đếm thừa.
        // Cả hai cùng có SKU thì vẫn so SKU (khách mua 2 mẫu khác SKU giữ 2 dòng).
        // 25/12/2026: script Sheet rút tên thành mã mẫu ("LUMI") và bỏ chữ Premium; file Excel ghi tên dài kèm Premium. Dòng thường mà tên là mã NGẮN nằm trong tên dài của dòng Premium là cùng một món.
        // Tên bản thường và bản Premium giống hệt nhau (sau khi bỏ chữ Premium) vẫn là 2 dòng.
        static bool ShortOf(Info s, Info l) => !s.Premium && l.Premium && s.Name.Length > 0 && s.Name.Length < l.Name.Length && ((" " + l.Name + " ").Contains(" " + s.Name + " ")
            || s.Name.Length >= 20 && l.Name.StartsWith(s.Name, StringComparison.Ordinal) && l.Name[s.Name.Length] != ' ');   // tên bị sàn cắt cụt giữa chữ
        bool Same(Info a, Info b) => (a.Sku.Length > 0 && b.Sku.Length > 0) ? a.Sku == b.Sku
            : ((a.Premium == b.Premium && Compat(a.Name, b.Name)) || ShortOf(a, b) || ShortOf(b, a)) && a.Color == b.Color && a.Size == b.Size;

        // 27/12/2026: dòng chỉ có màu (thiếu size) hoặc chỉ có size, cùng tên với dòng ghi ĐỦ màu size: là món đó ghi thiếu. Xếp dòng thiếu xuống sau để so.
        static bool Lacking(Info i) => i.HasVariant && !Full(i) && i.Sku.Length == 0;
        static bool Full(Info i) => i.Color.Length > 0 && i.Size.Length > 0;
        static bool SameName(Info a, Info b) => a.Name.Length > 0 && b.Name.Length > 0 && ((a.Premium == b.Premium && Compat(a.Name, b.Name)) || ShortOf(a, b) || ShortOf(b, a));

        foreach (var x in info.Where(i => i.HasVariant && !Lacking(i)).Concat(info.Where(Lacking)).Concat(info.Where(i => !i.HasVariant)))
        {
            var qty = x.It.Qty > 0 ? x.It.Qty : 1;
            if (Lacking(x))
            {
                var hits = output.Where(y => Full(y) && SameName(x, y) && (x.Color.Length > 0 ? x.Color == y.Color : x.Size == y.Size)).ToList();
                if (hits.Count > 0 && hits.Sum(y => y.Qty) >= qty)
                {
                    if (hits.Count == 1)
                    {
                        hits[0].It.ReturnedQty = Math.Max(hits[0].It.ReturnedQty, x.It.ReturnedQty);
                        if (x.Name.Length > hits[0].Name.Length) { hits[0].It.Product = x.It.Product; hits[0].Name = x.Name; }
                    }
                    continue;
                }
            }
            if (!x.HasVariant && x.Sku.Length == 0)
            {
                // dòng trống chỉ bị bỏ khi đã có dòng có màu/size (hoặc sku) cùng tên hàng; các dòng trống với nhau giữ nguyên.
                if (output.Any(y => (y.HasVariant || y.Sku.Length > 0) && Compat(x.Name, y.Name))) continue;
            }
            else
            {
                var m = output.FirstOrDefault(y => Same(y, x));
                if (m is not null)
                {
                    m.Qty = Math.Max(m.Qty, qty);
                    m.It.ReturnedQty = Math.Max(m.It.ReturnedQty, x.It.ReturnedQty);
                    if (x.Name.Length > m.Name.Length) { m.It.Product = x.It.Product; m.Name = x.Name; }
                    if (x.Premium) m.Premium = true;
                    if (m.It.ImportPrices is null && x.It.ImportPrices is not null) m.It.ImportPrices = x.It.ImportPrices;
                    continue;
                }
            }
            output.Add(new Info { It = Copy(x.It), Name = x.Name, Color = x.Color, Size = x.Size, Sku = x.Sku, Qty = qty, Premium = x.Premium });
        }

        var res = output.Select(y => { y.It.Qty = y.Qty; return y.It; }).ToList();
        if (res.Count >= items.Count) return items;
        int Rank(OrderItem it)
        {
            var i = items.FindIndex(z => (z.Color ?? "") == (it.Color ?? "") && (z.Size ?? "") == (it.Size ?? ""));
            return i < 0 ? 1_000_000_000 : i;
        }
        return res.Select((it, idx) => (it, idx)).OrderBy(t => Rank(t.it)).ThenBy(t => t.idx).Select(t => t.it).ToList(); // sort ổn định như JS
    }

    private static string KeyOf(OrderItem item)
    {
        var sku = SkuOf(item);
        return sku.Length > 0 ? "SKU:" + sku : $"[{item.Product ?? ""}\u0001{item.Color ?? ""}\u0001{item.Size ?? ""}]";
    }

    /// <summary>mergeImportedItems(previous, incoming, mode)</summary>
    public static List<OrderItem> Merge(List<OrderItem> previous, List<OrderItem> incoming, ImportProductMode mode)
    {
        if (mode == ImportProductMode.Replace) return incoming.Select(Copy).ToList();

        var replacements = new Dictionary<string, List<OrderItem>>();
        var replacementOrder = new List<string>();
        foreach (var item in incoming)
        {
            var k = KeyOf(item);
            if (!replacements.TryGetValue(k, out var list)) { replacements[k] = list = new(); replacementOrder.Add(k); }
            list.Add(item);
        }
        var result = new List<OrderItem>();
        var seen = new HashSet<string>();
        foreach (var item in previous)
        {
            var k = KeyOf(item);
            if (replacements.TryGetValue(k, out var rep)) { if (!seen.Contains(k)) result.AddRange(rep); }
            else result.Add(item);
            seen.Add(k);
        }
        foreach (var k in replacementOrder) if (!seen.Contains(k)) result.AddRange(replacements[k]);
        return Dedupe(result).Select(Copy).ToList();
    }
}
