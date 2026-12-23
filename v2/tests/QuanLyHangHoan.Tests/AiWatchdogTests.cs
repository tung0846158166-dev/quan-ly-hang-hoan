using QuanLyHangHoan.Core.Models;
using QuanLyHangHoan.Core.Stock;
using QuanLyHangHoan.Data;
using QuanLyHangHoan.Data.Ai;

namespace QuanLyHangHoan.Tests;

/// <summary>AI tự rà dữ liệu và báo bất thường (không cần hỏi, không tốn lượt gọi mô hình). Dữ liệu GIẢ.</summary>
public sealed class AiWatchdogTests
{
    private static StoredOrder S(string id, string track, string status = "Chưa trả", string recv = "", string orderId = "", bool deleted = false, bool archived = false) =>
        new(new Order { Id = id, OrderId = orderId.Length > 0 ? orderId : "O" + id, Track = track, Status = status, RecvDate = recv, Items = new() { new OrderItem { Product = "Áo", Qty = 1 } } }, archived, "", deleted, "", "");

    private static StockCell Cell(string id, int onHand, int sold30, int toPick = 0) =>
        new(new StockVariant(id, "i" + id, "Áo FAKE", "Đen", id, false, 0, 1, "NORMAL"), onHand, 0, 0, 0, sold30) { ToPick = toPick, Sku = "SKU-" + id };

    private static StockSnapshot Snap(params StockCell[] c) => new(c, [], null, null);

    [Fact]
    public void Reports_stock_shortage_for_picking_and_sold_out_items()
    {
        var f = AiWatchdog.Scan(Array.Empty<StoredOrder>(), Snap(Cell("a", 0, 20), Cell("b", 2, 30, toPick: 5), Cell("c", 50, 3)));
        var short_ = Assert.Single(f, x => x.Key == "stock-short");
        Assert.Equal(AiWatchdog.Severity.Red, short_.Severity);
        Assert.Contains("SKU-b", short_.Detail);
        Assert.Contains("1", short_.Title);
        var gone = Assert.Single(f, x => x.Key == "stock-out");
        Assert.Contains("SKU-a", gone.Detail);
        Assert.DoesNotContain(f, x => x.Detail.Contains("SKU-c"));
    }

    [Fact]
    public void Reports_duplicate_tracking_codes_but_not_a_b_c_parcels_or_deleted_rows()
    {
        var orders = new[]
        {
            S("1", "VN111"), S("2", "VN111", orderId: "OTHER"),            // trùng thật: 2 mã đơn khác nhau, cùng mã vận đơn
            S("3", "VN222", orderId: "SAME"), S("4", "VN333", orderId: "SAME"), // A/B: cùng mã đơn, mã vận đơn riêng -> không trùng
            S("5", "VN444"), S("6", "VN444", orderId: "X6", deleted: true),     // một dòng đã xóa -> bỏ
        };
        var f = AiWatchdog.Scan(orders, null);
        var dup = Assert.Single(f, x => x.Key == "dup-track");
        Assert.Contains("VN111", dup.Detail);
        Assert.DoesNotContain("VN222", dup.Detail);
        Assert.DoesNotContain("VN444", dup.Detail);
    }

    [Fact]
    public void Reports_received_orders_missing_the_receive_date_and_stays_quiet_when_clean()
    {
        var f = AiWatchdog.Scan(new[] { S("1", "VN1", status: "Hàng đã trả", recv: "") }, null);
        Assert.Single(f, x => x.Key == "no-recv-date");
        var clean = AiWatchdog.Scan(new[] { S("1", "VN1", status: "Hàng đã trả", recv: "20/12/2026 10:00:00"), S("2", "VN2") }, Snap(Cell("c", 50, 3)));
        Assert.Empty(clean);
    }
}
