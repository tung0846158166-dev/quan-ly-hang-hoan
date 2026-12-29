using QuanLyHangHoan.App.ViewModels;
using QuanLyHangHoan.App.Views;
using QuanLyHangHoan.Core.Models;
using QuanLyHangHoan.Core.Stats;

namespace QuanLyHangHoan.Tests.UiTests;

public sealed class ItemEditWindowTests
{
    [Fact]
    public void Window_keeps_typed_color_when_the_product_changes_and_draws_every_line()
    {
        var catalog = ProductCatalog.Build(new[] { new Order { Id = "k", Items = { new OrderItem { Product = "Áo Giả Hai Màu", Color = "Đen", Size = "M", Qty = 1 }, new OrderItem { Product = "Áo Giả Hai Màu", Color = "Nâu", Size = "L", Qty = 1 } } } });
        WpfTestHost.Run(() =>
        {
            var vm = new ItemEditViewModel(new Order { Id = "o", OrderId = "NS-9", Items = { new OrderItem { Product = "Áo Giả Hai Màu", Color = "Đen", Size = "M", Qty = 1 }, new OrderItem { Product = "", Qty = 1 } } }, catalog, new FakeEditBase());
            var win = new ItemEditWindow(vm) { ShowInTaskbar = false };
            win.Show();
            WpfTestHost.PumpDispatcher();
            vm.Rows[0].Product = "Hàng khác hẳn";
            WpfTestHost.PumpDispatcher();
            Assert.Equal(("Đen", "M"), (vm.Rows[0].Color, vm.Rows[0].Size));
            Assert.True(win.ActualHeight > 250);
            win.Close();
        });
    }
}
