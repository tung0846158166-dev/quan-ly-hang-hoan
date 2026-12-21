using System.IO;
using QuanLyHangHoan.Core.Models;
using QuanLyHangHoan.Core.Stock;
using QuanLyHangHoan.Data;

namespace QuanLyHangHoan.App.Services;

/// <summary>Sổ kho cho --demo: tệp tạm mới mỗi lần mở, toàn hàng và đơn bịa, chạy qua đúng phần tính toán thật.</summary>
public static class DemoStock
{
    public static StockStore Create(DateTime now)
    {
        // chạy thử trên một sổ kho chuẩn bị sẵn (vẫn là --demo, không đụng dữ liệu thật của app)
        if (Environment.GetEnvironmentVariable("QLHH_DEMO_STOCK") is { Length: > 0 } prepared) return new StockStore(prepared);

        var folder = Path.Combine(Path.GetTempPath(), "qlhh-demo-kho");
        Directory.CreateDirectory(folder);
        foreach (var old in Directory.GetFiles(folder, "demo-*.db"))
            try { File.Delete(old); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        var store = new StockStore(Path.Combine(folder, $"demo-{Guid.NewGuid():N}.db"));

        (string Name, string[] Colors, string[] Sizes, bool Premium, int Stock, int Daily)[] models =
        [
            ("Áo Polo Len Demo/ MAPLE Nam Nữ", ["Nâu", "Xanh Than", "Đen", "Kem"], ["M", "L", "XL"], true, 46, 5),
            ("Áo Cardigan Len Demo/ WILLOW", ["Xám", "Đỏ", "Xanh"], ["M", "L"], true, 30, 4),
            ("Áo Sweater Dệt Demo/ CEDAR", ["Nâu", "Hồng"], ["M", "L", "XL"], false, 64, 2),
            ("Áo Thun Cotton Demo/ BIRCH", ["Đen", "Trắng", "Vàng"], ["S", "M", "L", "XL"], true, 120, 3),
            ("Áo Polo Khóa Zip Demo/ ASPEN", ["Xanh Than Kem", "Nâu Kem"], ["M", "L"], true, 18, 3),
            ("Áo Khoác Gió Demo/ ROWAN", ["Xám", "Đen"], ["L", "XL"], false, 44, 0),
            ("Tất Cotton Demo Combo", ["Trắng", "Xám"], ["Combo 3 đôi", "Combo 5 đôi"], false, 35, 1),
            ("Áo Babytee Demo/ HAZEL", ["Kem", "Xám"], ["S", "M"], false, 0, 0),
        ];
        var rnd = new Random(19);
        var variants = new List<StockVariant>();
        var sales = new List<SaleLine>();
        var order = 0;
        for (var i = 0; i < models.Length; i++)
        {
            var m = models[i];
            var mine = (from c in m.Colors from s in m.Sizes from p in m.Premium ? new[] { false, true } : [false] select (c, s, p))
                .Select((x, k) => new StockVariant($"{i + 1}:{k + 1}", $"{i + 1}", m.Name, x.c, x.s, x.p,
                    m.Stock == 0 ? 0 : Math.Max(0, (int)(m.Stock * (0.1 + 1.5 * rnd.NextDouble())) - (rnd.Next(6) == 0 ? 999 : 0)), 259000, "Đang bán")).ToList();
            variants.AddRange(mine);
            for (var d = 0; d < 30; d++)
                for (var n = 0; n < m.Daily; n++)
                    sales.Add(new SaleLine($"DEMO{++order:00000}", mine[rnd.Next(mine.Count)].Id, 1, d == 0 ? "Chờ lấy hàng" : "Hoàn thành", now.AddDays(-d).AddMinutes(-rnd.Next(600))));
        }
        store.Import(variants, sales, now.AddDays(-3));
        // hôm nay: đơn hôm qua đã giao cho vận chuyển, một phiếu nhập và một phiếu báo hỏng
        store.Import(variants.Select(v => v.Id is "1:1" or "2:3" ? v with { ShopeeQty = v.ShopeeQty + 4 } : v).ToList(),
            sales.Select(s => s.Status == "Chờ lấy hàng" && s.OrderId[^1] is '1' or '4' or '7' ? s with { Status = "Đang giao" } : s).ToList(), now.AddHours(-2));
        store.Post(StockMoveKind.In, [new("3:1", 20, 0), new("3:2", 25, 0)], "Xưởng may demo", now.AddHours(-1));
        store.Post(StockMoveKind.Damaged, [new("4:1", 2, 0)], "Rách chỉ", now.AddMinutes(-30));
        // bao trong kho và kệ: vài kệ đủ hàng, vài kệ sắp hết
        store.ReceiveBags(
        [
            new NewBag("A3", [new("1:1", 30), new("1:3", 25), new("2:1", 20)]),
            new NewBag("A3", [new("1:1", 40)]),
            new NewBag("B1", [new("2:1", 15), new("2:3", 30), new("4:3", 45)]),
        ], false, "Xưởng may demo", now.AddDays(-2));
        store.MoveToShelf(1, "1:1", 26, now.AddDays(-1));
        store.MoveToShelf(1, "1:3", 3, now.AddDays(-1));
        store.MoveToShelf(3, "4:3", 30, now.AddDays(-1));
        store.AddShelf("2:1");
        store.AddShelf("3:3");
        return store;
    }

    /// <summary>Ba kiện hoàn bịa đã nhận hôm nay, khớp với hàng trong sổ kho mẫu, để thử màn "chờ xác nhận".</summary>
    public static IReadOnlyList<Order> Returns(DateTime now)
    {
        Order One(int n, string product, string color, string size) => new()
        {
            Id = "demo-kho-" + n, OrderId = "DEMOHOAN0" + n, ReturnTrack = "SPXDEMO900" + n, Status = ReceiveStatus.Received,
            RecvDate = now.AddMinutes(-n * 7).ToString("dd/MM/yyyy HH:mm"),
            Items = [new OrderItem { Product = product, Color = color, Size = size, Qty = 1 }],
        };
        return
        [
            One(1, "Áo Cardigan Len Demo/ WILLOW", "Xám", "M"),
            One(2, "Áo Polo Len Demo/ MAPLE Nam Nữ", "Đen", "L"),
            One(3, "Áo Sweater Dệt Demo/ CEDAR", "Hồng", "M"),
        ];
    }
}
