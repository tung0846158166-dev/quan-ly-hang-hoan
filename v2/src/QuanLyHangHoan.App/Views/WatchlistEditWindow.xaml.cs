using System.Windows;
using System.Windows.Input;

namespace QuanLyHangHoan.App.Views;

public partial class WatchlistEditWindow : Window
{
    public WatchlistEditWindow(string orderId, string tracking, bool currentWatchlist, string currentReason)
    {
        InitializeComponent();
        OrderInfoText.Text = $"Mã đơn: {orderId}  •  MVĐ: {tracking}";
        WatchlistCheck.IsChecked = true;   // bấm Xác nhận = theo dõi
        if (currentWatchlist) { UnwatchButton.Visibility = Visibility.Visible; SaveButton.Content = "Lưu lý do"; }
        ReasonInput.Text = currentReason ?? string.Empty;
    }

    public bool IsWatchlist => WatchlistCheck.IsChecked == true;
    public string WatchlistReason => ReasonInput.Text ?? string.Empty;

    private void SaveButton_Click(object sender, RoutedEventArgs e) => DialogResult = true;

    private void UnwatchButton_Click(object sender, RoutedEventArgs e) { WatchlistCheck.IsChecked = false; DialogResult = true; }

    private void CancelButton_Click(object sender, RoutedEventArgs e) => DialogResult = false;

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            DialogResult = false;
            e.Handled = true;
        }
    }
}
