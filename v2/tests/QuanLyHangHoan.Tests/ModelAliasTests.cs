using QuanLyHangHoan.Core.Models;
using QuanLyHangHoan.Core.Stats;
using QuanLyHangHoan.Core.Stock;

namespace QuanLyHangHoan.Tests;

/// <summary>
/// 26/12/2026: gắn mã theo MẪU (một lần cho cả tên đăng bán) và tên có chữ thừa trước dấu [...] ("CFV [ ... ] Áo Polo ... / MASON").
/// Tên và mã bịa.
/// </summary>
public sealed class ModelAliasTests
{
    private static readonly SkuCode[] Codes =
    [
        new("PET", "PET_Hong_M", "Hồng", "M", "Áo Sweater Demo Thú Cưng/ PET"), new("PET", "PET_Hong_L", "Hồng", "L", "Áo Sweater Demo Thú Cưng/ PET"),
        new("PET", "PET_Den_M", "Đen", "M", "Áo Sweater Demo Thú Cưng/ PET"), new("PET", "PET_Dentron_M", "Đentron", "M", "Áo Sweater Demo Thú Cưng/ PET"),
        new("PET", "PET_Dentron_L", "Đentron", "L", "Áo Sweater Demo Thú Cưng/ PET"),
        new("MASON", "MASON_Kem_L", "Kem", "L", "Áo Polo Len Demo Mềm Mại/ MASON"), new("MASON", "MASON_Kem_M", "Kem", "M", "Áo Polo Len Demo Mềm Mại/ MASON"),
    ];

    private static OrderItem I(string product, string color, string size) => new() { Product = product, Color = color, Size = size, Qty = 1 };

    [Fact]
    public void A_word_before_the_leading_bracket_is_not_part_of_the_type_of_product()
    {
        var name = "CFV [ Lavi Studio x Demo ] Áo Polo Len Demo Mềm Mại/ MASON - Premium Cao Cấp";
        Assert.Equal(ProductNames.TypeKey("Áo Polo Len Demo Mềm Mại/ MASON"), ProductNames.TypeKey(name));
        // tên không có chữ thừa vẫn như cũ
        Assert.Equal("aopolo", ProductNames.TypeKey("[ DEAL ] Áo Polo Len Demo/ ALFA"));
    }

    [Fact]
    public void Tiktok_style_name_with_a_leading_tag_still_finds_its_code()
    {
        var found = SkuMatch.Items([I("CFV [ Lavi Studio x Demo ] Áo Polo Len Demo Mềm Mại/ MASON - Premium Cao Cấp", "Kem", "L")], Codes);
        Assert.Equal("MASON_Kem_L", found.Values.Single());
    }

    [Fact]
    public void Choosing_a_code_for_the_whole_model_covers_every_colour_and_size_that_fits_exactly_one_code()
    {
        var name = "Áo Sweater Thú Cưng Form Mới Cao Cấp - Premium Cao Cấp";   // không có mã mẫu: máy không tự nhận được
        Assert.Empty(SkuMatch.Items([I(name, "Hồng phấn", "M")], Codes));
        var aliases = new Dictionary<string, string> { [SkuMatch.ModelKey(I(name, "Hồng", "M"))] = "PET_Hong_M" };
        Assert.Equal("PET_Hong_L", SkuMatch.ByModel(I(name, "Hồng", "L"), aliases, Codes));
        Assert.Equal("PET_Den_M", SkuMatch.ByModel(I(name, "Đen", "M"), aliases, Codes));
        Assert.Equal("PET_Hong_M", SkuMatch.ByModel(I("Áo Sweater Thú Cưng Form Mới Cao Cấp", "Hồng", "M"), aliases, Codes));   // ghi Premium hay không: cùng mẫu
    }

    [Fact]
    public void Model_choice_never_guesses()
    {
        var name = "Áo Sweater Thú Cưng Form Mới Cao Cấp";
        var aliases = new Dictionary<string, string> { [SkuMatch.ModelKey(I(name, "Hồng", "M"))] = "PET_Hong_M" };
        Assert.Null(SkuMatch.ByModel(I(name, "Tím", "M"), aliases, Codes));                  // màu không có trong mẫu
        Assert.Null(SkuMatch.ByModel(I(name, "Hồng", "XL"), aliases, Codes));                // size không có
        Assert.Null(SkuMatch.ByModel(I(name, "", ""), aliases, Codes));                      // không ghi màu lẫn size
        Assert.Null(SkuMatch.ByModel(I("Tên khác hẳn", "Hồng", "M"), aliases, Codes));       // tên khác không dính
        Assert.Null(SkuMatch.ByModel(I(name, "Hồng", "M"), new Dictionary<string, string>(), Codes));
        // mã đã chọn không còn trong bảng mã
        Assert.Null(SkuMatch.ByModel(I(name, "Hồng", "M"), new Dictionary<string, string> { [SkuMatch.ModelKey(I(name, "", ""))] = "KHONG_CO" }, Codes));
    }

    [Fact]
    public void A_model_key_never_looks_like_an_item_key_so_siblings_ignore_it()
    {
        var name = "Áo Sweater Thú Cưng Form Mới Cao Cấp";
        var aliases = new Dictionary<string, string> { [SkuMatch.ModelKey(I(name, "Hồng", "M"))] = "PET_Hong_M" };
        Assert.Null(SkuMatch.Sibling(I(name, "Hồng", "L"), aliases, Codes));
    }
}
