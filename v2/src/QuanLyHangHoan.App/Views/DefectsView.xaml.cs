using System.Windows.Controls;
using System.Windows.Input;
using QuanLyHangHoan.App.ViewModels;

namespace QuanLyHangHoan.App.Views;

public partial class DefectsView : UserControl
{
    public DefectsView()
    {
        InitializeComponent();
        // trang được dựng sẵn ngầm: chỉ lấy tiêu điểm khi THẬT SỰ hiện ra, không cướp ô đang gõ ở trang khác
        IsVisibleChanged += (_, e) => { if (e.NewValue is true) Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Input, () => { if (IsVisible) SearchBox.Focus(); }); };
    }

    private void Grid_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (DataContext is DefectsViewModel vm) vm.OpenDetailCommand.Execute(vm.SelectedRow);
    }
}
