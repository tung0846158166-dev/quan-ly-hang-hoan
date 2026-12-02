using System.Windows;
using System.Windows.Input;

namespace QuanLyHangHoan.App.Views;

public partial class OrderDetailWindow : Window
{
    public OrderDetailWindow()
    {
        InitializeComponent();
        OwnerFocus.ReturnToOwnerOnClose(this);   // đóng thì quay về cửa sổ cha, không nhảy sang phần mềm khác
        Deactivated += OnDeactivated;
    }

    /// <summary>
    /// 02/12/2026 (chủ dự án): bấm ra ngoài vào cửa sổ chính của app thì tự đóng bảng chi tiết.
    /// Không đóng khi đang mở cửa sổ con của chính bảng này (xem ảnh, sửa...) hoặc khi chuyển sang phần mềm khác.
    /// </summary>
    private void OnDeactivated(object? sender, EventArgs e)
    {
        Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Input, () =>
        {
            if (!IsLoaded || IsActive) return;
            if (OwnedWindows.Count > 0) return;
            if (Owner is { IsActive: true }) Close();
        });
    }

    private void CloseButton_Click(object sender, RoutedEventArgs e) => Close();

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            Close();
            e.Handled = true;
        }
    }
}
