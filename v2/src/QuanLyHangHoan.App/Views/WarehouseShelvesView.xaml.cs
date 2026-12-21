using System.Windows.Controls;

namespace QuanLyHangHoan.App.Views;

public partial class WarehouseShelvesView : UserControl
{
    public WarehouseShelvesView() => InitializeComponent();

    // quét xong nhảy sang ô số, bỏ xong quay về ô quét: làm liên tục không cần chuột
    private void OnScanKey(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == System.Windows.Input.Key.Return && DataContext is ViewModels.WarehouseViewModel vm && vm.OpenScannedShelf()) AddBox.Focus();
    }

    // bấm dòng mã chính: mở / đóng danh sách mã phụ
    private void OnShelfClick(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        var at = e.OriginalSource as System.Windows.DependencyObject;
        while (at is not null and not DataGridRow and not Button) at = at is System.Windows.Media.Visual ? System.Windows.Media.VisualTreeHelper.GetParent(at) : System.Windows.LogicalTreeHelper.GetParent(at);
        if (at is DataGridRow { Item: ViewModels.ShelfLine { IsHeader: true } line } && DataContext is ViewModels.WarehouseViewModel vm) vm.ToggleShelfGroup(line.Group);
    }

    private void OnAddKey(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key != System.Windows.Input.Key.Return || DataContext is not ViewModels.WarehouseViewModel vm) return;
        vm.FillShelfCommand.Execute(null);
        if (vm.ShelfAdd.Length == 0) ScanBox.Focus();
    }
}
