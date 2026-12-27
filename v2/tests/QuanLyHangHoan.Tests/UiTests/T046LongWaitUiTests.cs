using System.IO;
using System.Windows;
using QuanLyHangHoan.App.Services;
using QuanLyHangHoan.App.ViewModels;
using QuanLyHangHoan.App.Views;
using QuanLyHangHoan.Core.Models;

namespace QuanLyHangHoan.Tests.UiTests;

/// <summary>27/12/2026: dải báo + nút của "Nghi thất lạc", "Đơn hủy cũ" dựng được trên màn thật. Dữ liệu GIẢ. Đặt QLHH_SHOTS=thư mục để lưu ảnh.</summary>
public sealed class T046LongWaitUiTests
{
    private static readonly DateTime Now = new(2026, 12, 27, 10, 0, 0);

    [Fact]
    public void Long_wait_filters_render_with_strip_and_rows() => WpfTestHost.Run(() =>
    {
        var vm = new ReturnOrdersViewModel(new FakeDataService(() => Now), ReturnTableScope.Returns, loadInitialData: false) { Stage = ReturnOrdersViewModel.StageWaiting };
        vm.LoadOrders(Enumerable.Range(1, 6).Select(i => new Order
        {
            Id = "f" + i, OrderId = "GIA00" + i, Track = "SPXVN0GIA" + i, Platform = "Shopee", OrderType = i <= 3 ? "Trả hàng/Hoàn tiền" : "Đơn hủy", Status = "Chưa trả",
            ReturnDate = Now.AddDays(-20 - i).ToString("dd/MM/yyyy HH:mm"), ReturnedAt = i <= 3 ? Now.AddDays(-9 - i).ToString("dd/MM/yyyy HH:mm") : "",
            Items = { new OrderItem { Product = "Áo thử", Color = "Đen", Size = "M", Qty = 1 } },
        }).ToList(), Now);
        var view = new ReturnOrdersView { DataContext = vm };
        var win = new Window { Width = 1366, Height = 768, Content = view, ShowInTaskbar = false, WindowStartupLocation = WindowStartupLocation.Manual, Left = -4000, Top = 0 };
        win.SetResourceReference(System.Windows.Controls.Control.BackgroundProperty, "PageBackgroundBrush");
        win.Show();
        foreach (var f in new[] { ReturnOrdersViewModel.SuspectLostFilter, ReturnOrdersViewModel.OldCancelFilter })
        {
            vm.StatusFilter = f;
            WpfTestHost.PumpDispatcher(win);
            Assert.Equal(3, vm.FilteredOrders.Count);
            Assert.True(vm.ShowLongWaitStrip);
            if (Environment.GetEnvironmentVariable("QLHH_SHOTS") is { Length: > 0 } dir) WpfTestHost.SaveWindowPng(win, Path.Combine(dir, f + ".png"));
        }
        // Cần khiếu nại: cột "Hạn khiếu nại" chỉ hiện ở lọc này
        var column = (System.Windows.Controls.DataGridTextColumn)view.FindName("ClaimColumn");
        Assert.Equal(Visibility.Collapsed, column.Visibility);
        vm.StatusFilter = ReturnOrdersViewModel.NeedClaimFilter;
        vm.SelectedRow = vm.FilteredOrders[0];
        WpfTestHost.PumpDispatcher(win);
        Assert.Equal(3, vm.FilteredOrders.Count);
        Assert.Equal(Visibility.Visible, column.Visibility);
        if (Environment.GetEnvironmentVariable("QLHH_SHOTS") is { Length: > 0 } dir2) WpfTestHost.SaveWindowPng(win, Path.Combine(dir2, "claim.png"));
    });

    [Fact]
    public void Product_panel_lists_reasons_above_color_and_size()
    {
        var d = new FakeDataService(clock: () => new DateTime(2026, 11, 24, 12, 0, 0), enableMutableDemoStore: true);
        var vm = new StatisticsViewModel(d, d);   // tạo ngoài luồng giao diện: tính ngay, không tính nền
        vm.SelectedProduct = vm.ProductRows.First(p => p.TopReason != "—");
        Assert.True(vm.HasReasons);
        WpfTestHost.Run(() =>
        {
        var win = new Window { Width = 1366, Height = 1500, Content = new StatisticsView { DataContext = vm }, ShowInTaskbar = false, WindowStartupLocation = WindowStartupLocation.Manual, Left = -4000, Top = 0 };
        win.Show();
        WpfTestHost.PumpDispatcher(win);
        if (Environment.GetEnvironmentVariable("QLHH_SHOTS") is { Length: > 0 } dir) WpfTestHost.SaveWindowPng(win, Path.Combine(dir, "reasons.png"));
        });
    }
}
