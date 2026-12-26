using System.Diagnostics;
using System.Windows;
using QuanLyHangHoan.App;
using QuanLyHangHoan.App.Services;
using QuanLyHangHoan.App.ViewModels;
using Xunit.Abstractions;

namespace QuanLyHangHoan.Tests.UiTests;

/// <summary>26/12/2026: chuyển tab con của "Hàng hoàn" bị đơ ~0,3 giây vì mỗi lần đổi tab bảng dựng lại toàn bộ dòng.
/// Chạy trên dữ liệu GIẢ cỡ dữ liệu thật (~5.600 đơn); đo từ lúc bấm tab tới khi bảng bố cục + vẽ xong.</summary>
public class T045TabSwitchPerfTests(ITestOutputHelper output)
{
    private static readonly DateTime Now = new(2026, 11, 24, 12, 0, 0);

    [Fact]
    public void Switching_return_tabs_is_fast_on_big_data()
    {
        var results = new List<(string Stage, double Ms)>();
        var shownFirstRows = new List<string>();
        WpfTestHost.Run(() =>
        {
            var d = new FakeDataService(clock: () => Now, enableMutableDemoStore: true);
            var vm = new MainViewModel(d, d, d, d, new FakeLegacyImporter(d.GetCurrentTime), isDemoMode: true,
                uiSettingsStore: new UiSettingsStore(null, true), dispatchToUi: a => a(), deferInitialLoad: false);
            var window = new MainWindow
            {
                DataContext = vm, Width = 1360, Height = 820, WindowStartupLocation = WindowStartupLocation.Manual,
                Left = -10000, Top = -10000, ShowInTaskbar = false, ShowActivated = false,
            };
            try
            {
                window.Show();
                WpfTestHost.PumpDispatcher();
                vm.ReturnsVm.LoadOrders(d.GetReturnOrders(5_600), Now);
                vm.NavigateByKey("returns");
                for (var i = 0; i < 3; i++) WpfTestHost.PumpDispatcher();

                var listAtStart = vm.ReturnsHub.Table.VisibleOrders;
                var stages = new[] { ReturnOrdersViewModel.StageIncoming, ReturnOrdersViewModel.StageWaiting, ReturnOrdersViewModel.StageReceived, ReturnOrdersViewModel.StageAll };
                for (var round = 0; round < 3; round++)
                    foreach (var s in stages)
                    {
                        var sw = Stopwatch.StartNew();
                        vm.ReturnsHub.Open(s, alt: false);
                        WpfTestHost.PumpDispatcher(window);   // bố cục + vẽ xong
                        sw.Stop();
                        if (round > 0) results.Add((s, sw.Elapsed.TotalMilliseconds));
                        // đúng dữ liệu: dòng đầu bảng phải thuộc đúng chặng vừa mở
                        var table = vm.ReturnsHub.Table;
                        Assert.Equal(table.FilteredOrders.Take(ReturnOrdersViewModel.PageSize).Select(r => r.Source.Id), table.VisibleOrders.Select(r => r.Source.Id));
                        Assert.Same(listAtStart, table.VisibleOrders);   // cùng một danh sách: bảng tái dùng dòng thay vì dựng lại
                        shownFirstRows.Add(s + ":" + (table.VisibleOrders.FirstOrDefault()?.Source.Id ?? "-"));
                    }
            }
            finally { window.Close(); }
        });
        foreach (var g in results.GroupBy(r => r.Stage))
            output.WriteLine($"{g.Key,-12} trung bình {g.Average(x => x.Ms):F0} ms, lớn nhất {g.Max(x => x.Ms):F0} ms");
        // Thời gian chỉ ghi lại (máy tải nặng khi chạy cả bộ test nên không dùng làm điều kiện đỗ/trượt); sau sửa ~150 ms, trước ~415 ms.
        Assert.True(results.Average(r => r.Ms) < 1500, "chuyển tab con quá chậm: trung bình " + results.Average(r => r.Ms).ToString("F0") + " ms");
    }
}
