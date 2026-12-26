using System.IO;
using QuanLyHangHoan.App.Services;
using QuanLyHangHoan.App.ViewModels;
using QuanLyHangHoan.Core.Models;
using QuanLyHangHoan.Core.Stock;
using QuanLyHangHoan.Data;

namespace QuanLyHangHoan.Tests;

/// <summary>Màn Kho hàng: phiếu nhiều bao, file Excel mẫu, tem, hàng hoàn chờ xác nhận. Dữ liệu bịa.</summary>
public sealed class WarehouseViewModelTests : IDisposable
{
    private static readonly DateTime Now = new(2026, 12, 19, 9, 0, 0);
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "qlhh-khovm-" + Guid.NewGuid().ToString("N"));
    private readonly StockStore _store;
    private readonly List<IReadOnlyList<StockLabel>> _printed = [];
    private readonly List<string> _files = [];
    private string? _complaintError;
    private int _complaints;

    public WarehouseViewModelTests()
    {
        _store = new StockStore(Path.Combine(_folder, "stock.db"));
        _store.Import([V("1:1", "M", 10), V("1:2", "L", 0)], [], Now);
    }

    public void Dispose() { try { Directory.Delete(_folder, true); } catch (IOException) { } }

    private static StockVariant V(string id, string size, int shopee) => new(id, "1", "Áo thử/ ALPHA", "Đen", size, false, shopee, 0, "Đang bán");

    private WarehouseViewModel Vm(params Order[] orders)
    {
        var vm = new WarehouseViewModel(_store, null, () => _files, () => Now.AddHours(1), _ => { }, isDemo: false);
        vm.Attach(complain: (_, _) => { _complaints++; return Task.FromResult(_complaintError); },
            print: _printed.Add, pickTemplatePath: name => Path.Combine(_folder, name));
        vm.LoadOrders(orders, []);
        vm.SetShown(true);
        return vm;
    }

    private static void Type(WarehouseViewModel vm, string size, string text) =>
        vm.Matrix.SelectMany(r => r.Cells).Single(c => c.Cell!.Variant.Size == size).Entry = text;

    private StockCell Cell(string id) => _store.Load([], Now).Cells.Single(c => c.Variant.Id == id);

    [Fact]
    public void Each_new_bag_keeps_its_own_numbers_and_saving_prints_one_label_per_bag()
    {
        var vm = Vm();
        vm.OpenTabCommand.Execute("in");
        Type(vm, "M", "5");
        vm.CurrentBag!.Location = "a1";
        vm.AddBagCommand.Execute(null);
        Assert.Equal("", vm.Matrix.SelectMany(r => r.Cells).First().Entry);   // bao mới thì ô trống
        Assert.Equal("a1", vm.CurrentBag!.Location);
        Type(vm, "L", "7");
        vm.SelectBagCommand.Execute(vm.DraftBags[0]);
        Assert.Equal("5", vm.Matrix.SelectMany(r => r.Cells).Single(c => c.Cell!.Variant.Size == "M").Entry);
        Assert.Equal("Phiếu có 2 bao, 12 cái", vm.DraftText);

        vm.SaveDraftCommand.Execute(null);

        Assert.Equal("", vm.Error);
        Assert.Equal((15, 5), (Cell("1:1").OnHand, Cell("1:1").Bagged));
        Assert.Equal(new[] { 1, 2 }, vm.SavedBags);
        Assert.Equal("Phiếu chưa có số nào", vm.DraftText);
        vm.PrintSavedBagsCommand.Execute(null);
        Assert.Equal(new[] { "QLK:B:1", "QLK:B:2" }, _printed.Single().Select(l => l.QrText));
    }

    [Fact]
    public void Missing_location_or_bad_number_saves_nothing_and_keeps_what_was_typed()
    {
        var vm = Vm();
        vm.OpenTabCommand.Execute("in");
        Type(vm, "M", "5");
        vm.SaveDraftCommand.Execute(null);
        Assert.Contains("vị trí", vm.Error);
        vm.CurrentBag!.Location = "A1";
        Type(vm, "L", "x");
        vm.SaveDraftCommand.Execute(null);
        Assert.Contains("số nguyên", vm.Error);
        Assert.Equal(10, Cell("1:1").OnHand);
        Assert.Equal("5", vm.CurrentBag.Entries["1:1"]);
    }

    [Fact]
    public void Excel_template_is_read_back_into_the_draft_but_not_saved_until_asked()
    {
        var vm = Vm();
        vm.OpenTabCommand.Execute("in");
        vm.ExportTemplateCommand.Execute(null);
        var template = Directory.GetFiles(_folder, "*.xlsx").Single();
        _files.Add(template);
        vm.ImportBagsCommand.Execute(null);
        Assert.Contains("chưa điền", vm.Error);

        File.WriteAllBytes(template, OrderExporter.RowsToXlsx(
            [["Bao", "Vị trí", "Số lượng", "Mã SP", "Mã phân loại"], ["x", "b2", "4", "1", "1"], ["y", "c3", "6", "1", "2"]], "Nhập kho"));
        vm.ImportBagsCommand.Execute(null);
        Assert.Equal("", vm.Error);
        Assert.Equal(new[] { "b2", "c3" }, vm.DraftBags.Select(b => b.Location));
        Assert.Equal("Phiếu có 2 bao, 10 cái", vm.DraftText);
        Assert.Equal(10, Cell("1:1").OnHand);
    }

    [Fact]
    public void Shelf_tab_takes_from_the_oldest_bag_and_prints_shelf_labels()
    {
        _store.ReceiveBags([new NewBag("A1", [new("1:1", 3)])], false, "", Now);
        _store.ReceiveBags([new NewBag("A2", [new("1:1", 9)])], false, "", Now);
        _store.AddShelf("1:1");
        var vm = Vm();
        vm.OpenTabCommand.Execute("shelves");
        vm.SelectedShelf = vm.ShelfRows.Single();
        Assert.Equal("Cần lấy thêm", vm.SelectedShelf!.Status);
        Assert.Equal(new[] { 1, 2 }, vm.ShelfSources.Select(s => s.No));

        vm.TakeToShelfCommand.Execute(vm.ShelfSources[0]);   // để trống = lấy hết bao

        Assert.Equal((3, 9), (Cell("1:1").Shelf, Cell("1:1").Bagged));
        vm.ShelfSources[0].Take = "99";
        vm.TakeToShelfCommand.Execute(vm.ShelfSources[0]);
        Assert.Contains("chỉ còn 9", vm.Error);
        vm.PrintAllShelvesCommand.Execute(null);
        Assert.Equal("QLK:K:K-01", _printed.Single().Single().QrText);
    }

    [Fact]
    public async Task Claim_that_cannot_be_filed_stays_in_the_queue()
    {
        var order = new Order
        {
            OrderId = "R1", Status = ReceiveStatus.Received, RecvDate = Now.AddMinutes(10).ToString("dd/MM/yyyy HH:mm"),
            Items = [new OrderItem { Product = "Áo thử/ ALPHA", Color = "Đen", Size = "M", Qty = 1 }],
        };
        var vm = Vm(order);
        _complaintError = "mất mạng";
        await vm.ReturnClaimCommand.ExecuteAsync(vm.ReturnRows.Single());
        Assert.Contains("mất mạng", vm.Error);
        Assert.Single(vm.ReturnRows);
        Assert.Empty(vm.HeldRows);

        _complaintError = null;
        await vm.ReturnClaimCommand.ExecuteAsync(vm.ReturnRows.Single());
        Assert.Equal(2, _complaints);
        Assert.Empty(vm.ReturnRows);
        Assert.Single(vm.HeldRows);
        Assert.Equal(10, Cell("1:1").OnHand);
    }

    [Fact]
    public void Bag_location_can_be_changed_and_goods_moved_out_then_shelf_counted()
    {
        _store.ReceiveBags([new NewBag("A1", [new("1:1", 4)])], false, "", Now);
        _store.AddShelf("1:1");
        var vm = Vm();
        vm.OpenTabCommand.Execute("bags");
        vm.SelectedBagRow = vm.BagRows.Single();
        vm.BagLocation = "B7";
        vm.SaveLocationCommand.Execute(null);
        Assert.Equal("B7", _store.Load([], Now).Bags.Single().Location);
        vm.SelectedBagRow = vm.BagRows.Single();
        vm.BagLines.Single().Take = "3";
        vm.TakeFromBagCommand.Execute(vm.BagLines.Single());
        Assert.Equal((3, 1), (Cell("1:1").Shelf, Cell("1:1").Bagged));

        vm.OpenTabCommand.Execute("shelves");
        vm.SelectedShelf = vm.ShelfRows.Single();
        vm.ShelfCount = "2";
        vm.SaveShelfCountCommand.Execute(null);
        Assert.Equal("", vm.Error);
        Assert.Equal((2, 13), (Cell("1:1").Shelf, Cell("1:1").OnHand));
    }

    [Fact]
    public void Dirty_return_waits_and_goes_to_the_shelf_only_after_repair()
    {
        var vm = Vm(new Order
        {
            OrderId = "R2", Status = ReceiveStatus.Received, RecvDate = Now.AddMinutes(10).ToString("dd/MM/yyyy HH:mm"),
            Items = [new OrderItem { Product = "Áo thử/ ALPHA", Color = "Đen", Size = "M", Qty = 2 }],
        });
        vm.ReturnDirtyCommand.Execute(vm.ReturnRows.Single());
        Assert.Equal(10, Cell("1:1").OnHand);
        vm.RepairReturnCommand.Execute(vm.HeldRows.Single());
        Assert.Equal("", vm.Error);
        Assert.Empty(vm.HeldRows);
        Assert.Equal((12, 2), (Cell("1:1").OnHand, Cell("1:1").Shelf));
    }

    [Fact]
    public void Ticked_returns_go_to_the_shelf_in_one_click_and_damaged_ones_are_not_ticked_for_you()
    {
        Order Back(string id, string size, int qty, string defect) => new()
        {
            Id = id, OrderId = id, ExtraJson = defect, Status = ReceiveStatus.Received, RecvDate = Now.AddMinutes(10).ToString("dd/MM/yyyy HH:mm"),
            Items = [new OrderItem { Product = "Áo thử/ ALPHA", Color = "Đen", Size = size, Qty = qty }],
        };
        var vm = Vm(Back("A", "M", 1, ""), Back("B", "L", 2, ""), Back("C", "M", 4, "{\"defect\":\"Bẩn\"}"));
        Assert.False(vm.ReturnCleanChosenCommand.CanExecute(null));

        vm.ChooseAllReturnsCommand.Execute(null);
        Assert.Equal("Sạch đẹp, vào kệ 3 cái đã tick", vm.CleanChosenText);
        vm.ReturnCleanChosenCommand.Execute(null);

        Assert.Equal("", vm.Error);
        Assert.Equal("C", vm.ReturnRows.Single().Item.Order.OrderId);
        Assert.Equal((1, 2), (Cell("1:1").Shelf, Cell("1:2").Shelf));
        Assert.False(vm.ReturnCleanChosenCommand.CanExecute(null));
    }

    [Fact]
    public void Search_box_filters_bags_shelves_and_models_without_touching_the_totals()
    {
        _store.ReceiveBags([new NewBag("A1", [new("1:1", 3)])], false, "", Now);
        _store.ReceiveBags([new NewBag("B7", [new("1:2", 4)])], false, "", Now);
        _store.AddShelf("1:1");
        var vm = Vm();
        vm.SearchText = "b7";
        Assert.Equal("B7", vm.BagRows.Single().Bag.Location);
        Assert.Empty(vm.ShelfRows);
        Assert.Equal("2", vm.Tabs.Single(x => x.Key == "bags").CountText);
        vm.SearchText = "ao thu";
        Assert.Equal(2, vm.BagRows.Count);
        Assert.Single(vm.Models);
        vm.ClearSearchCommand.Execute(null);
        Assert.Single(vm.ShelfRows);
    }

    // ---- 27/12/2026: kiểm kê dần, xuất kho, đơn TikTok; tất cả ẩn khi chưa bật đủ tính năng kho

    [Fact]
    public void Counting_a_shelf_moves_it_out_of_todays_list()
    {
        _store.AddShelf("1:1"); _store.AddShelf("1:2");
        var vm = Vm();
        vm.OpenTabCommand.Execute("shelves");
        Assert.Equal("Đã đếm 0/2 kệ trong 30 ngày qua", vm.CountProgress);
        vm.CountTodayOnly = true;
        Assert.Equal(2, vm.ShelfRows.Count);
        vm.SelectedShelf = vm.ShelfRows.First(r => r.Code == "K-01");
        Assert.Equal("Kệ này chưa đếm lần nào", vm.LastCountText);
        vm.ShelfCount = "0";
        vm.SaveShelfCountCommand.Execute(null);
        Assert.Equal("Đã đếm 1/2 kệ trong 30 ngày qua", vm.CountProgress);
        Assert.Equal("K-02", Assert.Single(vm.ShelfRows).Code);
        vm.ShelfScan = "QLK:K:K-01";                     // quét kệ đã đếm vẫn mở được
        Assert.True(vm.OpenScannedShelf());
        Assert.Equal("K-01", vm.SelectedShelf!.Code);
    }

    [Fact]
    public void Stock_out_needs_a_reason_and_cannot_exceed_what_is_there()
    {
        var vm = Vm();
        vm.OpenTabCommand.Execute("out");
        Type(vm, "M", "3");
        vm.SaveDraftCommand.Execute(null);
        Assert.Contains("lý do", vm.Error);
        vm.Note = "tặng khách"; Type(vm, "M", "99");
        vm.SaveDraftCommand.Execute(null);
        Assert.Contains("chỉ có 10", vm.Error);
        Type(vm, "M", "3");
        vm.SaveDraftCommand.Execute(null);
        Assert.Equal("", vm.Error);
        Assert.Equal(7, Cell("1:1").OnHand);
    }

    [Fact]
    public async Task Tiktok_file_is_recognised_and_staff_name_is_written_on_documents()
    {
        _store.SaveSkus([new SkuCode("ALPHA", "ALPHA_Den_M", "Đen", "M", "Áo thử/ ALPHA")], Now);
        var path = Path.Combine(_folder, "tiktok.csv");
        File.WriteAllText(path, "Order ID,Order Status,Seller SKU,Product Name,Variation,Quantity,Created Time\nT1,Shipped,,Áo thử/ ALPHA,\"Đen, M\",2,19/12/2026 12:00:00\n");
        _files.Add(path);
        var vm = Vm();
        vm.Who = "Bạn A";
        await vm.UpdateFromFileCommand.ExecuteAsync(null);
        Assert.Equal("", vm.Error);
        var sold = vm.Docs.Single(d => d.Kind == StockMoveKind.Sold);
        Assert.Equal(-2, sold.Units);
        Assert.EndsWith("Bạn A", sold.NoteText);
    }

    [Fact]
    public void Everything_new_stays_hidden_until_the_full_warehouse_is_switched_on()
    {
        var vm = Vm();
        vm.CountTodayOnly = true;
        vm.ShowAll = false;
        Assert.Equal(["shelves", "returns", "history"], vm.Tabs.Where(t => !t.IsHidden).Select(t => t.Key));
        Assert.False(vm.CountTodayOnly);
        Assert.All(vm.Docs, d => Assert.Equal("", d.Who));
        Assert.False(new AppSettings().WarehouseFull);
    }
}
