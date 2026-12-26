using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json.Nodes;
using QuanLyHangHoan.Core.Models;
using QuanLyHangHoan.Core.Stock;
using QuanLyHangHoan.Data;
using QuanLyHangHoan.Data.Cloud;

namespace QuanLyHangHoan.Tests;

/// <summary>27/12/2026: máy tính và điện thoại dùng chung một sổ kho; tiến độ kiểm kê; xuất kho; đơn bán ngoài Shopee.</summary>
public sealed class StockSharedLedgerTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("qlhh-shared").FullName;
    private static readonly DateTime Now = new(2026, 12, 27, 10, 0, 0);
    private const string Nau = "sku:ALFA_Nau_M", Den = "sku:BETA_Den_M";
    private readonly StockStore _store;

    public StockSharedLedgerTests()
    {
        _store = new StockStore(Path.Combine(_folder, "stock.db")) { Who = "Máy kho" };
        _store.SaveSkus([new("ALFA", "ALFA_Nau_M", "Nâu", "M", "Áo Demo/ ALFA"), new("BETA", "BETA_Den_M", "Đen", "M", "Áo Demo/ BETA")], Now.AddDays(-5));
    }

    public void Dispose() { Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); Directory.Delete(_folder, true); }

    /// <summary>Cloud giả: giữ phiếu theo id như bản thật.</summary>
    private sealed class FakeCloud : HttpMessageHandler
    {
        public readonly List<JsonObject> Docs = [];
        public readonly JsonArray Shelves = [];
        public bool Old;   // cloud bản cũ, chưa biết postDoc
        public int Posts;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var path = request.RequestUri!.AbsolutePath;
            string json = "{}";
            if (path.EndsWith("/decisions"))
            {
                var since = int.Parse(System.Web.HttpUtility.ParseQueryString(request.RequestUri.Query)["docs"] ?? "0");
                var o = new JsonObject { ["returns"] = new JsonArray(), ["aliases"] = new JsonArray(), ["shelves"] = Shelves.DeepClone() };
                if (!Old) o["docs"] = new JsonArray(Docs.Where(d => d["seq"]!.GetValue<int>() > since).Select(d => d.DeepClone()).ToArray());
                json = o.ToJsonString();
            }
            else if (path.EndsWith("/ops"))
            {
                Posts++;
                var op = JsonNode.Parse(await request.Content!.ReadAsStringAsync(ct))!["ops"]![0]!.AsObject();
                if (Old) json = """{"results":[{"ok":false,"message":"Không biết thao tác này."}]}""";
                else
                {
                    if (Docs.All(d => d["id"]!.GetValue<string>() != op["docId"]!.GetValue<string>()))
                    {
                        var d = op.DeepClone().AsObject();
                        d["id"] = op["docId"]!.GetValue<string>(); d["seq"] = Docs.Count + 1;
                        Docs.Add(d);
                    }
                    json = """{"results":[{"ok":true}]}""";
                }
            }
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
        }
        public void Phone(string id, string kind, int good, string place, string who = "iPhone A", long at = 1798340000000) => Docs.Add(JsonNode.Parse(
            $$"""{"seq":{{Docs.Count + 1}},"id":"{{id}}","kind":"{{kind}}","at":{{at}},"note":"","who":"{{who}}","extra":{},"moves":[{"sub":"ALFA_Nau_M","good":{{good}},"damaged":0,"place":"{{place}}","ref":""}]}""")!.AsObject());
    }

    private static Task<int> Sync(StockStore s, FakeCloud cloud) =>
        StockCloudSync.RunAsync(s, new CloudApi(new HttpClient(cloud, false), "https://x.example", "token"), true, new Dictionary<string, Order>(), Now);

    private static StockCell Cell(StockStore s, string id) => s.Load([], Now).Cells.Single(c => c.Variant.Id == id);

    [Fact]
    public async Task Work_on_either_side_ends_in_the_same_numbers_and_is_counted_once()
    {
        var cloud = new FakeCloud();
        _store.ReceiveBags([new NewBag("a-03", [new BagLine(Nau, 10)])], false, "xưởng giao", Now);
        var shelve = _store.MoveToShelf(1, Nau, 4, Now);
        cloud.Phone("iphone:1", "in", 3, "K");
        Assert.True(await Sync(_store, cloud) > 0);
        await Sync(_store, cloud);
        var posts = cloud.Posts;
        await Sync(_store, cloud);
        Assert.Equal(posts, cloud.Posts);   // không gửi lại phiếu đã gửi
        Assert.Equal((13, 7, 6), (Cell(_store, Nau).OnHand, Cell(_store, Nau).Shelf, Cell(_store, Nau).Bagged));
        Assert.Contains(_store.Docs(), d => d.Who == "iPhone A" && d.Kind == StockMoveKind.In);
        Assert.Contains(_store.Docs(), d => d.Who == "Máy kho" && d.Kind == StockMoveKind.Shelve);

        // máy tính thứ hai dựng lại đúng sổ đó từ cloud
        var other = new StockStore(Path.Combine(_folder, "other.db"));
        other.SaveSkus([new("ALFA", "ALFA_Nau_M", "Nâu", "M", "Áo Demo/ ALFA"), new("BETA", "BETA_Den_M", "Đen", "M", "Áo Demo/ BETA")], Now.AddDays(-5));
        await Sync(other, cloud);
        Assert.Equal((13, 7, 6), (Cell(other, Nau).OnHand, Cell(other, Nau).Shelf, Cell(other, Nau).Bagged));
        Assert.Equal((1, "A-03"), other.Load([], Now).Bags.Select(b => (b.No, b.Location)).Single());

        // hoàn tác và đổi vị trí bao cũng truyền sang
        Assert.True(_store.Undo(shelve, Now));
        _store.SetBagLocation(1, "C-9", Now);
        await Sync(_store, cloud);
        await Sync(other, cloud);
        Assert.Equal((13, 3, 10), (Cell(other, Nau).OnHand, Cell(other, Nau).Shelf, Cell(other, Nau).Bagged));
        Assert.Equal("C-9", other.Load([], Now).Bags.Single().Location);
        Assert.False(other.Undo(shelve, Now));   // đã hoàn tác ở máy kia thì không hoàn tác lần nữa
    }

    [Fact]
    public async Task A_deleted_shelf_does_not_come_back_from_the_cloud()
    {
        var cloud = new FakeCloud();
        Assert.Equal("K-01", _store.AddShelf(Nau));
        cloud.Shelves.Add(JsonNode.Parse("""{"code":"K-01","sub":"ALFA_Nau_M"}"""));
        _store.RemoveShelf(Nau, Now);
        await Sync(_store, cloud);
        Assert.Empty(_store.Load([], Now).Shelves);
        Assert.Contains("K-01", cloud.Docs.Single(d => d["kind"]!.GetValue<string>() == "unshelve")["extra"]!.ToJsonString());
    }

    [Fact]
    public async Task An_old_cloud_keeps_the_work_waiting_instead_of_losing_it()
    {
        var cloud = new FakeCloud { Old = true };
        _store.ReceiveBags([new NewBag("A", [new BagLine(Nau, 2)])], false, "", Now);
        _store.CountShelf(Den, 5, Now);
        await Sync(_store, cloud);
        Assert.Equal(1, cloud.Posts);   // biết cloud chưa hỗ trợ thì dừng, không gọi từng phiếu một
        cloud.Old = false;
        await Sync(_store, cloud);
        Assert.Equal(2, cloud.Docs.Count);
    }

    [Fact]
    public void Counting_progress_knows_every_counted_shelf_even_when_nothing_was_wrong()
    {
        _store.CountShelf(Nau, 5, Now.AddDays(-2));
        _store.AddShelf(Den);
        var doc = _store.CountShelf(Nau, 5, Now)!;   // đếm đúng bằng sổ vẫn ghi là đã đếm
        Assert.Equal(Now, _store.Load([], Now).Counted[Nau]);
        Assert.False(_store.Load([], Now).Counted.ContainsKey(Den));
        Assert.True(_store.Undo(doc, Now));
        Assert.Equal(Now.AddDays(-2), _store.Load([], Now).Counted[Nau]);
    }

    [Fact]
    public void Shelves_to_count_today_never_counted_first_then_best_sellers_then_oldest()
    {
        var at = new Dictionary<string, DateTime> { ["cu"] = Now.AddDays(-60), ["cuhon"] = Now.AddDays(-90), ["moi"] = Now.AddDays(-3), ["chay"] = Now.AddDays(-40) };
        var sold = new Dictionary<string, int> { ["chay"] = 50, ["chua2"] = 9 };
        Assert.Equal(["chua2", "chua1", "chay", "cuhon", "cu"], StockRules.ToCount(["cu", "moi", "chua1", "cuhon", "chay", "chua2"], at, sold, Now, 10));
        Assert.Equal(["chua2", "chua1"], StockRules.ToCount(["cu", "moi", "chua1", "chay", "chua2"], at, sold, Now, 2));
    }

    [Fact]
    public void Taking_goods_out_without_an_order_is_recorded_and_can_be_undone()
    {
        _store.CountShelf(Nau, 5, Now);
        var doc = _store.Post(StockMoveKind.Out, [new StockLine(Nau, 2, 5)], "tặng khách", Now);
        Assert.Equal((3, 3, 0), (Cell(_store, Nau).OnHand, Cell(_store, Nau).Shelf, Cell(_store, Nau).Damaged));
        Assert.Throws<InvalidOperationException>(() => _store.Post(StockMoveKind.Out, [new StockLine(Nau, 9, 3)], "", Now));
        Assert.True(_store.Undo(doc, Now));
        Assert.Equal(5, Cell(_store, Nau).OnHand);
    }

    private static Dictionary<string, string> Row(string id, string status, string product, string variation, string qty, string sku = "", string created = "26/12/2026 09:00:00") => new()
    {
        ["Order ID"] = id, ["Order Status"] = status, ["Product Name"] = product, ["Variation"] = variation, ["Quantity"] = qty, ["Seller SKU"] = sku, ["Created Time"] = created,
    };

    [Fact]
    public void Tiktok_sales_file_deducts_each_shipped_order_once()
    {
        _store.CountShelf(Nau, 10, Now); _store.CountShelf(Den, 10, Now);
        List<Dictionary<string, string>> rows =
        [
            Row("Platform unique order ID.", "", "", "", "SKU sold quantity."),               // dòng giải thích của TikTok
            Row("T1", "Đã vận chuyển", "Áo Demo/ ALFA", "Nâu, M", "2"),
            Row("T2", "Shipped", "tên lạ", "x", "1", "beta_den_m"),                            // có Seller SKU đúng mã phụ
            Row("T3", "To ship", "Áo Demo/ ALFA", "Nâu, M", "1"),                              // chưa gửi
            Row("T4", "Canceled", "Áo Demo/ ALFA", "Nâu, M", "1"),
            Row("T5", "Completed", "Áo Demo/ ALFA", "Nâu, M", "1", created: "01/12/2026 09:00:00"),   // trước khi mở sổ
            Row("T6", "Completed", "Mẫu Không Có", "Tím, M", "1"),                             // chưa nhận ra mã
        ];
        var (variants, lines, _) = StockRules.ReadOtherSales(rows, ["ALFA_Nau_M", "BETA_Den_M"]);
        var r = _store.ImportSales(variants, lines, Now);
        Assert.Equal(4, r.SoldUnits);
        Assert.Equal(0, _store.ImportSales(variants, lines, Now).SoldUnits);                   // nạp lại không trừ lần hai
        Assert.Equal((8, 9), (Cell(_store, Nau).OnHand, Cell(_store, Den).OnHand));
        Assert.Equal(1, Cell(_store, Nau).ToPick);
        var strange = Assert.Single(_store.Load([], Now).Unknown);                              // hiện ở tab "Chưa nhận ra mã" để gắn tay
        _store.SetVariantSku(strange.VariantId, "BETA_Den_M");
        Assert.Equal(8, Cell(_store, Den).OnHand);                                             // gắn xong tự trừ vào đúng mã
        rows[3]["Order Status"] = "Đã giao";
        (variants, lines, _) = StockRules.ReadOtherSales(rows, ["ALFA_Nau_M", "BETA_Den_M"]);
        Assert.Equal(1, _store.ImportSales(variants, lines, Now).SoldUnits);
    }

    [Fact]
    public void Unknown_order_status_is_reported_and_not_deducted()
    {
        _store.CountShelf(Nau, 10, Now);
        var (variants, lines, _) = StockRules.ReadOtherSales([Row("T9", "Trạng thái lạ", "Áo Demo/ ALFA", "Nâu, M", "2")], ["ALFA_Nau_M"]);
        Assert.Equal(["Trạng thái lạ"], _store.ImportSales(variants, lines, Now).UnknownStatuses);
        Assert.Equal(10, Cell(_store, Nau).OnHand);
    }
}
