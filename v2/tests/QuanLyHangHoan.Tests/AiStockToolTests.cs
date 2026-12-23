using System.Text.Json.Nodes;
using QuanLyHangHoan.Core.Stock;
using QuanLyHangHoan.Data;
using QuanLyHangHoan.Data.Ai;

namespace QuanLyHangHoan.Tests;

/// <summary>Công cụ kho của AI: mã hết/sắp hết, cần lấy, hàng hỏng, tìm theo chữ/số kệ. Dữ liệu GIẢ.</summary>
public sealed class AiStockToolTests
{
    private static StockCell Cell(string id, string product, string color, string size, int onHand, int damaged, int pending, int sold7, int sold30, int toPick = 0, int shelf = 0, string sku = "")
        => new(new StockVariant(id, "i" + id, product, color, size, false, 0, 100000, "NORMAL"), onHand, damaged, pending, sold7, sold30) { ToPick = toPick, Shelf = shelf, Sku = sku };

    private static AiOrderTools Tools(params StockCell[] cells)
    {
        var shelves = cells.Where(c => c.Sku.Length > 0).Select((c, i) => new StockShelf("K" + (i + 1), c.Variant.Id, c.Shelf)).ToList();
        var snap = new StockSnapshot(cells, [], null, null) { Shelves = shelves };
        return new AiOrderTools(() => [], () => new DateTime(2026, 12, 24, 10, 0, 0), stock: () => snap);
    }

    private static JsonObject Run(AiOrderTools t, string json) => (JsonObject)JsonNode.Parse(t.Execute("stock_status", json).Json)!;

    private static readonly StockCell[] Data =
    {
        Cell("a", "Áo thun FAKE", "Đen", "M", onHand: 0, damaged: 0, pending: 0, sold7: 5, sold30: 20, sku: "AO-DEN-M"),                       // hết
        Cell("b", "Áo thun FAKE", "Trắng", "L", onHand: 6, damaged: 1, pending: 0, sold7: 4, sold30: 30, toPick: 3, shelf: 2, sku: "AO-TRANG-L"), // sắp hết (6/ (30/30)=6 ngày)
        Cell("c", "Quần FAKE", "Xám", "S", onHand: 50, damaged: 0, pending: 0, sold7: 1, sold30: 3, sku: "QUAN-XAM-S"),                        // ổn
        Cell("d", "Nón FAKE", "Be", "F", onHand: 9, damaged: 2, pending: 0, sold7: 0, sold30: 0, sku: "NON-BE-F"),                           // ế
    };

    [Fact]
    public void Out_lists_only_sold_out_items_and_suggests_restock()
    {
        var r = Run(Tools(Data), "{\"mode\":\"out\"}");
        var items = r["items"]!.AsArray();
        Assert.Equal(1, r["count"]!.GetValue<int>());
        Assert.Equal("AO-DEN-M", (string?)items[0]!["sku"]);
        Assert.Equal(20, items[0]!["suggestIn"]!.GetValue<int>());
    }

    [Fact]
    public void Low_lists_items_running_out_within_a_week()
    {
        var r = Run(Tools(Data), "{\"mode\":\"low\"}");
        var skus = r["items"]!.AsArray().Select(i => (string?)i!["sku"]).ToList();
        Assert.Equal(new[] { "AO-TRANG-L" }, skus);
        Assert.Equal(6, r["items"]![0]!["daysLeft"]!.GetValue<int>());
    }

    [Fact]
    public void ToPick_shows_need_shelf_and_missing()
    {
        var r = Run(Tools(Data), "{\"mode\":\"to_pick\"}");
        var i = r["items"]![0]!;
        Assert.Equal("AO-TRANG-L", (string?)i["sku"]);
        Assert.Equal(3, i["toPick"]!.GetValue<int>());
        Assert.Equal(0, i["missing"]!.GetValue<int>());
    }

    [Fact]
    public void Damaged_and_idle_and_find_work()
    {
        var t = Tools(Data);
        Assert.Equal(2, Run(t, "{\"mode\":\"damaged\"}")["count"]!.GetValue<int>());
        Assert.Equal("NON-BE-F", (string?)Run(t, "{\"mode\":\"idle\"}")["items"]![0]!["sku"]);
        var f = Run(t, "{\"mode\":\"find\",\"query\":\"ao trang\"}");
        Assert.Equal("AO-TRANG-L", (string?)f["items"]![0]!["sku"]);
        Assert.Equal("K2", (string?)f["items"]![0]!["shelfCode"]);
    }

    [Fact]
    public void Summary_counts_and_missing_stock_provider_is_reported_honestly()
    {
        var s = Run(Tools(Data), "{}");
        Assert.Equal(4, s["skuCount"]!.GetValue<int>());
        Assert.Equal(1, s["outCount"]!.GetValue<int>());
        Assert.Equal(1, s["lowCount"]!.GetValue<int>());
        var none = (JsonObject)JsonNode.Parse(new AiOrderTools(() => []).Execute("stock_status", "{}").Json)!;
        Assert.NotNull(none["error"]);
    }

    [Fact]
    public void Tool_is_offered_for_stock_questions()
    {
        Assert.Contains("stock_status", AiOrderTools.DefinitionsFor("mã nào sắp hết hàng trong kho?"));
        Assert.Contains("stock_status", AiOrderTools.DefinitionsFor("hôm nay cần lấy bao nhiêu hàng ở kệ"));
        Assert.DoesNotContain("stock_status", AiOrderTools.DefinitionsFor("tuần này hoàn bao nhiêu đơn shopee"));
    }
}
