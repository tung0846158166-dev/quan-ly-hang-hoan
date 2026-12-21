using System.Windows;
using System.Windows.Controls;
using QuanLyHangHoan.App.ViewModels;

namespace QuanLyHangHoan.App.Controls;

/// <summary>Xếp menu bên trái: các mục chính từ trên xuống, nhóm từ mục có <see cref="NavigationItem.HasTopGap"/> trở đi nằm sát đáy.</summary>
public sealed class MenuPanel : Panel
{
    protected override Size MeasureOverride(Size available)
    {
        double w = 0, h = 0;
        foreach (UIElement c in InternalChildren)
        {
            c.Measure(new Size(available.Width, double.PositiveInfinity));
            w = Math.Max(w, c.DesiredSize.Width);
            h += c.DesiredSize.Height;
        }
        return new Size(double.IsInfinity(available.Width) ? w : available.Width, h);
    }

    protected override Size ArrangeOverride(Size final)
    {
        var spare = Math.Max(0, final.Height - InternalChildren.Cast<UIElement>().Sum(c => c.DesiredSize.Height));
        double y = 0;
        foreach (UIElement c in InternalChildren)
        {
            if (spare > 0 && (c as FrameworkElement)?.DataContext is NavigationItem { HasTopGap: true }) { y += spare; spare = 0; }
            c.Arrange(new Rect(0, y, final.Width, c.DesiredSize.Height));
            y += c.DesiredSize.Height;
        }
        return final;
    }
}
