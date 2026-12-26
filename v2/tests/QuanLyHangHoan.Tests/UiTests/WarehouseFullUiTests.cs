using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using QuanLyHangHoan.App.ViewModels;
using QuanLyHangHoan.App.Views;
using QuanLyHangHoan.Core.Stock;
using QuanLyHangHoan.Data;

namespace QuanLyHangHoan.Tests.UiTests;

/// <summary>27/12/2026: phần sổ kho mới chỉ hiện khi bật "Hiện đầy đủ tính năng kho". Dữ liệu bịa.</summary>
public sealed class WarehouseFullUiTests
{
    private static readonly DateTime Now = new(2026, 12, 27, 9, 0, 0);

    private static IEnumerable<string> Texts(DependencyObject root)
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is UIElement { IsVisible: false }) continue;
            if (child is TextBlock t) yield return t.Text;
            foreach (var x in Texts(child)) yield return x;
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void New_parts_show_only_when_switched_on(bool full) => WpfTestHost.Run(() =>
    {
        var folder = Directory.CreateTempSubdirectory("qlhh-khoui").FullName;
        try
        {
            var store = new StockStore(Path.Combine(folder, "stock.db")) { Who = "Bạn A" };
            store.SaveSkus([new("ALFA", "ALFA_Nau_M", "Nâu", "M", "Áo Demo/ ALFA"), new("ALFA", "ALFA_Nau_L", "Nâu", "L", "Áo Demo/ ALFA")], Now);
            store.CountShelf("sku:ALFA_Nau_M", 5, Now);
            store.AddShelf("sku:ALFA_Nau_L");
            var vm = new WarehouseViewModel(store, null, () => [], () => Now.AddHours(1), _ => { }, isDemo: false) { ShowAll = full };
            vm.LoadOrders([], []);
            vm.SetShown(true);
            var window = new Window { Width = 1280, Height = 760, Content = new WarehouseView { DataContext = vm }, ShowInTaskbar = false, WindowStartupLocation = WindowStartupLocation.Manual, Left = -4000 };
            window.Show();
            var shots = Environment.GetEnvironmentVariable("QLHH_SHOTS");
            var seen = new Dictionary<string, List<string>>();
            foreach (var tab in full ? new[] { "shelves", "history", "out" } : ["shelves", "history"])
            {
                vm.OpenTabCommand.Execute(tab);
                if (tab == "shelves") vm.SelectedShelf = vm.ShelfRows.First(r => r.Code == "K-01");
                WpfTestHost.PumpDispatcher(window);
                seen[tab] = Texts(window).ToList();
                if (shots is not null) WpfTestHost.SaveWindowPng(window, Path.Combine(shots, $"kho-{(full ? "bat" : "tat")}-{tab}.png"));
            }
            Assert.Equal(full, seen["shelves"].Contains("Xuất kho"));
            Assert.Equal(full, seen["shelves"].Contains("Người làm"));
            Assert.Equal(full, seen["shelves"].Any(t => t.StartsWith("Đã đếm 1/2 kệ")));
            Assert.Equal(full, seen["shelves"].Any(t => t.StartsWith("Đếm lần cuối")));
            Assert.Equal(full, seen["history"].Any(t => t.EndsWith("Bạn A")));
        }
        finally { Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); try { Directory.Delete(folder, true); } catch (IOException) { } }
    });
}
