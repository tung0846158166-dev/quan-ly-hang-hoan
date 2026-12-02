using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace QuanLyHangHoan.App.Views;

public partial class StatisticsView : UserControl
{
    public StatisticsView()
    {
        InitializeComponent();
        // 02/12/2026 (chủ dự án: con lăn lag/đơ): bảng con (sản phẩm, theo sàn, loại đơn...) nuốt con lăn
        // kể cả khi chính nó không cuộn được nữa -> trang đứng im. Bảng con hết chỗ cuộn thì cuộn cả trang.
        PreviewMouseWheel += OnPreviewMouseWheel;
    }

    private void OnPreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        var inner = FindInnerScroller(e.OriginalSource as DependencyObject);
        if (inner is not null)
        {
            var canUp = inner.VerticalOffset > 0;
            var canDown = inner.VerticalOffset < inner.ScrollableHeight;
            if ((e.Delta > 0 && canUp) || (e.Delta < 0 && canDown)) return;   // bảng con còn cuộn được: để nó cuộn
        }
        PageScroll.ScrollToVerticalOffset(PageScroll.VerticalOffset - e.Delta);
        e.Handled = true;
    }

    /// <summary>ScrollViewer gần nhất dưới con trỏ, nằm BÊN TRONG trang (không phải chính PageScroll).</summary>
    private ScrollViewer? FindInnerScroller(DependencyObject? d)
    {
        while (d is not null && !ReferenceEquals(d, PageScroll))
        {
            if (d is ScrollViewer sv) return sv;
            d = d is Visual or System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d);
        }
        return null;
    }
}
