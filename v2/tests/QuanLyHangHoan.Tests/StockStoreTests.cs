using System.IO;
using System.Text;
using QuanLyHangHoan.Core.Models;
using QuanLyHangHoan.Core.Stock;
using QuanLyHangHoan.Data;
using QuanLyHangHoan.Data.Import;

namespace QuanLyHangHoan.Tests;

/// <summary>Sổ kho: dữ liệu bịa, không dùng đơn thật.</summary>
public sealed class StockStoreTests : IDisposable
{
    private static readonly DateTime Day0 = new(2026, 12, 10, 9, 0, 0);
    private readonly string _path = Path.Combine(Path.GetTempPath(), "qlhh-stock-" + Guid.NewGuid().ToString("N") + ".db");
    private readonly StockStore _store;
    public StockStoreTests() => _store = new StockStore(_path);
    public void Dispose() { try { File.Delete(_path); } catch (IOException) { } }

    private static StockVariant V(string model, string size, int shopee, bool premium = false) =>
        new("1:" + model, "1", "Áo thử/ ALPHA", "Đen", size, premium, shopee, 100000, "Đang bán");
    private static SaleLine S(string order, string model, int qty, string status, DateTime? at = null) => new(order, "1:" + model, qty, status, at ?? Day0.AddHours(-1));
    private StockCell Cell(string id, params Order[] orders) => _store.Load(orders, Day0.AddDays(5)).Cells.Single(c => c.Variant.Id == id);

    private static Order Returned(string orderId, string color, string size, int qty = 1, DateTime? at = null) => new()
    {
        OrderId = orderId, Status = ReceiveStatus.Received, RecvDate = (at ?? Day0.AddDays(1)).ToString("dd/MM/yyyy HH:mm"),
        Items = [new OrderItem { Product = "Áo thử/ ALPHA", Color = color, Size = size, Qty = qty }],
    };

    [Fact]
    public void Opening_is_shopee_stock_plus_unshipped_orders()
    {
        var r = _store.Import([V("a", "M", 10)], [S("O1", "a", 2, "Chờ lấy hàng"), S("O2", "a", 5, "Đang giao"), S("O3", "a", 1, "Đã huỷ")], Day0);
        Assert.True(r.First);
        var c = Cell("1:a");
        Assert.Equal((12, 2, 10, 0), (c.OnHand, c.Pending, c.Available, c.ShopeeDiff));
    }

    [Fact]
    public void Order_leaving_is_deducted_once_even_if_imported_again()
    {
        _store.Import([V("a", "M", 10)], [S("O1", "a", 2, "Chờ lấy hàng")], Day0);
        Assert.Equal(2, _store.Import([V("a", "M", 10)], [S("O1", "a", 2, "Đang giao")], Day0.AddHours(1)).SoldUnits);
        Assert.Equal(0, _store.Import([V("a", "M", 10)], [S("O1", "a", 2, "Hoàn thành")], Day0.AddHours(2)).SoldUnits);
        Assert.Equal((10, 0), (Cell("1:a").OnHand, Cell("1:a").Pending));
    }

    [Fact]
    public void Old_order_first_seen_already_shipped_is_not_deducted_but_new_one_is()
    {
        _store.Import([V("a", "M", 10)], [], Day0);
        var r = _store.Import([V("a", "M", 7)], [S("OLD", "a", 4, "Hoàn thành", Day0.AddDays(-9)), S("NEW", "a", 3, "Đang giao", Day0.AddHours(2))], Day0.AddDays(1));
        Assert.Equal(3, r.SoldUnits);
        Assert.Equal((7, 0), (Cell("1:a").OnHand, Cell("1:a").ShopeeDiff));
    }

    [Fact]
    public void Cancelled_before_shipping_keeps_goods()
    {
        _store.Import([V("a", "M", 10)], [S("O1", "a", 2, "Chờ lấy hàng")], Day0);
        _store.Import([V("a", "M", 12)], [S("O1", "a", 2, "Đã huỷ")], Day0.AddHours(1));
        Assert.Equal((12, 0, 0), (Cell("1:a").OnHand, Cell("1:a").Pending, Cell("1:a").ShopeeDiff));
    }

    [Fact]
    public void New_variant_later_gets_its_own_opening_and_unknown_status_is_reported()
    {
        _store.Import([V("a", "M", 10)], [], Day0);
        var r = _store.Import([V("a", "M", 10), V("b", "L", 6)], [S("O9", "b", 1, "Trạng thái lạ")], Day0.AddDays(1));
        Assert.Equal(1, r.NewVariants);
        Assert.Equal(new[] { "Trạng thái lạ" }, r.UnknownStatuses);
        Assert.Equal(6, Cell("1:b").OnHand);
    }

    [Fact]
    public void Receipt_count_damage_and_undo()
    {
        _store.Import([V("a", "M", 10)], [], Day0);
        _store.Post(StockMoveKind.In, [new("1:a", 30, 10)], "", Day0);
        _store.Post(StockMoveKind.Damaged, [new("1:a", 3, 40)], "", Day0);
        Assert.Equal((37, 3), (Cell("1:a").OnHand, Cell("1:a").Damaged));
        var doc = _store.Post(StockMoveKind.Count, [new("1:a", 0, 37)], "", Day0);
        Assert.Equal(0, Cell("1:a").OnHand);
        Assert.True(_store.Undo(doc, Day0));
        Assert.False(_store.Undo(doc, Day0));
        Assert.Equal((37, 3), (Cell("1:a").OnHand, Cell("1:a").Damaged));
        Assert.False(_store.Docs().Single(d => d.Id == doc).CanUndo);
    }

    [Fact]
    public void Automatic_documents_cannot_be_undone_and_bad_input_changes_nothing()
    {
        _store.Import([V("a", "M", 10)], [], Day0);
        var opening = _store.Docs().Single();
        Assert.False(opening.CanUndo);
        Assert.False(_store.Undo(opening.Id, Day0));
        Assert.Throws<InvalidOperationException>(() => _store.Post(StockMoveKind.In, [new("1:a", 0, 10)], "", Day0));
        Assert.Throws<InvalidOperationException>(() => _store.Import([], [], Day0));
        Assert.Single(_store.Docs());
        Assert.Equal(10, Cell("1:a").OnHand);
    }

    [Fact]
    public void Received_returns_go_back_to_stock_only_after_the_baseline()
    {
        _store.Import([V("a", "M", 10), V("p", "M", 5, premium: true)], [], Day0);
        Order[] orders = [Returned("R1", "Đen", "M", 2), Returned("R0", "Đen", "M", 9, Day0.AddDays(-1)), Returned("R2", "Đen", "M - Premium Cao Cấp")];
        Assert.Equal(10, Cell("1:a", orders).OnHand);   // chưa xác nhận thì chưa cộng
        Confirm(orders);
        Assert.Equal((12, 6), (Cell("1:a", orders).OnHand, Cell("1:p", orders).OnHand));
    }

    [Fact]
    public void Return_uses_the_sold_variant_of_its_order_and_ambiguity_is_not_guessed()
    {
        var two = new[] { V("a", "M", 10), new StockVariant("2:a", "2", "Áo thử/ ALPHA", "Đen", "M", false, 4, 0, "Đang bán") };
        _store.Import(two, [S("R1", "a", 1, "Hoàn thành")], Day0);
        Assert.Equal("1:a", _store.Load([Returned("R1", "Đen", "M")], Day0).ReturnQueue.Single().VariantId);
        Assert.Contains("2 mẫu", _store.Load([Returned("LA", "Đen", "M")], Day0).Unmatched.Single().Reason);
        Assert.Single(_store.Load([Returned("LA", "Tím", "M")], Day0).Unmatched);
    }

    private void Confirm(params Order[] orders)
    {
        foreach (var r in _store.Load(orders, Day0).ReturnQueue) _store.DecideReturn(r, ReturnOutcome.Clean, Day0.AddDays(2));
    }

    private int Receive(string location, int qty, bool existing = false) => _store.ReceiveBags([new NewBag(location, [new("1:a", qty)])], existing, "", Day0).Single();

    private (int OnHand, int Shelf, int Bagged, int Loose) Where() { var c = Cell("1:a"); return (c.OnHand, c.Shelf, c.Bagged, c.Loose); }

    [Fact]
    public void Bags_are_numbered_and_existing_goods_are_not_counted_twice()
    {
        _store.Import([V("a", "M", 10)], [], Day0);
        Assert.Equal(1, Receive("a3", 20));
        Assert.Equal((30, 0, 20, 10), Where());
        Assert.Equal(2, Receive("B1", 8, existing: true));
        Assert.Equal((30, 0, 28, 2), Where());
        Assert.Equal(3, Receive("B1", 5, existing: true));   // chỉ còn 2 cái chưa xếp, 3 cái còn lại là hàng thêm
        Assert.Equal((33, 0, 33, 0), Where());
        _store.SetBagLocation(1, "c2");
        Assert.Equal("C2", _store.Load([], Day0).Bags[0].Location);
        Assert.Throws<InvalidOperationException>(() => Receive("", 1));
        Assert.Throws<InvalidOperationException>(() => _store.ReceiveBags([new NewBag("A", [new("9:z", 1)])], false, "", Day0));
        Assert.Equal(3, _store.Load([], Day0).Bags.Count);
    }

    [Fact]
    public void Bag_to_shelf_keeps_the_total_and_cannot_take_more_than_the_bag_has()
    {
        _store.Import([V("a", "M", 0)], [], Day0);
        var bag = Receive("A1", 20);
        Assert.Throws<InvalidOperationException>(() => _store.MoveToShelf(bag, "1:a", 21, Day0));
        var doc = _store.MoveToShelf(bag, "1:a", 15, Day0);
        Assert.Equal((20, 15, 5, 0), Where());
        Assert.Equal(("K-01", 15), (_store.Load([], Day0).Shelves.Single().Code, _store.Load([], Day0).Shelves.Single().Qty));
        Assert.Equal("K-01", _store.AddShelf("1:a"));
        Assert.True(_store.Undo(doc, Day0));
        Assert.Equal((20, 0, 20, 0), Where());
    }

    [Fact]
    public void Sales_take_from_shelf_then_loose_then_oldest_bag()
    {
        _store.Import([V("a", "M", 3)], [], Day0);
        var first = Receive("A1", 10);
        Receive("A2", 10);
        _store.MoveToShelf(first, "1:a", 4, Day0);
        _store.Import([V("a", "M", 3)], [S("N1", "a", 9, "Đang giao", Day0.AddHours(1))], Day0.AddHours(2));
        Assert.Equal((14, 0, 14, 0), Where());           // kệ 4, chưa xếp 3, bao 1 mất 2
        Assert.Equal(new[] { 4, 10 }, _store.Load([], Day0).Bags.Select(b => b.Units));
    }

    [Fact]
    public void Receipt_that_was_already_used_cannot_be_undone()
    {
        _store.Import([V("a", "M", 0)], [], Day0);
        var bag = Receive("A1", 10);
        var receipt = _store.Docs().Single(d => d.Kind == StockMoveKind.In).Id;
        _store.MoveToShelf(bag, "1:a", 6, Day0);
        Assert.Throws<InvalidOperationException>(() => _store.Undo(receipt, Day0));
        Assert.Equal((10, 6, 4, 0), Where());
        Assert.True(_store.Docs().Single(d => d.Id == receipt).CanUndo);   // hoàn tác hỏng thì không đổi gì
    }

    [Fact]
    public void Shelf_count_uses_loose_goods_first()
    {
        _store.Import([V("a", "M", 10)], [], Day0);
        _store.CountShelf("1:a", 7, Day0);
        Assert.Equal((10, 7, 0, 3), Where());
        _store.CountShelf("1:a", 5, Day0);
        Assert.Equal((8, 5, 0, 3), Where());
        _store.CountShelf("1:a", 12, Day0);
        Assert.Equal((12, 12, 0, 0), Where());
        Assert.NotNull(_store.CountShelf("1:a", 12, Day0));   // 27/12/2026: đếm đúng vẫn ghi phiếu chênh 0 để biết đã đếm
        Assert.Equal((12, 12, 0, 0), Where());
    }

    [Fact]
    public void Count_and_damage_never_leave_places_bigger_than_the_total()
    {
        _store.Import([V("a", "M", 2)], [], Day0);
        _store.MoveToShelf(Receive("A1", 10), "1:a", 5, Day0);
        _store.Post(StockMoveKind.Damaged, [new("1:a", 9, 12)], "", Day0);
        Assert.Equal((3, 0, 3, 0), Where());
        _store.Post(StockMoveKind.Count, [new("1:a", 1, 3)], "", Day0);
        Assert.Equal((1, 0, 1, 0), Where());
    }

    [Fact]
    public void A_parcel_already_booked_under_another_code_is_not_asked_again()
    {
        static Order R1(string size, int qty = 1) { var o = Returned("R1", "Đen", size, qty); o.Id = "p1"; return o; }
        _store.Import([V("a", "M", 0), V("b", "L", 0)], [], Day0);
        var doc = _store.DecideReturn(Assert.Single(_store.Load([R1("M")], Day0).ReturnQueue), ReturnOutcome.Clean, Day0)!;
        Assert.Empty(_store.Load([R1("L")], Day0).ReturnQueue);   // giờ nhận ra mã khác: đã đếm đủ 1 cái, không cộng lần hai
        Assert.Equal(2, Assert.Single(_store.Load([R1("L", 2)], Day0).ReturnQueue).Qty);   // còn cái chưa đếm thì vẫn hỏi
        Assert.True(_store.Undo(doc, Day0));
        Assert.Single(_store.Load([R1("L")], Day0).ReturnQueue);
    }

    [Fact]
    public void Returns_have_three_outcomes_and_each_is_recorded_once()
    {
        _store.Import([V("a", "M", 0)], [], Day0);
        Order[] orders = [Returned("R1", "Đen", "M"), Returned("R2", "Đen", "M", 2), Returned("R3", "Đen", "M", 3)];
        var q = _store.Load(orders, Day0).ReturnQueue.OrderBy(x => x.Qty).ToList();
        Assert.Equal(3, q.Count);
        var clean = _store.DecideReturn(q[0], ReturnOutcome.Clean, Day0)!;
        Assert.Null(_store.DecideReturn(q[0], ReturnOutcome.Clean, Day0));
        _store.DecideReturn(q[1], ReturnOutcome.Dirty, Day0);
        _store.DecideReturn(q[2], ReturnOutcome.Claim, Day0);
        var snap = _store.Load(orders, Day0);
        Assert.Empty(snap.ReturnQueue);
        Assert.Equal(new[] { ReturnOutcome.Dirty, ReturnOutcome.Claim }, snap.Held.OrderBy(h => h.Qty).Select(h => h.Outcome));
        Assert.Equal((1, 1, 2), (snap.Cells.Single().OnHand, snap.Cells.Single().Shelf, snap.Cells.Single().Damaged));

        var repaired = _store.Repair(q[1].Key, Day0)!;
        Assert.Equal((3, 3, 0), (Cell("1:a").OnHand, Cell("1:a").Shelf, Cell("1:a").Damaged));
        Assert.True(_store.Undo(repaired, Day0));
        Assert.Equal((1, 2), (Cell("1:a").OnHand, Cell("1:a").Damaged));
        Assert.True(_store.Undo(clean, Day0));
        Assert.Equal(0, Cell("1:a").OnHand);
        Assert.Single(_store.Load(orders, Day0).ReturnQueue);   // hoàn tác thì kiện quay lại hàng chờ
    }

    [Theory]
    [InlineData("Nâu Kem,L  - Premium Cao Cấp", "Nâu Kem", "L", true)]
    [InlineData("Đen,M - Cotton Premium", "Đen", "M", true)]
    [InlineData("Trắng,Combo 3 Đôi Cổ Cao", "Trắng", "Combo 3 Đôi Cổ Cao", false)]
    [InlineData("XL", "", "XL", false)]
    [InlineData("", "", "", false)]
    public void Variation_text(string text, string color, string size, bool premium) => Assert.Equal((color, size, premium), StockRules.ParseVariation(text));

    [Fact]
    public void Reads_sheet_tabs_with_a_description_line_above_the_header()
    {
        var csv = "Mỗi dòng là 1 phân loại\r\nSKU,Tên sản phẩm,Phân loại,Tồn Shopee,Giá bán,Trạng thái,Mã SP,Mã phân loại\r\n"
            + ",\"Áo/ ALPHA\",\"Đen,M\",\"1.234\",220.000 ₫,Đang bán,1,a\r\n,Áo,\"Đen,L\",,1,Đang bán,1,b\r\n";
        var rows = SpreadsheetReader.ReadTableWith("sp.csv", Encoding.UTF8.GetBytes(csv), StockRules.ProductHeaders)!;
        var (v, skipped) = StockRules.ReadProducts(rows);
        Assert.Equal(("1:a", 1234, 220000L, "M"), (v.Single().Id, v[0].ShopeeQty, v[0].Price, v[0].Size));
        Assert.Equal(1, skipped);
        Assert.Null(SpreadsheetReader.ReadTableWith("sp.csv", Encoding.UTF8.GetBytes(csv), StockRules.SaleHeaders));
        var sale = new Dictionary<string, string> { ["Mã đơn"] = "O", ["Trạng thái"] = "Đang giao", ["SL"] = "2", ["Mã SP"] = "1", ["Mã phân loại"] = "a", ["Ngày đặt"] = "18/12/2026 23:26" };
        var line = StockRules.ReadSales([sale, sale]).Lines.Single();
        Assert.Equal((4, new DateTime(2026, 12, 18, 23, 26, 0)), (line.Qty, line.CreatedAt));
    }
}
