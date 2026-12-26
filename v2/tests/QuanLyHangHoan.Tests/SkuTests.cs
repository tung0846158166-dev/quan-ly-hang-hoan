using System.IO;
using System.Text;
using QuanLyHangHoan.App.Services;
using QuanLyHangHoan.App.ViewModels;
using QuanLyHangHoan.Core.Models;
using QuanLyHangHoan.Core.Stock;
using QuanLyHangHoan.Data;

namespace QuanLyHangHoan.Tests;

/// <summary>Gộp kho theo mã SKU. Tên và mã bịa.</summary>
public sealed class SkuTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "qlhh-sku-" + Guid.NewGuid().ToString("N"));
    private static readonly DateTime Now = new(2026, 12, 20, 9, 0, 0);

    public void Dispose() { try { Directory.Delete(_folder, true); } catch (IOException) { } }

    private static StockVariant V(string item, int n, string product, string color, string size, bool premium = false) =>
        new(item + ":" + n, item, product, color, size, premium, 5, 0, "Đang bán");

    private static readonly SkuCode[] Codes =
    [
        new("ALFA", "ALFA_Nau_M", "Nau", "M", "Áo Polo Len Demo/ ALFA Nam Nữ"),
        new("ALFA", "ALFA_Nauthuong_M", "Nâuthuong", "M", "Áo Polo Len Demo/ ALFA Nam Nữ"),
        new("BETA", "BETA_Den_M", "Đen", "M", "Áo Hoodie Zip Demo Thêu/ BETA"),
        new("BETAswt", "BETAswt_Den_M", "Đen", "M", "Áo Sweater Demo/ Beta"),
        new("Lg1", "Lg1_M", "", "M", "Áo Polo Demo/ Logo thêu"),
    ];

    [Fact]
    public void Listings_are_matched_by_name_and_type_and_never_guessed()
    {
        var variants = new[]
        {
            V("1", 1, "Áo Polo Len Demo/ ALFA Nam Nữ", "Nâu", "M"),
            V("2", 1, "ALFA", "Nâu", "M"),                                   // bài đăng tên ngắn
            V("3", 1, "Áo Sweater Nỉ Demo/ Beta Form Rộng", "Đen", "M"),     // cùng tên mẫu, khác loại
            V("4", 1, "Áo Hoodie Zip Khác/ BETA", "Đen", "M"),
            V("5", 1, "Áo Polo Kiểu Khác/ Logo thêu", "Đen", "M"),
            V("6", 1, "Quần Demo Không Có Mã", "Đen", "M"),
        };
        var models = SkuMatch.Models(variants, Codes, new Dictionary<string, string>());
        Assert.Equal("ALFA", models["1"]);
        Assert.Equal("ALFA", models["2"]);
        Assert.Equal("BETAswt", models["3"]);
        Assert.Equal("BETA", models["4"]);
        Assert.False(models.ContainsKey("5"));
        Assert.False(models.ContainsKey("6"));
        Assert.Equal("BETA", SkuMatch.Models(variants, Codes, new Dictionary<string, string> { ["6"] = "BETA" })["6"]);
    }

    [Fact]
    public void Sub_code_follows_color_size_and_regular_or_premium()
    {
        var variants = new[]
        {
            V("1", 1, "Áo Polo Len Demo/ ALFA Nam Nữ", "Nâu", "M", premium: true),
            V("1", 2, "Áo Polo Len Demo/ ALFA Nam Nữ", "Nâu", "M"),
            V("2", 1, "Áo Polo Len Demo/ ALFA Nam Nữ", "Nâu", "M"),          // bài không chia Premium: không biết bản nào
        };
        var models = SkuMatch.Models(variants, Codes, new Dictionary<string, string>());
        var subs = SkuMatch.Variants(variants, Codes, models);
        Assert.Equal("ALFA_Nau_M", subs["1:1"].Sub);
        Assert.Equal("ALFA_Nauthuong_M", subs["1:2"].Sub);
        Assert.False(subs.ContainsKey("2:1"));
    }

    [Fact]
    public void Model_named_in_the_color_and_size_first_codes_follow_the_catalog()
    {
        SkuCode[] codes =
        [
            new("KODA", "KODA_Nau_M", "", "", "Áo Polo Demo/ KODA"),
            new("PLAIN", "PLAIN_M_Trang", "", "", "Áo Polo Demo/ PLAIN"),
        ];
        var variants = new[]
        {
            V("7", 1, "Áo Polo Demo/ PLAIN", "Trắng", "M"),
            V("7", 2, "Áo Polo Demo/ PLAIN", "Nâu Koda", "M"),
            V("8", 1, "Quần Demo", "Nâu Koda", "M"),                       // khác loại sản phẩm: không xếp bừa
        };
        var subs = SkuMatch.Variants(variants, codes, SkuMatch.Models(variants, codes, new Dictionary<string, string>()));
        Assert.Equal("PLAIN_M_Trang", subs["7:1"].Sub);
        Assert.Equal("KODA_Nau_M", subs["7:2"].Sub);
        Assert.False(subs.ContainsKey("8:1"));
        Assert.Equal("Nâu", SkuMatch.ColorWithout("Nâu Koda", "KODA"));
    }

    [Fact]
    public void Sub_code_is_one_item_shared_by_every_listing_and_stock_starts_at_zero()
    {
        var store = new StockStore(Path.Combine(_folder, "stock.db"));
        StockVariant[] listings = [V("1", 1, "Áo Polo Len Demo/ ALFA Nam Nữ", "Nâu", "M"), V("2", 1, "ALFA", "Nâu", "M")];
        store.Import(listings, [], Now);
        store.SaveSkus([Codes[0]]);

        var cell = Assert.Single(store.Load([], Now).Cells);
        Assert.Equal(("sku:ALFA_Nau_M", "ALFA_Nau_M", 0, 10), (cell.Variant.Id, cell.Sku, cell.OnHand, cell.Variant.ShopeeQty));
        store.ReceiveBags([new NewBag("A1", [new BagLine(cell.Variant.Id, 4)])], existing: false, "", Now);
        store.MoveToShelf(1, cell.Variant.Id, 3, Now);
        store.Import(listings, [new SaleLine("DEMO1", "1:1", 2, "Đang giao", Now.AddHours(1))], Now.AddHours(2));   // bán từ một bài đăng

        var after = store.Load([], Now.AddHours(3));
        cell = Assert.Single(after.Cells);
        Assert.Equal((2, 1, 1), (cell.OnHand, cell.Shelf, cell.Bagged));
        Assert.Single(after.Shelves);
    }

    [Fact]
    public void Catalog_is_the_stock_list_and_unrecognised_orders_wait_for_a_code()
    {
        var store = new StockStore(Path.Combine(_folder, "stock.db"));
        StockVariant[] listings = [V("6", 1, "Quần Demo Không Có Mã", "Đen", "M")];
        store.Import(listings, [new SaleLine("DEMO9", "6:1", 2, "Chờ lấy hàng", Now)], Now);
        SkuCode[] codes = [Codes[0], new("PLAIN", "PLAIN_M_Trang", "", "", "Áo Polo Demo/ PLAIN"), new("Kaki", "Kaki_Den", "", "", "Quần Kaki Demo")];
        var vm = new WarehouseViewModel(store, null, () => [], () => Now, _ => { }, isDemo: false);
        store.SaveSkus(codes);
        vm.SetShown(true);

        Assert.Equal(new[] { "ALFA", "Kaki", "PLAIN" }, vm.Models.Select(m => m.Name).Order(StringComparer.OrdinalIgnoreCase));
        var plain = vm.Models.Single(m => m.Name == "PLAIN").Cells.Single();
        Assert.Equal(("Trang", "M", 0), (plain.Variant.Color, plain.Variant.Size, plain.OnHand));
        var row = Assert.Single(vm.UnknownRows);
        Assert.Equal(("6:1", 2), (row.VariantId, row.ToPick));
        Assert.Contains("chưa nhận ra mã", vm.PickText);

        vm.SelectedUnknown = row;
        vm.ChosenSub = "kaki_den";
        vm.AssignSubCommand.Execute(null);
        Assert.Equal("", vm.Error);
        Assert.Empty(vm.UnknownRows);
        Assert.Equal(2, Assert.Single(vm.PickRows).Need);
        Assert.Equal("Kaki_Den", vm.PickRows[0].Code);
    }

    [Fact]
    public void Creating_shelves_again_warns_and_deleting_keeps_the_stock_and_never_reuses_the_number()
    {
        var store = new StockStore(Path.Combine(_folder, "stock.db"));
        store.Import([V("1", 1, "Áo Polo Len Demo/ ALFA Nam Nữ", "Nâu", "M")], [], Now);
        var said = new List<string>();
        var vm = new WarehouseViewModel(store, null, () => [], () => Now, said.Add, isDemo: false);
        vm.SetShown(true);
        vm.SelectedModel = vm.Models.Single();
        vm.AddShelvesForModelCommand.Execute(null);
        vm.AddShelvesForModelCommand.Execute(null);
        Assert.Contains("đã có kệ rồi (K-01)", said[^1]);
        Assert.Single(store.Load([], Now).Shelves);

        store.CountShelf("1:1", 3, Now);
        vm.Refresh();
        vm.SelectedShelf = vm.ShelfRows.Single();
        vm.DeleteShelfCommand.Execute(null);
        Assert.Single(store.Load([], Now).Shelves);                 // bấm một lần chưa xóa
        Assert.Contains("3 cái về chưa xếp", vm.DeleteShelfText);
        vm.DeleteShelfCommand.Execute(null);

        var after = store.Load([], Now);
        Assert.Empty(after.Shelves);
        var cell = after.Cells.Single();
        Assert.Equal((5, 0, 5), (cell.OnHand, cell.Shelf, cell.Loose));
        Assert.False(store.Docs().Single(x => x.Kind == StockMoveKind.Unshelve).CanUndo);
        Assert.Equal("K-02", store.AddShelf("1:1"));
    }

    [Fact]
    public void Pick_list_takes_only_confirmed_unshipped_orders_and_says_where_to_look()
    {
        var store = new StockStore(Path.Combine(_folder, "stock.db"));
        StockVariant[] variants = [V("1", 1, "Áo Polo Len Demo/ ALFA Nam Nữ", "Nâu", "M")];
        store.Import(variants,
            [new SaleLine("D1", "1:1", 2, "Chờ lấy hàng", Now), new SaleLine("D2", "1:1", 9, "Chờ thanh toán", Now), new SaleLine("D3", "1:1", 9, "Đang hủy", Now)], Now);
        store.CountShelf("1:1", 4, Now);
        var path = Path.Combine(_folder, "phieu.csv");
        var vm = new WarehouseViewModel(store, null, () => [], () => Now, _ => { }, isDemo: false);
        vm.UseCsvPicker(_ => path);
        vm.SetShown(true);

        var row = Assert.Single(vm.PickRows);
        Assert.Equal((2, ""), (row.Need, row.Missing));
        Assert.StartsWith("Kệ K-01: 4", row.Where);
        vm.ExportPickCommand.Execute(null);
        var bytes = File.ReadAllBytes(path);
        Assert.Equal(new byte[] { 0xEF, 0xBB, 0xBF }, bytes.Take(3));
        Assert.Contains("\"2\"", File.ReadAllText(path));
        vm.SearchText = "khong co";
        Assert.Empty(vm.PickRows);
    }

    [Fact]
    public void Itf_barcode_has_start_pairs_and_stop()
    {
        var w = Barcode.Itf("12");
        Assert.Equal(new[] { 1, 1, 1, 1, 3, 1, 1, 3, 1, 1, 1, 1, 3, 3, 3, 1, 1 }, w);
        Assert.Throws<ArgumentException>(() => Barcode.Itf("123"));
    }

    [Fact]
    public void Scanning_a_shelf_and_typing_a_number_fills_it_from_the_oldest_bag_first()
    {
        var store = new StockStore(Path.Combine(_folder, "stock.db"));
        store.Import([V("1", 1, "Áo Polo Len Demo/ ALFA Nam Nữ", "Nâu", "M")], [], Now);   // 5 cái chưa xếp
        store.ReceiveBags([new NewBag("A1", [new BagLine("1:1", 3)]), new NewBag("A2", [new BagLine("1:1", 10)])], existing: false, "", Now);
        store.AddShelf("1:1");
        var vm = new WarehouseViewModel(store, null, () => [], () => Now, _ => { }, isDemo: false);
        vm.SetShown(true);

        foreach (var code in new[] { "QLK:K:K-01", ShelfLabel.Number("K-01"), "k-01", "1" })
        {
            vm.ShelfScan = code;
            Assert.True(vm.OpenScannedShelf(), code);
        }
        vm.ShelfAdd = "4";
        vm.FillShelfCommand.Execute(null);

        var snap = store.Load([], Now);
        Assert.Equal((18, 4, 9), (snap.Cells.Single().OnHand, snap.Cells.Single().Shelf, snap.Cells.Single().Bagged));
        Assert.Equal(2, snap.Bags.Single().No);                       // bao 1 (cũ nhất) đã hết
        Assert.Throws<InvalidOperationException>(() => store.FillShelf("1:1", 100, Now));
        vm.ShelfScan = "K-99";
        Assert.False(vm.OpenScannedShelf());
        Assert.Contains("K-99", vm.Error);
    }

    [Fact]
    public void Low_stock_is_listed_and_announced_only_once_until_restocked()
    {
        var store = new StockStore(Path.Combine(_folder, "stock.db"));
        StockVariant[] variants = [V("1", 1, "Áo Polo Len Demo/ ALFA Nam Nữ", "Nâu", "M")];
        store.Import(variants, [], Now.AddDays(-10));
        store.Import(variants, [new SaleLine("D1", "1:1", 4, "Đang giao", Now.AddDays(-1))], Now);   // còn 1, bán 4 cái / 30 ngày
        store.Import(variants, [new SaleLine("D2", "1:1", 30, "Chờ lấy hàng", Now)], Now);
        var said = new List<string>();
        var vm = new WarehouseViewModel(store, null, () => [], () => Now, _ => { }, isDemo: false);
        vm.UseLowAlert((title, detail) => said.Add(title + " | " + detail));
        vm.SetShown(true);
        vm.Refresh();

        Assert.Single(vm.LowRows);
        Assert.Contains("1 loại mới không đủ bán 7 ngày", Assert.Single(said));
        store.Post(StockMoveKind.In, [new StockLine("1:1", 500, 1)], "", Now);
        vm.Refresh();
        Assert.Empty(vm.LowRows);
        store.Post(StockMoveKind.Damaged, [new StockLine("1:1", 500, 501)], "", Now);
        vm.Refresh();
        Assert.Equal(2, said.Count);
    }

    [Fact]
    public void Shelves_are_folded_under_the_main_code_and_open_on_click_scan_or_search()
    {
        var store = new StockStore(Path.Combine(_folder, "stock.db"));
        store.Import([V("1", 1, "Áo Polo Len Demo/ ALFA Nam Nữ", "Nâu", "M"), V("1", 2, "Áo Polo Len Demo/ ALFA Nam Nữ", "Nâu", "L")], [], Now);
        store.SaveSkus([Codes[0], new SkuCode("ALFA", "ALFA_Nau_L", "Nâu", "L", "Áo Polo Len Demo/ ALFA Nam Nữ")]);
        store.AddShelf("sku:ALFA_Nau_M");
        store.AddShelf("sku:ALFA_Nau_L");
        var vm = new WarehouseViewModel(store, null, () => [], () => Now, _ => { }, isDemo: false);
        vm.SetShown(true);

        var head = Assert.Single(vm.ShelfLines);
        Assert.Equal((true, "ALFA  (2 kệ)"), (head.IsHeader, head.Name));
        Assert.Null(vm.SelectedShelf);
        vm.ToggleShelfGroup(head.Group);
        Assert.Equal(3, vm.ShelfLines.Count);
        vm.SelectedShelfLine = vm.ShelfLines[2];
        Assert.Equal(vm.ShelfLines[2].Code, vm.SelectedShelf!.Code);
        Assert.Equal(3, vm.ShelfLines.Count);
        vm.ToggleShelfGroup(head.Group);
        Assert.Single(vm.ShelfLines);
        vm.ShelfScan = "K-01";
        Assert.True(vm.OpenScannedShelf());
        Assert.Equal("K-01", vm.SelectedShelfLine!.Code);
        vm.ToggleShelfGroup(head.Group);
        vm.SearchText = "nau";
        Assert.Equal(3, vm.ShelfLines.Count);

        // xóa cả mã chính: bấm hai lần, hàng trên kệ về chưa xếp
        store.CountShelf("sku:ALFA_Nau_M", 2, Now);
        vm.Refresh();
        vm.SearchText = "";
        vm.DeleteShelfGroupCommand.Execute(vm.ShelfLines[0]);
        Assert.Equal(2, store.Load([], Now).Shelves.Count);
        Assert.Equal(("Xóa 2 kệ?", "2 cái sẽ về chưa xếp"), (vm.ShelfLines[0].DeleteText, vm.ShelfLines[0].Status));
        vm.DeleteShelfGroupCommand.Execute(vm.ShelfLines[0]);
        var after = store.Load([], Now);
        Assert.Empty(after.Shelves);
        Assert.Empty(vm.ShelfLines);
        Assert.Equal((2, 0), (after.Cells.Sum(c => c.OnHand), after.Cells.Sum(c => c.Shelf)));
    }


    [Fact]
    public void Returned_order_is_recognised_from_its_sale_and_lands_on_the_shelf_of_its_sub_code()
    {
        var store = new StockStore(Path.Combine(_folder, "stock.db"));
        StockVariant[] listings = [V("1", 1, "Áo Polo Len Demo/ ALFA Nam Nữ", "Nâu", "M"), V("6", 1, "Quần Demo Không Có Mã", "Đen", "M")];
        store.Import(listings, [new SaleLine("R1", "1:1", 2, "Trả hàng", Now.AddDays(-3)), new SaleLine("R2", "6:1", 1, "Trả hàng", Now.AddDays(-3))], Now);
        store.SaveSkus([Codes[0], new SkuCode("Kaki", "Kaki_Den_M", "Đen", "M", "Quần Kaki Demo")]);
        var at = Now.AddMinutes(10).ToString("dd/MM/yyyy HH:mm");
        Order Returned(string id) => new() { Id = id, OrderId = id, Status = ReceiveStatus.Received, RecvDate = at, Items = [new OrderItem { Product = "tên đã đổi", Color = id == "R1" ? "Nâu" : "Đen", Size = "M", Qty = id == "R1" ? 2 : 1 }] };
        var vm = new WarehouseViewModel(store, null, () => [], () => Now.AddHours(1), _ => { }, isDemo: false);
        vm.Attach(extraOrders: [Returned("R1"), Returned("R2")]);
        vm.SetShown(true);

        var row = Assert.Single(vm.ReturnRows);
        Assert.Equal("sku:ALFA_Nau_M", row.Item.VariantId);
        Assert.Contains(vm.Unmatched, u => u.Order.OrderId == "R2");
        vm.ReturnCleanCommand.Execute(row);
        Assert.Equal("", vm.Error);
        var snap = store.Load([], Now);
        Assert.Equal((2, 2), (snap.Cells.Single(c => c.Sku == "ALFA_Nau_M").Shelf, snap.Shelves.Single().Qty));

        vm.SelectedUnknown = vm.UnknownRows.Single(u => u.VariantId == "6:1");   // gắn mã xong, đơn hoàn tự vào hàng chờ
        vm.ChosenSub = "Kaki_Den_M";
        vm.AssignSubCommand.Execute(null);
        Assert.Equal("sku:Kaki_Den_M", Assert.Single(vm.ReturnRows).Item.VariantId);
    }

    [Fact]
    public void Returns_from_any_platform_are_recognised_from_the_catalog_and_a_manual_choice_is_remembered()
    {
        var store = new StockStore(Path.Combine(_folder, "stock.db"));
        store.Import([V("9", 1, "Tất Demo", "Trắng", "M")], [], Now);   // không có đơn bán, không có bài đăng liên quan
        store.SaveSkus([Codes[0], Codes[1], new SkuCode("KODA", "KODA_M_Trang", "", "", "Áo Polo Demo/ KODA")]);
        var at = Now.AddMinutes(10).ToString("dd/MM/yyyy HH:mm");
        Order Returned(string id, string product, string color, string? sku = null) => new()
        {
            Id = id, OrderId = id, Status = ReceiveStatus.Received, RecvDate = at,
            Items = [new OrderItem { Product = product, Color = color, Size = "M", Qty = 1, Sku = sku }],
        };
        Order[] orders =
        [
            Returned("TT1", "[ DEAL ] Áo Polo Len Demo/ ALFA Nam Nữ", "Nâu"),        // TikTok thêm tiền tố; mã có bản thường
            Returned("TT2", "Áo Polo Len Demo/ ALFA Nam Nữ", "Nâu - Premium"),
            Returned("LZ1", "tên lạ", "màu lạ", "koda_m_trang"),                        // có SKU trên đơn
            Returned("LZ2", "Áo Demo Tên Lạ", "Xám"),
        ];
        var vm = new WarehouseViewModel(store, null, () => [], () => Now.AddHours(1), _ => { }, isDemo: false);
        vm.Attach(extraOrders: orders);
        vm.SetShown(true);

        var got = vm.ReturnRows.ToDictionary(r => r.Item.Order.OrderId, r => r.Item.VariantId);
        Assert.Equal("sku:ALFA_Nauthuong_M", got["TT1"]);
        Assert.Equal("sku:ALFA_Nau_M", got["TT2"]);
        Assert.Equal("sku:KODA_M_Trang", got["LZ1"]);
        vm.SelectedUnmatched = Assert.Single(vm.Unmatched);
        vm.ReturnSub = "KODA_M_Trang";
        vm.AssignReturnSubCommand.Execute(null);
        Assert.Equal("", vm.Error);
        Assert.Empty(vm.Unmatched);
        Assert.Equal(4, vm.ReturnRows.Count);
    }

    [Fact]
    public void Short_names_match_the_main_code_and_a_choice_for_a_blank_item_stays_on_that_order()
    {
        var store = new StockStore(Path.Combine(_folder, "stock.db"));
        store.Import([V("9", 1, "Tất Demo", "Trắng", "M")], [], Now);
        store.SaveSkus([new SkuCode("URBAN", "URBAN_Nau_M", "Nâu", "M", "Áo Polo Demo/ URBAN"), new SkuCode("URBAN", "URBAN_Den_M", "Đen", "M", "Áo Polo Demo/ URBAN")]);
        var at = Now.AddMinutes(10).ToString("dd/MM/yyyy HH:mm");
        Order Returned(string id, string color, string size) => new()
        {
            Id = id, OrderId = id, Status = ReceiveStatus.Received, RecvDate = at,
            Items = [new OrderItem { Product = "URBAN", Color = color, Size = size, Qty = 1 }],
        };
        Order[] orders = [Returned("A1", "Nâu", "M"), Returned("B1", "", ""), Returned("B2", "", "")];
        var vm = new WarehouseViewModel(store, null, () => [], () => Now.AddHours(1), _ => { }, isDemo: false);
        vm.Attach(extraOrders: orders);
        vm.SetShown(true);

        Assert.Equal("sku:URBAN_Nau_M", Assert.Single(vm.ReturnRows).Item.VariantId);
        vm.SelectedUnmatched = vm.Unmatched.Single(u => u.Order.OrderId == "B1");
        vm.ReturnSub = "URBAN_Den_M";
        vm.AssignReturnSubCommand.Execute(null);
        Assert.Equal(2, vm.ReturnRows.Count);
        Assert.Equal("B2", Assert.Single(vm.Unmatched).Order.OrderId);
    }

    [Fact]
    public void Codes_without_a_colour_are_matched_by_size_whatever_the_colour()
    {
        SkuCode[] codes = [new("ALTIC", "Altic_M", "", "", "Quần Demo/ ALTIC"), new("ALTIC", "Altic_L", "", "", "Quần Demo/ ALTIC")];
        OrderItem[] items = [new() { Product = "ALTIC", Color = "Be", Size = "M", Qty = 1 }, new() { Product = "Quần Demo/ ALTIC", Color = "Trắng kem", Size = "L", Qty = 1 }, new() { Product = "ALTIC", Color = "Be", Size = "XXL", Qty = 1 }];

        var found = SkuMatch.Items(items, codes);

        Assert.Equal(("Altic_M", "Altic_L", 2), (found[SkuMatch.ItemKey(items[0])], found[SkuMatch.ItemKey(items[1])], found.Count));
    }

    [Fact]
    public void Model_name_stuck_to_the_colour_and_a_colour_of_a_sister_model_are_understood()
    {
        SkuCode[] codes =
        [
            new("URBAN", "URBAN_Nau_M", "", "", "Áo Polo Demo/ URBAN"),
            new("STRIPES", "Stripes_Nau_L", "", "", "Áo Polo Demo/ STRIPES"), new("MORI", "MORI_NauMori_L", "", "", "Áo Polo Demo/ MORI"),
        ];
        OrderItem[] items = [new() { Product = "URBAN", Color = "Nâu Urban", Size = "M", Qty = 1 }, new() { Product = "STRIPES", Color = "Nâu Mori", Size = "L", Qty = 1 }];

        var found = SkuMatch.Items(items, codes);

        Assert.Equal(("URBAN_Nau_M", "MORI_NauMori_L"), (found[SkuMatch.ItemKey(items[0])], found[SkuMatch.ItemKey(items[1])]));
    }

    [Fact]
    public void Choosing_one_size_covers_the_other_sizes_of_that_colour_and_offers_only_that_models_codes()
    {
        var store = new StockStore(Path.Combine(_folder, "stock.db"));
        store.Import([V("9", 1, "Tất Demo", "Trắng", "M")], [], Now);
        store.SaveSkus([new SkuCode("STRIPES", "Stripes_Xam_M", "Xám", "M", "Áo Demo/ STRIPES"), new SkuCode("STRIPES", "Stripes_Xam_L", "Xám", "L", "Áo Demo/ STRIPES"), new SkuCode("KODA", "KODA_M", "", "M", "Áo Demo/ KODA")]);
        var at = Now.AddMinutes(10).ToString("dd/MM/yyyy HH:mm");
        Order Returned(string id, string size) => new() { Id = id, OrderId = id, Status = ReceiveStatus.Received, RecvDate = at, Items = [new OrderItem { Product = "STRIPES", Color = "Xám Khói", Size = size, Qty = 1 }] };
        Order[] orders = [Returned("C1", "M"), Returned("C2", "L")];
        var vm = new WarehouseViewModel(store, null, () => [], () => Now.AddHours(1), _ => { }, isDemo: false);
        vm.Attach(extraOrders: orders);
        vm.SetShown(true);
        Assert.Equal(2, vm.Unmatched.Count);

        vm.SelectedUnmatched = vm.Unmatched.Single(u => u.Order.OrderId == "C1");
        Assert.Equal(new[] { "Stripes_Xam_L", "Stripes_Xam_M" }, vm.ReturnChoices);
        vm.ReturnSub = "Stripes_Xam_M";
        vm.AssignReturnSubCommand.Execute(null);

        Assert.Empty(vm.Unmatched);
        Assert.Equal(new[] { "sku:Stripes_Xam_L", "sku:Stripes_Xam_M" }, vm.ReturnRows.Select(r => r.Item.VariantId).Order());
    }

    [Fact]
    public void Choosing_a_code_for_the_whole_model_clears_every_colour_and_size_that_fits_and_leaves_the_rest_waiting()
    {
        var store = new StockStore(Path.Combine(_folder, "stock.db"));
        store.Import([V("9", 1, "Tất Demo", "Trắng", "M")], [], Now);
        store.SaveSkus([new SkuCode("PET", "PET_Hong_M", "Hồng", "M", "Áo Demo Thú Cưng/ PET"), new SkuCode("PET", "PET_Hong_L", "Hồng", "L", "Áo Demo Thú Cưng/ PET"),
            new SkuCode("PET", "PET_Den_M", "Đen", "M", "Áo Demo Thú Cưng/ PET")]);
        var at = Now.AddMinutes(10).ToString("dd/MM/yyyy HH:mm");
        Order Returned(string id, string color, string size, string name = "Áo Thú Cưng Form Mới Cao Cấp") => new()
        {
            Id = id, OrderId = id, Status = ReceiveStatus.Received, RecvDate = at,
            Items = [new OrderItem { Product = name, Color = color, Size = size, Qty = 1 }],
        };
        Order[] orders = [Returned("D1", "Hồng", "M"), Returned("D2", "Hồng", "L"), Returned("D3", "Đen", "M"), Returned("D4", "Tím", "M"), Returned("D5", "Hồng", "M", "Logo Thêu"), Returned("D6", "", "")];
        var vm = new WarehouseViewModel(store, null, () => [], () => Now.AddHours(1), _ => { }, isDemo: false);
        vm.Attach(extraOrders: orders);
        vm.SetShown(true);
        Assert.Equal(6, vm.Unmatched.Count);

        vm.SelectedUnmatched = vm.Unmatched.Single(u => u.Order.OrderId == "D1");
        vm.ReturnSub = "PET_Hong_M";
        vm.AssignReturnModelCommand.Execute(null);

        Assert.Equal(new[] { "D4", "D5", "D6" }, vm.Unmatched.Select(u => u.Order.OrderId).Order());   // tím: không có mã; tên khác; không ghi màu/size
        Assert.Equal(new[] { "sku:PET_Den_M", "sku:PET_Hong_L", "sku:PET_Hong_M" }, vm.ReturnRows.Select(r => r.Item.VariantId).Order());

        vm.SelectedUnmatched = vm.Unmatched.Single(u => u.Order.OrderId == "D6");   // đơn không ghi màu/size: không gắn theo mẫu được
        vm.ReturnSub = "PET_Hong_M";
        vm.AssignReturnModelCommand.Execute(null);
        Assert.Contains("không gắn theo mẫu", vm.Error);
        Assert.Equal(3, vm.Unmatched.Count);
    }

    [Fact]
    public void Simple_mode_shows_only_returns_and_shelves_and_still_puts_returns_on_the_shelf_with_just_a_code_list()
    {
        var store = new StockStore(Path.Combine(_folder, "stock.db"));
        store.SaveSkus([Codes[0]], Now);                 // chưa hề nạp Sheet
        var order = new Order
        {
            Id = "S1", OrderId = "S1", Status = ReceiveStatus.Received, RecvDate = Now.AddMinutes(10).ToString("dd/MM/yyyy HH:mm"),
            Items = [new OrderItem { Product = "ALFA", Color = "Nâu", Size = "M", Qty = 1 }],
        };
        var alerts = 0;
        var vm = new WarehouseViewModel(store, _ => Task.FromResult(""), () => [], () => Now.AddHours(1), _ => { }, isDemo: false);
        vm.UseLowAlert((_, _) => alerts++);
        vm.Attach(extraOrders: [order]);
        vm.ShowAll = false;
        vm.SetShown(true);

        Assert.Equal(new[] { "shelves", "returns", "history" }, vm.Tabs.Where(x => !x.IsHidden).Select(x => x.Key));
        Assert.Equal(("returns", false, ""), (vm.Tab, vm.ShowFetch, vm.PlaceText));
        vm.ReturnCleanCommand.Execute(Assert.Single(vm.ReturnRows));
        Assert.Equal(1, Assert.Single(store.Load([], Now).Shelves).Qty);
        Assert.Equal(0, alerts);

        vm.ShowAll = true;
        Assert.DoesNotContain(vm.Tabs, x => x.IsHidden);
    }
}
