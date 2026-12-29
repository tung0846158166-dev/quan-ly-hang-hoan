using System.Windows;
using System.Windows.Input;
using QuanLyHangHoan.App.ViewModels;

namespace QuanLyHangHoan.App.Views;

/// <summary>Chọn / sửa sản phẩm của đơn (logic ở <see cref="ItemEditViewModel"/>).</summary>
public partial class ItemEditWindow : Window
{
    private readonly ItemEditViewModel _vm;

    public ItemEditWindow(ItemEditViewModel vm)
    {
        InitializeComponent();
        DataContext = _vm = vm;
        Loaded += (_, _) => MoveFocus(new TraversalRequest(FocusNavigationDirection.First));
        Closing += (_, e) => e.Cancel = _vm.IsBusy;   // đang lưu thì chờ xong, khỏi không biết đã lưu chưa
    }

    private async void Save_Click(object sender, RoutedEventArgs e)
    {
        SaveButton.IsEnabled = false;
        var ok = await _vm.SaveAsync();
        SaveButton.IsEnabled = true;
        if (ok) Close();
    }
}
