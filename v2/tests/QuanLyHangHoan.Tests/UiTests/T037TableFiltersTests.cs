using QuanLyHangHoan.App.Services;
using QuanLyHangHoan.App.ViewModels;
using QuanLyHangHoan.Core.Models;

namespace QuanLyHangHoan.Tests.UiTests;

public class T037TableFiltersTests
{
    private static readonly DateTime Now = new(2026, 11, 23, 12, 0, 0);

    private static Order O(string id, string carrier, string product, string photo, string returnDate, decimal price) => new()
    {
        OrderId = id, Track = "T" + id, Platform = "Shopee", Status = ReceiveStatus.NotReturned,
        Carrier = carrier, PhotoId = photo, ReturnDate = returnDate, Price = price,
        Items = [new OrderItem { Product = product, Qty = 1 }]
    };

    private static ReturnOrdersViewModel Make()
    {
        var vm = new ReturnOrdersViewModel(new FakeDataService(() => Now));
        vm.LoadOrders(
        [
            O("A1", "SPX", "Áo Thun Premium", "p1", "20/11/2026 10:00", 100),
            O("A2", "GHTK", "Quần Jeans", "", "21/11/2026 10:00", 300),
            O("A3", "SPX", "Áo Khoác", "", "22/11/2026 10:00", 200)
        ], Now);
        return vm;
    }

    [Fact]
    public void ProductFilter_IgnoresAccents()
    {
        var vm = Make();
        vm.ProductFilter = "ao";
        Assert.Equal(2, vm.VisibleOrders.Count);
        Assert.Equal(1, vm.AdvancedFilterCount);
    }

    [Fact]
    public void CarrierPhotoAndDateFilters_Combine()
    {
        var vm = Make();
        Assert.Contains("SPX", vm.CarrierOptions);
        vm.CarrierFilter = "SPX";
        Assert.Equal(2, vm.VisibleOrders.Count);
        vm.PhotoOption = "Có ảnh";
        Assert.Single(vm.VisibleOrders);
        vm.PhotoOption = "Ảnh: tất cả";
        vm.DateFrom = new DateTime(2026, 11, 22);
        Assert.Equal("A3", vm.VisibleOrders.Single().OrderId);
        Assert.Equal(2, vm.AdvancedFilterCount);
    }

    [Fact]
    public void RecvDateFilter_UsesWarehouseReceiveDate_AndResets()
    {
        // chủ dự án 27/11/2026: lọc theo "ngày nhận tại kho" (khác ngày hoàn)
        var vm = new ReturnOrdersViewModel(new FakeDataService(() => Now));
        Order R(string id, string ret, string status, string recv) => new()
        {
            OrderId = id, Track = "T" + id, Platform = "Shopee", Status = status, RecvDate = recv, ReturnDate = ret,
            Items = [new OrderItem { Product = "Áo", Qty = 1 }]
        };
        vm.LoadOrders(
        [
            R("N1", "20/11/2026 10:00", ReceiveStatus.Received, "23/11/2026 08:00"),
            R("N2", "23/11/2026 10:00", ReceiveStatus.Received, "22/11/2026 15:00"),
            R("N3", "23/11/2026 10:00", ReceiveStatus.NotReturned, "")
        ], Now);
        vm.RecvDateFrom = new DateTime(2026, 11, 23);
        Assert.Equal("N1", vm.VisibleOrders.Single().OrderId);
        Assert.Equal(1, vm.AdvancedFilterCount);
        vm.RecvDateFrom = null;
        vm.RecvDateTo = new DateTime(2026, 11, 22);
        Assert.Equal("N2", vm.VisibleOrders.Single().OrderId);
        vm.ResetAllFiltersCommand.Execute(null);
        Assert.Null(vm.RecvDateTo);
        Assert.Equal(3, vm.VisibleOrders.Count);
    }

    [Fact]
    public void ResetAllFilters_ClearsAdvanced()
    {
        var vm = Make();
        vm.ProductFilter = "quan";
        vm.CarrierFilter = "GHTK";
        vm.ResetAllFiltersCommand.Execute(null);
        Assert.Equal(3, vm.VisibleOrders.Count);
        Assert.Equal(0, vm.AdvancedFilterCount);
    }

    [Fact]
    public void SortByColumn_TogglesDirection()
    {
        var vm = Make();
        Assert.True(vm.SortByColumn("Price", out var d1));
        Assert.Equal(System.ComponentModel.ListSortDirection.Ascending, d1);
        Assert.Equal(["A1", "A3", "A2"], vm.VisibleOrders.Select(r => r.OrderId).ToArray());
        Assert.True(vm.SortByColumn("Price", out var d2));
        Assert.Equal(System.ComponentModel.ListSortDirection.Descending, d2);
        Assert.Equal("A2", vm.VisibleOrders[0].OrderId);
        Assert.False(vm.SortByColumn("Khong-co", out _));
    }

    [Fact]
    public void SortByColumn_50kRows_IsFast()
    {
        var vm = new ReturnOrdersViewModel(new FakeDataService(() => Now));
        vm.LoadFakeBatchAsync(50_000).GetAwaiter().GetResult();
        Assert.True(vm.FilteredOrders.Count > 1000);
        Assert.Equal(ReturnOrdersViewModel.PageSize, vm.VisibleOrders.Count);
        var sw = System.Diagnostics.Stopwatch.StartNew();
        vm.SortByColumn("Price", out _);
        vm.SortByColumn("OrderId", out _);
        vm.ProductFilter = "ao";
        sw.Stop();
        Assert.True(sw.ElapsedMilliseconds < 3000, $"quá chậm: {sw.ElapsedMilliseconds} ms");
    }

    private static ArchivedOrdersViewModel MakeArchive()
    {
        var a = O("L1", "SPX", "Áo Thun", "p1", "10/11/2026 10:00", 1); a.RecvDate = "20/11/2026 10:00"; a.PlatformStatus = "Đã về shop"; a.ReturnedAt = "18/11/2026 10:00";
        a.Items.Add(new OrderItem { Product = "Quần Kaki", Qty = 1 });
        var b = O("L2", "GHTK", "Áo Khoác", "", "12/11/2026 10:00", 1); b.RecvDate = "21/11/2026 10:00"; b.PlatformStatus = "Đang về"; b.Platform = "TikTok";
        var c = O("L3", "", "Váy", "", "", 1); c.RecvDate = "22/11/2026 10:00"; c.Platform = OffPlatform.Name;
        var vm = new ArchivedOrdersViewModel(new FakeDataService(() => Now));
        vm.LoadOrders([a, b, c]);
        return vm;
    }

    /// <summary>31/12/2026: kho lưu trữ có đủ bộ lọc như bảng Đã nhận.</summary>
    [Fact]
    public void Archive_has_the_same_filters_as_the_received_table()
    {
        var vm = MakeArchive();
        string Ids() => string.Join(",", vm.VisibleOrders.Select(r => r.OrderId));

        vm.SetPlatformFilterCommand.Execute(OffPlatform.Name);
        Assert.Equal("L3", Ids()); Assert.Equal(1, vm.OffPlatformCount); Assert.True(vm.IsPlatformOff);
        vm.SetPlatformFilterCommand.Execute("all");

        Assert.Equal(new[] { ReturnOrdersViewModel.AllCarriers, "GHTK", "SPX" }, vm.CarrierOptions);
        vm.CarrierFilter = "GHTK"; Assert.Equal("L2", Ids());
        Assert.Equal("🔎 Bộ lọc (1)", vm.FilterButtonText);
        vm.LoadOrders(vm.Pager.All.Select(r => r.Source).ToList());   // nạp lại: lựa chọn đang lọc vẫn giữ
        Assert.Equal("GHTK", vm.CarrierFilter);
        vm = MakeArchive();
        vm.PhotoOption = "Có ảnh"; Assert.Equal("L1", Ids());
        vm.PhotoOption = "Chưa có ảnh"; Assert.Equal("L2,L3", Ids());
        vm.PhotoOption = "Ảnh: tất cả";
        vm.PlatformStatusFilter = "Đang về"; Assert.Equal("L2", Ids());
        vm.PlatformStatusFilter = ReturnOrdersViewModel.EmptyPlatformStatus; Assert.Equal("L3", Ids());
        vm.PlatformStatusFilter = ReturnOrdersViewModel.StatusArrivedYes; Assert.Equal("L1", Ids());
        vm.PlatformStatusFilter = ReturnOrdersViewModel.AllPlatformStatuses;

        vm.Filters.DateFrom = new DateTime(2026, 11, 12); vm.Filters.DateTo = new DateTime(2026, 11, 18);
        Assert.Equal("", Ids());                                                        // mặc định: ngày nhận kho
        vm.DateField = ReturnOrdersViewModel.DateByReturn; Assert.Equal("L2", Ids());
        vm.DateField = ReturnOrdersViewModel.DateByArrived; Assert.Equal("L1", Ids());

        vm.ResetAllFiltersCommand.Execute(null);
        Assert.Equal("L1,L2,L3", Ids()); Assert.Equal(0, vm.FilterCount); Assert.Equal(ReturnOrdersViewModel.DateByRecv, vm.DateField);
    }

    [Fact]
    public void Product_filter_finds_the_second_item_of_an_order()
    {
        var arc = MakeArchive();
        arc.Filters.ProductFilter = "kaki";
        Assert.Equal("L1", arc.VisibleOrders.Single().OrderId);
        var o = O("A1", "SPX", "Áo Thun", "", "20/11/2026 10:00", 1); o.Items.Add(new OrderItem { Product = "Quần Kaki", Qty = 1 });
        var main = new ReturnOrdersViewModel(new FakeDataService(() => Now));
        main.LoadOrders([o], Now);
        main.ProductFilter = "kaki";
        Assert.Single(main.VisibleOrders);
    }

    [Fact]
    public void Archive_filter_panel_works_through_the_real_controls()
    {
        WpfTestHost.Run(() =>
        {
            var vm = MakeArchive();
            vm.Filters.ShowPanel = true;
            var view = new QuanLyHangHoan.App.Views.ArchivedOrdersView { DataContext = vm };
            var win = new System.Windows.Window { Content = view, Width = 1200, Height = 600, ShowInTaskbar = false, WindowStartupLocation = System.Windows.WindowStartupLocation.Manual, Left = -10000, Top = -10000 };
            win.Show();
            WpfTestHost.PumpDispatcher(win);
            vm.CarrierFilter = "SPX";
            WpfTestHost.PumpDispatcher(win);
            if (Environment.GetEnvironmentVariable("QLHH_SHOT") is { Length: > 0 } dir) WpfTestHost.SaveWindowPng(win, System.IO.Path.Combine(dir, "luutru.png"));
            var extra = O("L9", "GHN", "Áo", "", "", 1);
            vm.LoadOrders([.. vm.Pager.All.Select(r => r.Source), extra]);   // danh sách ĐVVC đổi khi đang lọc: ô chọn không được mất lựa chọn
            WpfTestHost.PumpDispatcher(win);
            Assert.Equal("SPX", vm.CarrierFilter);
            Assert.Equal("L1", vm.VisibleOrders.Single().OrderId);
            win.Close();
        });
    }

    [Fact]
    public void ArchivedAndDeleted_AdvancedFilters_ProductAndDate()
    {
        var provider = new FakeDataService(() => Now);
        var arc = new ArchivedOrdersViewModel(provider);
        arc.LoadOrders(
        [
            new Order { OrderId = "R1", Track = "T1", Platform = "Shopee", RecvDate = "20/11/2026 10:00", Items = [new OrderItem { Product = "Áo Len", Qty = 1 }] },
            new Order { OrderId = "R2", Track = "T2", Platform = "Shopee", RecvDate = "22/11/2026 10:00", Items = [new OrderItem { Product = "Quần Kaki", Qty = 1 }] }
        ]);
        arc.Filters.ProductFilter = "ao len";
        Assert.Equal("R1", arc.VisibleOrders.Single().OrderId);
        arc.Filters.ProductFilter = "";
        arc.Filters.DateFrom = new DateTime(2026, 11, 21);
        Assert.Equal("R2", arc.VisibleOrders.Single().OrderId);
        arc.ResetAllFiltersCommand.Execute(null);
        Assert.Equal(2, arc.VisibleOrders.Count);
        Assert.Equal(0, arc.Filters.Count);

        var del = new DeletedOrdersViewModel(provider);
        del.LoadOrders(
        [
            new DeletedOrderRecord { OrderId = "D1", Track = "T1", Platform = "Shopee", DeletedFrom = "Bảng chính", DeletedAt = "20/11/2026 09:00", Items = [new OrderItem { Product = "Váy Midi", Qty = 1 }] },
            new DeletedOrderRecord { OrderId = "D2", Track = "T2", Platform = "Shopee", DeletedFrom = "Bảng chính", DeletedAt = "23/11/2026 09:00", Items = [new OrderItem { Product = "Áo Khoác", Qty = 1 }] }
        ]);
        del.Filters.DateTo = new DateTime(2026, 11, 21);
        Assert.Equal("D1", del.VisibleOrders.Single().OrderId);
        del.Filters.DateTo = null;
        del.Filters.ProductFilter = "khoac";
        Assert.Equal("D2", del.VisibleOrders.Single().OrderId);
    }

    [Fact]
    public void HomeProductPeriods_FilterByDayWeekMonth()
    {
        var now = new DateTime(2026, 11, 25, 12, 0, 0); // thứ Tư
        Order Mk(string id, string d) => new() { OrderId = id, Track = id, Platform = "Shopee", ReturnDate = d, Items = [new OrderItem { Product = "Áo", Qty = 1 }] };
        IReadOnlyList<Order> all = [Mk("a", "25/11/2026 08:00"), Mk("b", "23/11/2026 08:00"), Mk("c", "10/11/2026 08:00"), Mk("d", "31/10/2026 08:00")];
        Assert.Equal(["a"], HomeViewModel.FilterByPeriod(all, "day", now).Select(o => o.OrderId));
        Assert.Equal(["a", "b"], HomeViewModel.FilterByPeriod(all, "week", now).Select(o => o.OrderId)); // tuần bắt đầu thứ Hai 23/11
        Assert.Equal(["a", "b", "c"], HomeViewModel.FilterByPeriod(all, "month", now).Select(o => o.OrderId));
        Assert.Equal(["a", "b"], HomeViewModel.FilterByPeriod(all, "7d", now).Select(o => o.OrderId));
        Assert.Equal(["a", "b", "c", "d"], HomeViewModel.FilterByPeriod(all, "all", now).Select(o => o.OrderId));
    }

    [Fact]
    public void FindRow_MatchesByOrderIdTrackOrInternalId_AndHasRowReportsPresence()
    {
        var vm = new ReturnOrdersViewModel(new FakeDataService(() => Now));
        vm.LoadOrders(
        [
            new Order { Id = "guid-1", OrderId = "OD1", Track = "TA", ReturnTrack = "RA", Platform = "Shopee", OrderType = "Đơn hủy" },
            new Order { Id = "guid-2", OrderId = "OD2", Track = "TB", Platform = "Shopee", OrderType = "Đơn hủy" },
            new Order { Id = "guid-3", OrderId = "OD2", Track = "TC", Platform = "Shopee", OrderType = "Đơn hủy" }
        ], Now);
        Assert.True(vm.HasRow("OD1", "RA"));
        Assert.True(vm.HasRow("OD1", "SAI-MA"));          // mã vận đơn lệch nhưng mã đơn chỉ có một dòng
        Assert.False(vm.HasRow("OD2", "SAI-MA"));         // nhiều dòng cùng mã đơn: không đoán (quy tắc bất biến)
        Assert.True(vm.HasRow("guid-2", ""));             // mã nội bộ (từ tìm kiếm tổng)
        Assert.False(vm.HasRow("KHONG-CO", "TA"));
        Assert.True(vm.SelectOrder("OD2", "TC"));
        Assert.Equal("guid-3", vm.SelectedRow!.Source.Id);
    }

    [Fact]
    public void Paging_100PerPage_NavigationAndQuickJump()
    {
        var vm = new ReturnOrdersViewModel(new FakeDataService(() => Now));
        vm.LoadOrders(Enumerable.Range(1, 250).Select(i => new Order { OrderId = "P" + i, Track = "TP" + i, Platform = "Shopee", OrderType = "Đơn hủy" }).ToList(), Now);
        vm.SelectedSortOption = vm.SortOptions.Single(o => o.Key == "default");   // test phân trang: xếp theo STT cho dễ đối chiếu
        Assert.Equal(3, vm.TotalPages);
        Assert.Equal(100, vm.VisibleOrders.Count);
        Assert.Equal(250, vm.VisibleCount);
        Assert.True(vm.ShowPager);
        Assert.False(vm.CanGoPrev);
        vm.NextPageCommand.Execute(null);
        Assert.Equal(2, vm.CurrentPage);
        Assert.Equal("P101", vm.VisibleOrders[0].OrderId);
        vm.LastPageCommand.Execute(null);
        Assert.Equal(50, vm.VisibleOrders.Count);
        Assert.Equal("P201", vm.VisibleOrders[0].OrderId);
        Assert.False(vm.CanGoNext);
        vm.PageInput = "1"; vm.GoToPageInputCommand.Execute(null);
        Assert.Equal("P1", vm.VisibleOrders[0].OrderId);
        vm.PageInput = "99"; vm.GoToPageInputCommand.Execute(null);     // vượt quá: về trang cuối
        Assert.Equal(3, vm.CurrentPage);
        vm.PageInput = "abc"; vm.GoToPageInputCommand.Execute(null);    // nhập sai: giữ nguyên, ô trả về trang hiện tại
        Assert.Equal(3, vm.CurrentPage);
        Assert.Equal("3", vm.PageInput);
        // Lọc → về trang 1; xuất file lấy cả các trang.
        vm.SearchText = "P2";
        Assert.Equal(1, vm.CurrentPage);
        Assert.Equal(vm.VisibleCount, vm.FilteredOrders.Count);
        // Chọn đơn bằng lệnh (từ Trang chủ / tìm kiếm) tự nhảy tới đúng trang.
        // Chọn đơn tự xóa lọc về mặc định "Mới nạp" (dòng nạp sau lên đầu): P30 nằm ở trang 3.
        vm.ResetAllFiltersCommand.Execute(null);
        Assert.True(vm.SelectOrder("P30", "TP30"));
        Assert.Equal(3, vm.CurrentPage);
        Assert.Equal("P30", vm.SelectedRow!.OrderId);
        Assert.Contains(vm.SelectedRow, vm.VisibleOrders);
        // Ít hơn một trang: không hiện thanh chuyển trang.
        vm.SearchText = "P7";
        Assert.True(vm.VisibleCount <= 100);
        Assert.False(vm.ShowPager);
    }

    [Fact]
    public void ArchivedAndDeleted_PageBy100_WithQuickJumpAndRevealOnRightPage()
    {
        var provider = new FakeDataService(() => Now);
        var arc = new ArchivedOrdersViewModel(provider);
        arc.LoadOrders(Enumerable.Range(1, 230).Select(i => new Order { OrderId = "A" + i, Track = "TA" + i, Platform = "Shopee", RecvDate = "20/11/2026 10:00" }).ToList());
        Assert.Equal(3, arc.Pager.TotalPages);
        Assert.Equal(100, arc.VisibleOrders.Count);
        Assert.Equal(230, arc.VisibleCount);
        arc.Pager.NextPageCommand.Execute(null);
        Assert.Equal("A101", arc.VisibleOrders[0].OrderId);
        arc.Pager.PageInput = "3"; arc.Pager.GoToPageInputCommand.Execute(null);
        Assert.Equal(30, arc.VisibleOrders.Count);
        Assert.Equal(230, arc.Pager.All.Count);
        Assert.True(arc.SelectOrder("A150", "TA150"));
        Assert.Equal(2, arc.Pager.CurrentPage);
        Assert.Contains(arc.SelectedRow, arc.VisibleOrders);
        arc.SearchText = "A7";
        Assert.Equal(1, arc.Pager.CurrentPage);

        var del = new DeletedOrdersViewModel(provider);
        del.LoadOrders(Enumerable.Range(1, 120).Select(i => new DeletedOrderRecord { OrderId = "D" + i, Track = "TD" + i, Platform = "Shopee", DeletedFrom = "Bảng chính", DeletedAt = "20/11/2026 09:00" }).ToList());
        Assert.Equal(2, del.Pager.TotalPages);
        Assert.Equal(100, del.VisibleOrders.Count);
        Assert.True(del.SelectOrder("D110", "TD110"));
        Assert.Equal(2, del.Pager.CurrentPage);
        Assert.Equal("D110", del.SelectedRow!.OrderId);
        del.Pager.LastPageCommand.Execute(null);
        Assert.Equal(20, del.VisibleOrders.Count);
    }

    [Fact]
    public void Watchlist_PagesBy100()
    {
        var vm = new WatchlistViewModel();
        var many = Enumerable.Range(1, 140).Select(i => new Order { Id = "w" + i, OrderId = "W" + i, Track = "TW" + i, Platform = "Shopee", IsWatchlist = true, ReturnedAt = Now.AddHours(-i).ToString("dd/MM/yyyy HH:mm") }).ToList();
        vm.LoadOrders(many, [], Now);
        Assert.Equal(2, vm.Pager.TotalPages);
        Assert.Equal(100, vm.VisibleOrders.Count);
        Assert.Equal(140, vm.Pager.All.Count);
        vm.Pager.LastPageCommand.Execute(null);
        Assert.Equal(40, vm.VisibleOrders.Count);
        vm.SearchText = "W13";
        Assert.Equal(1, vm.Pager.CurrentPage);
        Assert.False(vm.Pager.ShowPager);
    }

    [Fact]
    public async Task FileImport_BacksUpTheDatabaseBeforeImporting()
    {
        var dir = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "QLHH_T038_" + Guid.NewGuid().ToString("N"));
        System.IO.Directory.CreateDirectory(dir);
        try
        {
            var db = System.IO.Path.Combine(dir, "data.db");
            QuanLyHangHoan.Data.AppDatabase.Initialize(db);
            var csv = System.IO.Path.Combine(dir, "khong-phai-file-don.csv");
            System.IO.File.WriteAllText(csv, "a,b\n1,2\n");
            var ctl = new QuanLyHangHoan.App.Services.RealFileImportController(db, () => new DateTime(2026, 11, 24, 12, 0, 0));
            await ctl.ImportAsync([csv], new QuanLyHangHoan.Core.Import.TikTokMapOptions(), QuanLyHangHoan.Core.Import.ImportProductMode.Supplement);
            var backups = System.IO.Directory.GetFiles(System.IO.Path.Combine(dir, "backups"), "data-*.db");
            Assert.Single(backups);                                   // đã có bản sao lưu ngay trước khi nạp
            Assert.True(new System.IO.FileInfo(backups[0]).Length > 0);
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            try { System.IO.Directory.Delete(dir, true); } catch { }
        }
    }
}