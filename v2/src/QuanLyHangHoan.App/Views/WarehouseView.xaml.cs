using System.Windows.Controls;

namespace QuanLyHangHoan.App.Views;

public partial class WarehouseView : UserControl
{
    public WarehouseView()
    {
        InitializeComponent();
        // màn được giữ sẵn (ẩn đi chứ không hủy) nên theo dõi việc hiện/ẩn, không chỉ Loaded/Unloaded
        IsVisibleChanged += (_, e) => (DataContext as ViewModels.WarehouseViewModel)?.SetShown((bool)e.NewValue);
    }
}
