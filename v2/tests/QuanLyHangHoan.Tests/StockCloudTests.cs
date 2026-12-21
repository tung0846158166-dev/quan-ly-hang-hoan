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

public sealed class StockCloudTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("qlhh-cloudstock").FullName;
    private static readonly DateTime Now = new(2026, 12, 21, 10, 0, 0);
    public void Dispose() { Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); Directory.Delete(_folder, true); }

    private sealed class FakeCloud : HttpMessageHandler
    {
        public List<(string Method, string Path, JsonNode? Body)> Calls = [];
        public string Decisions = """{"returns":[],"aliases":[],"shelves":[]}""";
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var path = request.RequestUri!.AbsolutePath;
            Calls.Add((request.Method.Method, path, request.Content is null ? null : JsonNode.Parse(await request.Content.ReadAsStringAsync(ct))));
            var json = path.EndsWith("/decisions") ? Decisions : path.EndsWith("/ops") ? """{"results":[{"ok":true}]}""" : "{}";
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
        }
    }

    [Fact]
    public async Task Returns_done_on_the_phone_are_counted_once_and_an_undo_on_the_pc_travels_up()
    {
        var store = new StockStore(Path.Combine(_folder, "stock.db"));
        store.SaveSkus([new SkuCode("ALFA", "ALFA_Nau_M", "Nâu", "M", "Áo Demo/ ALFA")], Now);
        var cloud = new FakeCloud
        {
            Decisions = """{"returns":[{"parcelId":"P9","sub":"ALFA_Nau_M","qty":2,"outcome":"clean","at":100}],"aliases":[],"shelves":[{"code":"K-07","sub":"ALFA_Nau_M"}]}""",
        };
        var api = new CloudApi(new HttpClient(cloud), "https://x.example", "token");
        var orders = new Dictionary<string, Order> { ["P9"] = new() { Id = "P9", OrderId = "DEMO-9" } };

        Assert.True(await StockCloudSync.RunAsync(store, api, owner: true, orders, Now) > 0);
        Assert.Equal(0, await StockCloudSync.RunAsync(store, api, owner: true, orders, Now));   // lấy lại cùng dữ liệu không cộng thêm

        var shelf = Assert.Single(store.Load([], Now).Shelves);
        Assert.Equal(("K-07", 2), (shelf.Code, shelf.Qty));
        Assert.DoesNotContain(cloud.Calls, x => x.Path.EndsWith("/ops"));                          // việc của điện thoại không gửi ngược
        var catalog = Assert.Single(cloud.Calls, x => x.Method == "PUT").Body!;                   // bảng mã chỉ gửi khi đổi
        Assert.Equal("K-07", catalog["shelves"]![0]!["code"]!.GetValue<string>());

        store.Undo(store.Docs(10).First(d => d.Kind == StockMoveKind.Return).Id, Now);            // hoàn tác ở máy tính
        cloud.Calls.Clear();
        cloud.Decisions = """{"returns":[],"aliases":[],"shelves":[]}""";
        await StockCloudSync.RunAsync(store, api, owner: true, orders, Now);
        var op = Assert.Single(cloud.Calls, x => x.Path.EndsWith("/ops")).Body!["ops"]![0]!;
        Assert.Equal(("returnUndo", "P9", "ALFA_Nau_M"), (op["type"]!.GetValue<string>(), op["parcelId"]!.GetValue<string>(), op["sub"]!.GetValue<string>()));
        Assert.Empty(store.CloudPending());
    }
}
