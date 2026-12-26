using System.Text.RegularExpressions;
using QuanLyHangHoan.Core.Import;
using QuanLyHangHoan.Core.Models;
using QuanLyHangHoan.Core.Stats;

namespace QuanLyHangHoan.Core.Stock;

/// <summary>Một mã phụ trong bảng mã SKU (Salework): mã chính là mã của mẫu, mã phụ là mẫu + màu + size.</summary>
public sealed record SkuCode(string Main, string Sub, string Color, string Size, string Name);

/// <summary>Ghép bài đăng Shopee với mã SKU. SKU trên Shopee gần như trống nên ghép theo tên; không chắc thì để trống, không đoán.</summary>
public static class SkuMatch
{
    private static readonly Regex AfterSlash = new(@"/\s*([^\s/,\-–—]+)", RegexOptions.CultureInvariant);
    // chữ sau "/" quá chung chung, không dùng để nhận mẫu
    private static readonly HashSet<string> Generic = ["logo", "tron", "len", "ao", "quan", "unisex", "local"];

    private static string Token(string name)
    {
        var tidy = ProductNames.Tidy(name);
        var m = AfterSlash.Match(tidy);
        var t = m.Success ? m.Groups[1].Value : tidy.Contains(' ') ? "" : tidy;   // tên ngắn chỉ có mã
        var key = LegacyText.Key(t);
        return Generic.Contains(key) ? "" : key;
    }

    private static string NameKey(string name) => LegacyText.Key(ProductNames.Tidy(name));

    /// <summary>itemId -> mã chính. <paramref name="manual"/> (người dùng tự chọn) luôn thắng.</summary>
    public static Dictionary<string, string> Models(IReadOnlyList<StockVariant> variants, IReadOnlyList<SkuCode> catalog, IReadOnlyDictionary<string, string> manual)
    {
        var products = catalog.GroupBy(c => c.Main, StringComparer.Ordinal).Select(g => (Main: g.Key, g.First().Name)).ToList();
        var byName = products.ToLookup(p => NameKey(p.Name), p => p.Main);
        var byToken = products.SelectMany(p => new[] { LegacyText.Key(p.Main), Token(p.Name) }.Where(k => k.Length > 0).Distinct().Select(k => (k, p)))
            .ToLookup(x => x.k, x => x.p);
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var item in variants.GroupBy(v => v.ItemId, StringComparer.Ordinal))
        {
            if (manual.TryGetValue(item.Key, out var chosen)) { result[item.Key] = chosen; continue; }
            var name = item.First().Product;
            var hits = byName[NameKey(name)].Distinct().ToList();
            if (hits.Count != 1 && Token(name) is { Length: > 0 } token)
            {
                var candidates = byToken[token].ToList();
                if (name.Contains(' ')) candidates = candidates.Where(p => ProductNames.TypeKey(p.Name) == ProductNames.TypeKey(name)).ToList();
                hits = candidates.Select(p => p.Main).Distinct().ToList();
            }
            if (hits.Count != 1 && Loosely(name, products) is { } loose) hits = [loose];
            if (hits.Count == 1) result[item.Key] = hits[0];
        }
        return result;
    }

    /// <summary>
    /// Tên sàn / Sheet cắt bớt (26/12/2026), chỉ nhận khi đúng MỘT mẫu hợp: tên cụt đuôi hoặc thêm đuôi so với bảng mã; tên chỉ còn phần sau dấu "/"
    /// ("BASIC LOGO THÊU ĐỨNG"); chữ sau "/" chung chung ("Logo Thêu") thì phải cùng loại hàng (3 chữ đầu).
    /// </summary>
    private static string? Loosely(string name, List<(string Main, string Name)> products)
    {
        var tidy = ProductNames.Tidy(name);
        var key = LegacyText.Key(tidy);
        var tagged = name.Contains('[');   // "[Logo Kim Loại] Áo Sweater ..." cụt đuôi: nhãn trong ngoặc có thể là mẫu khác, không suy từ phần đầu tên
        string? Only(Func<string, bool> fits) => products.Where(p => fits(ProductNames.Tidy(p.Name))).Select(p => p.Main).Distinct().Take(2).ToList() is [var one] ? one : null;
        if (key.Length >= 15 && Only(n => LegacyText.Key(n) is { Length: >= 15 } k && ((!tagged && k.StartsWith(key, StringComparison.Ordinal)) || key.StartsWith(k, StringComparison.Ordinal))) is { } same) return same;
        if (!tidy.Contains('/')) return key.Length >= 8 && tidy.Contains(' ') ? Only(n => LegacyText.Key(Tail(n)).StartsWith(key, StringComparison.Ordinal)) : null;
        if (Token(name).Length > 0) return null;
        var (kind, label) = (Head(tidy, 3), Head(Tail(tidy), 2));
        return label.Length == 0 ? null : Only(n => Head(Tail(n), 2) == label && Head(n, 3) == kind);
    }

    private static string Tail(string tidy) => tidy.IndexOf('/') is var at and >= 0 ? tidy[(at + 1)..] : "";
    private static string Head(string text, int count) => string.Concat(text.Split(' ', StringSplitOptions.RemoveEmptyEntries).Take(count).Select(LegacyText.Key));

    /// <summary>
    /// variantId -> mã phụ, chỉ khi đúng một mã khớp màu + size. Màu và size đọc ngay từ mã phụ (MÃ_Màu_Size, có mẫu ghi Size trước Màu).
    /// Một bài đăng bán nhiều mẫu ghi mẫu trong tên màu ("Nâu Koda"): xếp về mã chính đó nếu cùng loại sản phẩm, như Salework.
    /// </summary>
    public static Dictionary<string, SkuCode> Variants(IReadOnlyList<StockVariant> variants, IReadOnlyList<SkuCode> catalog, IReadOnlyDictionary<string, string> models)
    {
        var byMain = catalog.ToLookup(c => c.Main, StringComparer.Ordinal);
        var mains = catalog.GroupBy(c => LegacyText.Key(c.Main)).Where(g => g.Select(c => c.Main).Distinct().Count() == 1).ToDictionary(g => g.Key, g => g.First());
        var premiumItems = variants.Where(v => v.Premium).Select(v => v.ItemId).ToHashSet(StringComparer.Ordinal);
        var result = new Dictionary<string, SkuCode>(StringComparer.Ordinal);
        foreach (var v in variants)
        {
            var hits = new List<SkuCode>();
            if (models.TryGetValue(v.ItemId, out var main))
            {
                hits = Find(byMain[main], v.Color, v.Size);
                if (hits.Count == 0) hits = Find(byMain[main], ColorWithout(v.Color, main), v.Size);   // "Nâu Urban" trên mẫu URBAN
                // mã không tách màu (ALTIC: Altic_S..XL): đúng size là đúng mã, màu nào cũng vậy
                if (hits.Count == 0 && v.Size.Length > 0 && byMain[main].All(c => Attributes(c).Color.Length == 0))
                    hits = byMain[main].Where(c => LegacyText.Key(Attributes(c).Size) == LegacyText.Key(v.Size)).ToList();
            }
            if (hits.Count == 0 && SplitModel(v.Color) is var (color, code) && mains.TryGetValue(code, out var other)
                && ProductNames.TypeKey(other.Name) == ProductNames.TypeKey(v.Product))
            {
                hits = Find(byMain[other.Main], color, v.Size);
                if (hits.Count == 0) hits = Find(byMain[other.Main], v.Color, v.Size);
            }
            if (hits.Count > 1 && hits.Any(IsRegular) && !hits.All(IsRegular))
                hits = v.Premium ? hits.Where(c => !IsRegular(c)).ToList() : premiumItems.Contains(v.ItemId) ? hits.Where(IsRegular).ToList() : hits;
            if (hits.Count == 1) result[v.Id] = hits[0];
        }
        return result;
    }

    /// <summary>Khóa của một món trên đơn (tên + màu + size + Premium), để nhớ mã người dùng đã chọn.</summary>
    public static string ItemKey(OrderItem item) => string.Join('|',
        LegacyText.Key(ProductNames.Tidy(StockRules.StripPremium(item.Product))), LegacyText.Key(StockRules.StripPremium(item.Color)),
        LegacyText.Key(StockRules.StripPremium(item.Size)), IsPremium(item) ? "p" : "");

    /// <summary>Khóa để nhớ mã người dùng chọn. Đơn không ghi màu lẫn size thì chỉ áp cho riêng đơn đó, không lan sang đơn cùng tên.</summary>
    public static string AliasKey(Order order, OrderItem item) =>
        StockRules.StripPremium(item.Color).Length == 0 && StockRules.StripPremium(item.Size).Length == 0 && string.IsNullOrWhiteSpace(item.Sku)
            ? order.OrderId + "|" + ItemKey(item) : ItemKey(item);

    /// <summary>
    /// Đã chọn mã cho một size thì size khác cùng tên + màu dùng chung mẫu và màu đã chọn. aliases: AliasKey -> mã phụ. Không chắc thì null.
    /// </summary>
    public static string? Sibling(OrderItem item, IReadOnlyDictionary<string, string> aliases, IReadOnlyList<SkuCode> catalog)
    {
        var want = ItemKey(item).Split('|');
        if (want[1].Length == 0 || want[2].Length == 0) return null;
        var found = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (key, sub) in aliases)
        {
            var parts = key.Split('|');
            if (parts.Length != 4 || parts[0] != want[0] || parts[1] != want[1] || parts[3] != want[3]) continue;
            if (catalog.FirstOrDefault(c => c.Sub == sub) is not { } picked) continue;
            var color = LegacyText.Key(Attributes(picked).Color);
            var same = catalog.Where(c => c.Main == picked.Main && IsRegular(c) == IsRegular(picked)
                && LegacyText.Key(Attributes(c).Color) == color && LegacyText.Key(Attributes(c).Size) == want[2]).ToList();
            if (same.Count != 1) return null;
            found.Add(same[0].Sub);
        }
        return found.Count == 1 ? found.First() : null;
    }

    /// <summary>
    /// Khóa nhớ "tên đăng bán này là mẫu của mã đã chọn" (26/12/2026): người dùng chọn một lần, mọi màu / size của tên đó tự nhận.
    /// Dạng "model|tên" nên không bao giờ lẫn với khóa món (đủ 4 phần) hay khóa riêng một đơn.
    /// </summary>
    public static string ModelKey(OrderItem item) => "model|" + LegacyText.Key(ProductNames.Tidy(StockRules.StripPremium(item.Product)));

    /// <summary>
    /// Mã phụ theo mẫu đã chọn: chỉ khi đơn có màu hoặc size và đúng MỘT mã của mẫu khớp. Không chắc thì null, để người dùng chọn.
    /// </summary>
    public static string? ByModel(OrderItem item, IReadOnlyDictionary<string, string> aliases, IReadOnlyList<SkuCode> catalog)
    {
        var color = StockRules.StripPremium(item.Color);
        var size = StockRules.StripPremium(item.Size);
        if (color.Length == 0 && size.Length == 0) return null;
        if (!aliases.TryGetValue(ModelKey(item), out var chosen) || catalog.FirstOrDefault(c => c.Sub == chosen) is not { } picked) return null;
        var codes = catalog.Where(c => c.Main == picked.Main).ToList();
        var hits = Find(codes, color, size);
        if (hits.Count == 0) hits = Find(codes, ColorWithout(color, picked.Main), size);
        if (hits.Count > 1 && hits.Any(IsRegular) && !hits.All(IsRegular)) hits = IsPremium(item) ? hits.Where(c => !IsRegular(c)).ToList() : hits.Where(IsRegular).ToList();
        return hits.Count == 1 ? hits[0].Sub : null;
    }

    private static bool IsPremium(OrderItem item) => StockRules.IsPremium(item.Product) || StockRules.IsPremium(item.Color) || StockRules.IsPremium(item.Size);

    /// <summary>
    /// Nhận món hàng hoàn của MỌI sàn thẳng từ bảng mã: ItemKey -> mã phụ. Trước hết theo ô SKU trên đơn, không có thì theo tên + màu + size.
    /// Không chắc thì không có trong kết quả. Đơn không ghi "Premium" là bản thường nếu mã có tách hai bản.
    /// </summary>
    public static Dictionary<string, string> Items(IEnumerable<OrderItem> items, IReadOnlyList<SkuCode> catalog)
    {
        var bySub = catalog.GroupBy(c => LegacyText.Key(c.Sub)).Where(g => g.Count() == 1).ToDictionary(g => g.Key, g => g.First().Sub);
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        var rest = new List<(string Key, OrderItem Item)>();
        foreach (var item in items.GroupBy(ItemKey).Select(g => (Key: g.Key, Item: g.FirstOrDefault(i => !string.IsNullOrWhiteSpace(i.Sku)) ?? g.First())))
            if (bySub.TryGetValue(LegacyText.Key(item.Item.Sku), out var sub)) result[item.Key] = sub;
            else rest.Add(item);

        var pseudo = new List<StockVariant>();
        var mains = catalog.GroupBy(c => c.Main).Select(g => g.First()).GroupBy(c => LegacyText.Key(c.Main)).Where(g => g.Count() == 1).ToDictionary(g => g.Key, g => g.First());
        foreach (var (key, item) in rest)
        {
            var product = ProductNames.Tidy(StockRules.StripPremium(item.Product));
            // đơn chỉ ghi đúng mã chính ("URBAN"): dùng tên đầy đủ trong bảng mã để biết loại hàng
            var own = mains.GetValueOrDefault(LegacyText.Key(product));
            if (own is not null) product = own.Name;
            else if (product.Contains(' ') && (item.Product ?? "").Contains('[')) product = "[] " + product;   // giữ dấu vết nhãn [..] cho Loosely
            var color = StockRules.StripPremium(item.Color);
            var size = StockRules.StripPremium(item.Size);
            pseudo.Add(new StockVariant(key, key, product, color, size, IsPremium(item), 0, 0, ""));
            pseudo.Add(new StockVariant(key + "#", key, product, "", "", true, 0, 0, ""));   // để bản không ghi Premium hiểu là bản thường
        }
        var models = Models(pseudo, catalog, new Dictionary<string, string>());
        foreach (var (key, item) in rest)
            if (mains.TryGetValue(LegacyText.Key(ProductNames.Tidy(StockRules.StripPremium(item.Product))), out var named)) models[key] = named.Main;
        var found = Variants(pseudo, catalog, models);
        foreach (var (key, _) in rest)
            if (found.TryGetValue(key, out var code)) result[key] = code.Sub;
        // tên dính cả màu + size ("stripes xám đậm L", cột Màu/Size trống): tách ra rồi nhận như bình thường
        foreach (var (key, item) in rest)
            if (!result.ContainsKey(key))
                foreach (var d in Derived(item, mains))
                    if (Items([d], catalog).Values.FirstOrDefault() is { } sub) { result[key] = sub; break; }
        // màu có chữ chỉ độ đậm nhạt mà bảng mã không có mã riêng ("Xám Đậm" -> "Xám")
        foreach (var (key, item) in rest)
            if (!result.ContainsKey(key) && ShadeLess(item) is { } plain && Items([plain], catalog).Values.FirstOrDefault() is { } sub2) result[key] = sub2;
        return result;
    }

    private static OrderItem? ShadeLess(OrderItem item)
    {
        var cw = StockRules.StripPremium(item.Color).Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (LegacyText.Key(string.Concat(cw)).Contains("tieu", StringComparison.Ordinal)) return null;   // Tiêu Đậm và Xám Tiêu là hai mã khác nhau: không bỏ chữ "Đậm"
        var less = cw.Where(x => !Shade.Contains(LegacyText.Key(x))).ToList();
        if (less.Count == 0 || less.Count == cw.Length) return null;
        return new OrderItem { Product = item.Product, Color = string.Join(' ', less) + (IsPremium(item) ? " Premium" : ""), Size = item.Size, Qty = 1, Sku = item.Sku };
    }

    private static readonly HashSet<string> Shade = ["dam", "nhat", "sang", "toi"];

    /// <summary>Tên dính màu + size ở đuôi (cột Màu và Size trống): "... / STRIPES Nam Nữ Unisex Xám Đậm L". Thử đuôi 3, 2, 1 chữ làm màu rồi không màu; mỗi lần thử cả bản bỏ chữ sắc độ. Mã mẫu do bảng mã quyết định, không đoán.</summary>
    private static List<OrderItem> Derived(OrderItem item, Dictionary<string, SkuCode> mains)
    {
        if (StockRules.StripPremium(item.Color).Length > 0 || StockRules.StripPremium(item.Size).Length > 0) return [];
        var w = ProductNames.Tidy(StockRules.StripPremium(item.Product)).Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (w.Length < 3 || !IsSize(w[^1])) return [];
        var tag = IsPremium(item) ? " Premium" : "";
        var ks = new List<int>();
        for (var k = w.Length - 4; k <= w.Length - 2; k++) if (k >= 1) ks.Add(k);
        ks.Add(w.Length - 1);
        var result = new List<OrderItem>();
        foreach (var k in ks)
        {
            var colorWords = w[k..^1].ToList();
            var lessShade = colorWords.Where(x => !Shade.Contains(LegacyText.Key(x))).ToList();
            var forms = new List<List<string>> { colorWords };
            if (lessShade.Count > 0 && lessShade.Count < colorWords.Count) forms.Add(lessShade);
            foreach (var f in forms)
                result.Add(new OrderItem { Product = string.Join(' ', w[..k]), Color = string.Join(' ', f) + tag, Size = w[^1], Qty = 1, Sku = item.Sku });
        }
        return result;
    }

    /// <summary>Màu và size của một mã phụ. Cột Màu / Size trong tệp trống hoặc lỗi thì đọc từ chính mã (MÃ_Màu_Size hoặc MÃ_Size_Màu).</summary>
    public static (string Color, string Size) Attributes(SkuCode code)
    {
        var color = code.Color.StartsWith("sắc:", StringComparison.OrdinalIgnoreCase) ? code.Color[4..].Trim() : code.Color;
        var rest = code.Sub.StartsWith(code.Main, StringComparison.OrdinalIgnoreCase) ? code.Sub[code.Main.Length..] : code.Sub;
        var parts = rest.Split('_', StringSplitOptions.RemoveEmptyEntries).ToList();
        var at = parts.FindIndex(p => IsSize(p));
        if (at < 0 && parts.Count > 1) at = parts.Count - 1;
        var size = code.Size.Length > 0 ? code.Size : at < 0 ? "" : parts[at];
        if (at >= 0) parts.RemoveAt(at);
        return (color.Length > 0 ? color : string.Join(' ', parts), size);
    }

    private static bool IsSize(string part) => StockRules.SizeRank(part) < StockRules.SizeRank("") || LegacyText.Key(part).StartsWith("duoi", StringComparison.Ordinal);

    /// <summary>"Nâu Koda" -> (Nâu, koda). Màu một chữ thì không tách.</summary>
    private static (string Color, string Code)? SplitModel(string color)
    {
        var at = color.LastIndexOf(' ');
        return at <= 0 ? null : (color[..at], LegacyText.Key(color[(at + 1)..]));
    }

    /// <summary>Tên màu hiển thị khi mã mẫu đã nằm ở tên dòng: "Nâu Koda" của mã KODA -> "Nâu".</summary>
    public static string ColorWithout(string color, string main) =>
        SplitModel(color) is var (rest, code) && code == LegacyText.Key(main) ? rest : color;

    private static readonly Regex Parens = new(@"\([^)]*\)", RegexOptions.CultureInvariant);
    private static readonly string[] DarkGrey = ["tieudam", "xamtieudam", "xtieudam"];

    private static List<SkuCode> Find(IEnumerable<SkuCode> codes, string color, string size)
    {
        var list = codes as IReadOnlyList<SkuCode> ?? codes.ToList();
        color = Parens.Replace(color, " ").Trim();   // "Xanh Than (Lông Cáo)"
        var hits = FindExact(list, LegacyText.Key(color), size);
        if (hits.Count == 0 && DarkGrey.Contains(LegacyText.Key(color)))   // Xám Tiêu Đậm = X.Tiêu Đậm = Tiêu Đậm
            hits = DarkGrey.SelectMany(c => FindExact(list, c, size)).DistinctBy(x => x.Sub).ToList();
        if (hits.Count > 0) return hits;
        // sàn ghi "Nâu Kem", Salework ghi "KemNâu": chỉ khi đúng một mã khớp với thứ tự chữ đảo
        var words = color.Split([' ', '-', ','], StringSplitOptions.RemoveEmptyEntries).Select(LegacyText.Key).Where(w => w.Length > 0).ToList();
        if (words.Count is < 2 or > 3) return hits;
        var forms = Orders(words).Select(o => string.Concat(o)).Distinct().ToList();
        foreach (var form in forms) hits.AddRange(FindExact(list, form, size));
        return hits.DistinctBy(x => x.Sub).ToList();
    }

    private static List<SkuCode> FindExact(IReadOnlyList<SkuCode> codes, string c, string size)
    {
        var s = LegacyText.Key(size);
        string[] wanted = [c + s, s + c, c + "thuong" + s, s + c + "thuong"];
        return codes.Where(x => x.Sub.StartsWith(x.Main, StringComparison.OrdinalIgnoreCase) && wanted.Contains(LegacyText.Key(x.Sub[x.Main.Length..]))).ToList();
    }

    private static IEnumerable<List<string>> Orders(List<string> words) =>
        words.Count == 1 ? [words] : words.SelectMany((w, i) => Orders(words.Where((_, j) => j != i).ToList()).Select(rest => new[] { w }.Concat(rest).ToList()));

    // Salework ghi bản thường bằng đuôi "thuong" ở màu: "Nâuthuong"
    private static bool IsRegular(SkuCode c) => LegacyText.Key(c.Sub).Contains("thuong", StringComparison.Ordinal);
}
