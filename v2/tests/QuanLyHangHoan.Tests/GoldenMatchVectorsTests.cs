using System.IO;
using System.Runtime.CompilerServices;
using System.Text.Encodings.Web;
using System.Text.Json;
using QuanLyHangHoan.Core.Models;
using QuanLyHangHoan.Core.Stock;

namespace QuanLyHangHoan.Tests;

/// <summary>
/// Bộ ca thử CHUNG cho việc nhận mã phụ: máy tính (C#) sinh, cloud (match.ts) phải ra y hệt, để quét trên điện thoại khi tắt máy
/// vẫn vào đúng kệ. Sinh lại: QLHH_REGEN_GOLDEN=1. Dữ liệu GIẢ.
/// </summary>
public sealed class GoldenMatchVectorsTests
{
    private static string Here([CallerFilePath] string here = "") => Path.GetDirectoryName(here)!;
    private static string VectorFile() => Path.GetFullPath(Path.Combine(Here(), "..", "..", "..", "cloud", "golden", "match-vectors.json"));

    private static SkuCode C(string main, string sub, string name, string color = "", string size = "") => new(main, sub, color, size, name);

    private static readonly SkuCode[] Catalog =
    [
        C("ALFA", "ALFA_Nau_M", "Áo Polo Len Demo/ ALFA Nam Nữ"), C("ALFA", "ALFA_Nauthuong_M", "Áo Polo Len Demo/ ALFA Nam Nữ"),
        C("BETA", "BETA_Den_M", "Áo Hoodie Demo/ BETA"),
        C("URBAN", "URBAN_Nau_M", "Áo Polo Demo/ URBAN"), C("URBAN", "URBAN_Den_M", "Áo Polo Demo/ URBAN"),
        C("STRIPES", "Stripes_Nau_L", "Áo Polo Demo/ STRIPES"), C("STRIPES", "Stripes_Xam_M", "Áo Polo Demo/ STRIPES", "sắc: Xám", "M"),
        C("STRIPES", "Stripes_Xam_L", "Áo Polo Demo/ STRIPES", "Xám", "L"),
        C("MORI", "MORI_NauMori_L", "Áo Polo Demo/ MORI"),
        C("Altic", "Altic_M", "Quần Demo/ ALTIC"), C("Altic", "Altic_L", "Quần Demo/ ALTIC"),
        C("PLAIN", "PLAIN_M_Trang", "Áo Polo Demo/ PLAIN"), C("PLAIN", "PLAIN_M_XanhThan", "Áo Polo Demo/ PLAIN"),
        C("SET", "SET_BeKem_duoi58kg", "Áo Set Demo/ SET"),
        C("LEM", "LEM_KemNau_S", "Áo Polo Demo/ LEM"), C("LEM", "LEM_XanhNau_S", "Áo Polo Demo/ LEM"),
        C("TWIN", "TWIN_NauKem_S", "Áo Polo Demo/ TWIN"), C("TWIN", "TWIN_KemNau_S", "Áo Polo Demo/ TWIN"),
        C("DOI", "DOI_Do_M", "Áo Sweater Demo/ DOI"), C("DOI2", "DOI2_Do_M", "Áo Sweater Demo/ DOI"),
        // 26/12/2026: tên cụt, tên đuôi, "Logo Thêu" theo loại hàng, màu Tiêu Đậm
        C("zipdemo", "zipdemo_Den_M", "Áo Khoác Zip Trơn Vải Demo Chống Nắng Form Rộng"), C("zipdemo", "zipdemo_TieuDam_M", "Áo Khoác Zip Trơn Vải Demo Chống Nắng Form Rộng"), C("zipdemo", "zipdemo_XamTieu_M", "Áo Khoác Zip Trơn Vải Demo Chống Nắng Form Rộng"),
        C("zipdemo", "zipdemo_XamTieu_L", "Áo Khoác Zip Trơn Vải Demo Chống Nắng Form Rộng"), C("PIKO", "PIKO_XamTieuDam_M", "Áo Hoodie Demo/ PIKO"), C("PIKO", "PIKO_XamTieu_M", "Áo Hoodie Demo/ PIKO"),
        C("cardi", "cardi_Den_M", "Áo Cardigan Len Demo Organic/ Logo Thêu"), C("polot", "polot_Den_M", "Áo Polo Demo Shop/ Logo thêu"), C("polonu", "polonu_Den_M", "Áo Polo Nữ Demo/ Logo Thêu"),
        C("Bee", "Bee_Den_M", "Áo Babytee Demo / Bee Logo Đứng Form Ôm"),
    ];

    private static OrderItem I(string product, string color, string size, string? sku = null) => new() { Product = product, Color = color, Size = size, Qty = 1, Sku = sku };

    private static readonly OrderItem[] Items =
    [
        I("[ DEAL ] Áo Polo Len Demo/ ALFA Nam Nữ", "Nâu", "M"), I("Áo Polo Len Demo/ ALFA Nam Nữ", "Nâu - Premium Cao Cấp", "M"),
        I("ALFA", "Nâu", "M"), I("alfa", "nâu", "m"), I("Áo Polo Len Demo/ ALFA Nam Nữ", "Đỏ", "M"), I("Áo Polo Len Demo/ ALFA Nam Nữ", "", ""), I("CFV [ Lavi Studio x Demo ] Áo Polo Len Demo/ ALFA Nam Nữ - Premium Cao Cấp", "Nâu", "M"), I("CFV [ DEAL ] Áo Hoodie Demo/ BETA", "Đen", "M"),
        I("Áo Polo Len Demo/ ALFA Nam Nữ - Premium Cao Cấp", "Nâu", "M"),
        I("𝐋𝐚𝐯𝐢 Áo Hoodie Demo/ BETA", "Đen", "M"), I("Áo Polo Demo/ BETA", "Đen", "M"), I("tên lạ", "màu lạ", "M", "beta_den_m"), I("tên lạ", "", "", "KHONG_CO"),
        I("URBAN", "Nâu Urban", "M"), I("URBAN", "Đen Urban", "M"), I("STRIPES", "Nâu Mori", "L"), I("STRIPES", "Nâu", "L"), I("STRIPES", "Xám", "M"), I("STRIPES", "Xám Đậm", "M"),
        I("ALTIC", "Be", "M"), I("Quần Demo/ ALTIC", "Trắng kem", "L"), I("ALTIC", "Be", "XXL"),
        I("PLAIN", "Trắng", "M"), I("Áo Polo Demo/ PLAIN", "Xanh Than", "M"), I("SET", "Be Kem", "dưới58kg"),
        I("LEM", "Nâu Kem", "S"), I("LEM", "Nâu Xanh", "S"), I("LEM", "Kem Nâu", "S"), I("TWIN", "Nâu Kem", "S"), I("TWIN", "Kem Nâu", "S"), I("LEM", "Nâu Đỏ", "S"),
        I("Áo Sweater Demo/ DOI", "Đỏ", "M"), I("DOI", "Đỏ", "M"), I("Sản phẩm không liên quan", "Đen", "M"),
        // tên dính màu + size, cột Màu/Size trống (25/12/2026)
        I("stripes xám đậm L", "", ""), I("STRIPES Xám M", "", ""), I("stripes nâu L", "", ""), I("stripes tím L", "", ""), I("Altic L", "", ""), I("stripes xám đậm L - Premium", "", ""),
        I("Áo Polo Demo/ STRIPES Nam Nữ Unisex Xám Đậm L", "", ""), I("Áo Polo Demo/ STRIPES Nam Nữ Unisex - Premium Cao Cấp Xám Đậm M", "", ""), I("Áo Polo Demo/ STRIPES Nam Nữ Unisex Tím L", "", ""),
        I("Áo Polo Demo/ STRIPES Nam Nữ Unisex", "Xám Đậm", "L"), I("STRIPES", "Xám Đậm - Premium", "L"), I("STRIPES", "Đậm", "L"),
        // 26/12/2026
        I("Áo Khoác Zip Trơn Vải Demo Ch", "Đen", "M"), I("Áo Khoác", "Đen", "M"), I("[Nhãn Khác] Áo Khoác Zip Trơn Vải Demo Ch", "Đen", "M"), I("Áo Khoác Zip Trơn Vải Demo Ch", "Xám Tiêu Đậm", "M"), I("Áo Khoác Zip Trơn Vải Demo Ch", "X.Tiêu Đậm", "M"),
        I("Áo Khoác Zip Trơn Vải Demo Ch", "Xám Tiêu", "M"), I("Áo Khoác Zip Trơn Vải Demo Ch", "Xám Tiêu Đậm", "L"), I("PIKO", "Tiêu Đậm", "M"), I("PIKO", "Xám Tiêu (Lông Cáo)", "M"),
        I("Áo Cardigan Len Demo Hàn Quốc Local Brand / Logo Thêu Unisex Nam Nữ", "Đen", "M"), I("Áo Hoodie Demo / Logo Thêu", "Đen", "M"), I("LOGO THÊU", "Đen", "M"),
        I("Áo Polo Demo Shop/ Logo thêu Full Cotton Oversize", "Đen", "M"), I("BEE LOGO ĐỨNG", "Đen", "M"), I("BEE 12OZ", "Đen", "M"),
    ];

    private static object Item(OrderItem i) => new { product = i.Product, color = i.Color, size = i.Size, sku = i.Sku ?? "" };

    private static string Build()
    {
        var order = new Order { Id = "P1", OrderId = "DEMO-1" };
        var cases = Items.Select(i => new
        {
            item = Item(i), sub = SkuMatch.Items([i], Catalog).GetValueOrDefault(SkuMatch.ItemKey(i)),
            key = SkuMatch.ItemKey(i), alias = SkuMatch.AliasKey(order, i),
        }).ToList();
        var chosen = I("STRIPES", "Xám Đậm", "M");
        var aliases = new Dictionary<string, string> { [SkuMatch.ItemKey(chosen)] = "Stripes_Xam_M" };
        var siblings = new[] { I("STRIPES", "Xám Đậm", "L"), I("STRIPES", "Xám Đậm", "XL"), I("STRIPES", "Nâu", "L"), I("STRIPES", "Xám Đậm - Premium", "L") }
            .Select(i => new { item = Item(i), sub = SkuMatch.Sibling(i, aliases, Catalog) }).ToList();
        // 26/12/2026: gắn mã theo MẪU: một lần chọn, mọi màu / size của tên đó tự nhận khi khớp đúng một mã
        var modelItem = I("Áo Thú Cưng Demo Form Mới Cao Cấp", "Nâu", "M");
        var modelAliases = new Dictionary<string, string> { [SkuMatch.ModelKey(modelItem)] = "ALFA_Nau_M" };
        var models = new[] { modelItem, I("Áo Thú Cưng Demo Form Mới Cao Cấp - Premium Cao Cấp", "Nâu - Premium Cao Cấp", "M"), I("Áo Thú Cưng Demo Form Mới Cao Cấp", "Đỏ", "M"), I("Áo Thú Cưng Demo Form Mới Cao Cấp", "Nâu", "L"),
                I("Áo Thú Cưng Demo Form Mới Cao Cấp", "", ""), I("Tên khác hẳn", "Nâu", "M") }
            .Select(i => new { item = Item(i), sub = SkuMatch.ByModel(i, modelAliases, Catalog), key = SkuMatch.ModelKey(i) }).ToList();
        return JsonSerializer.Serialize(new
        {
            description = "Bộ ca thử chung nhận mã phụ, do C# sinh (GoldenMatchVectorsTests). Dữ liệu giả.",
            orderId = order.OrderId,
            catalog = Catalog.Select(c => new { main = c.Main, sub = c.Sub, color = c.Color, size = c.Size, name = c.Name }),
            cases, aliases, siblings, modelAliases, models,
        }, new JsonSerializerOptions { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping }).Replace("\r\n", "\n") + "\n";
    }

    [Fact]
    public void Match_vectors_file_matches_how_the_pc_recognises_returned_items()
    {
        var text = Build();
        var path = VectorFile();
        if (Environment.GetEnvironmentVariable("QLHH_REGEN_GOLDEN") == "1") File.WriteAllText(path, text);
        Assert.True(File.ReadAllText(path).Replace("\r\n", "\n") == text, "cloud/golden/match-vectors.json lệch với C#: sinh lại nếu đổi luật có chủ ý");
    }
}
