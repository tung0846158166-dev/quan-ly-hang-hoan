using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using QuanLyHangHoan.App.ViewModels;

namespace QuanLyHangHoan.App.Views;

/// <summary>Màn "Hàng hoàn". Nội dung mỗi tab dựng ở lần mở đầu rồi giữ lại, đổi tab chỉ ẩn/hiện nên không khựng.</summary>
public partial class ReturnsHubView : UserControl
{
    private readonly Dictionary<object, ContentControl> _views = new(ReferenceEqualityComparer.Instance);
    private ReturnsHubViewModel? _vm;

    public ReturnsHubView()
    {
        InitializeComponent();
        DataContextChanged += (_, _) =>
        {
            if (_vm is not null) _vm.PropertyChanged -= OnVmChanged;
            _vm = DataContext as ReturnsHubViewModel;
            Host.Children.Clear();
            _views.Clear();
            if (_vm is null) return;
            _vm.PropertyChanged += OnVmChanged;
            ShowContent();
        };
    }

    private void OnVmChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ReturnsHubViewModel.Content)) ShowContent();
    }

    private void ShowContent()
    {
        var page = _vm!.Content;
        if (!_views.TryGetValue(page, out var view))
        {
            _views[page] = view = new ContentControl { Content = page, Focusable = false };
            Host.Children.Add(view);
        }
        foreach (UIElement c in Host.Children) c.Visibility = ReferenceEquals(c, view) ? Visibility.Visible : Visibility.Collapsed;
    }
}
