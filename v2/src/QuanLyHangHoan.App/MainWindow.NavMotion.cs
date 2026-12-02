using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using QuanLyHangHoan.App.ViewModels;

namespace QuanLyHangHoan.App;

/// <summary>
/// Chuyển động thanh menu theo video mẫu (xem chậm 01/12/2026):
/// (1) rê chuột trên mục: đốm sáng tròn mờ đi theo con trỏ trong viên thuốc;
/// (2) thanh thu gọn: phóng to kiểu Dock — biểu tượng dưới chuột to nhất, hai bên to dần theo khoảng cách;
/// (3) mở rộng: chữ hiện dần LẦN LƯỢT từ trên xuống (đầu thanh -> các mục -> thẻ tiến độ -> hồ sơ).
/// </summary>
public partial class MainWindow
{
    private const double DockMaxScale = 1.38;
    private const double DockReach = 70;   // px: khoảng ảnh hưởng của con trỏ tới các biểu tượng bên cạnh

    private void InitNavMotion()
    {
        NavList.PreviewMouseMove += OnNavMouseMove;
        NavList.MouseLeave += (_, _) => ResetDock(animate: true);
        Loaded += (_, _) => { if (DataContext is MainViewModel vm) vm.PropertyChanged += OnNavMotionVmChanged; };
    }

    private void OnNavMotionVmChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(MainViewModel.IsSidebarExpanded) || sender is not MainViewModel vm) return;
        ResetDock(animate: false);
        // 02/12/2026: chủ dự án bỏ hiệu ứng chữ hiện lần lượt từ trên xuống khi mở rộng
    }

    private IEnumerable<(Button Btn, ContentPresenter Item)> NavButtons()
    {
        foreach (var item in NavList.Items)
        {
            if (NavList.ItemContainerGenerator.ContainerFromItem(item) is not ContentPresenter cp) continue;
            if (cp.ContentTemplate?.FindName("NavBtn", cp) is Button b && b.IsVisible) yield return (b, cp);
        }
    }

    private static T? Part<T>(Control c, string name) where T : class => c.Template?.FindName(name, c) as T;

    private void OnNavMouseMove(object sender, MouseEventArgs e)
    {
        var expanded = (DataContext as MainViewModel)?.IsSidebarExpanded == true;
        var mouseY = e.GetPosition(NavList).Y;
        foreach (var (btn, _) in NavButtons())
        {
            // (1) đốm sáng theo con trỏ
            if (btn.IsMouseOver && Part<FrameworkElement>(btn, "Spot") is { } spot)
            {
                var p = e.GetPosition(btn);
                if (spot.RenderTransform is not TranslateTransform tt || tt.IsFrozen) { tt = new TranslateTransform(); spot.RenderTransform = tt; }
                tt.X = p.X - spot.Width / 2;
                tt.Y = p.Y - spot.Height / 2;
            }
            // (2) Dock khi thu gọn
            if (!expanded && Part<FrameworkElement>(btn, "Content") is { } content)
            {
                var center = btn.TranslatePoint(new Point(0, btn.ActualHeight / 2), NavList).Y;
                var d = Math.Abs(center - mouseY);
                var s = 1 + (DockMaxScale - 1) * Math.Max(0, 1 - d / DockReach);
                SetScale(content, s, animate: false);
            }
        }
    }

    private void ResetDock(bool animate)
    {
        foreach (var (btn, _) in NavButtons())
            if (Part<FrameworkElement>(btn, "Content") is { } content) SetScale(content, 1, animate);
    }

    private static void SetScale(FrameworkElement el, double s, bool animate)
    {
        if (el.RenderTransform is not ScaleTransform st || st.IsFrozen) { st = new ScaleTransform(1, 1); el.RenderTransform = st; el.RenderTransformOrigin = new Point(0.5, 0.5); }
        if (animate)
        {
            var a = new DoubleAnimation(s, TimeSpan.FromMilliseconds(220)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } };
            st.BeginAnimation(ScaleTransform.ScaleXProperty, a);
            st.BeginAnimation(ScaleTransform.ScaleYProperty, a);
        }
        else
        {
            st.BeginAnimation(ScaleTransform.ScaleXProperty, null);
            st.BeginAnimation(ScaleTransform.ScaleYProperty, null);
            st.ScaleX = st.ScaleY = s;
        }
    }

    // (3) mở rộng: chữ hiện dần lần lượt từ trên xuống
    private void PlayExpandStagger()
    {
        var order = new List<FrameworkElement> { SbHeaderText };
        foreach (var (_, cp) in NavButtons())
            if (cp.ContentTemplate?.FindName("NavTitle", cp) is FrameworkElement t) order.Add(t);
        order.Add(SbCardText);
        order.Add(SbProfileText);
        var i = 0;
        foreach (var el in order)
        {
            var begin = TimeSpan.FromMilliseconds(90 + i * 22);
            var dur = new Duration(TimeSpan.FromMilliseconds(260));
            if (el.RenderTransform is not TranslateTransform tt || tt.IsFrozen) { tt = new TranslateTransform(); el.RenderTransform = tt; }
            el.Opacity = 0;
            el.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, dur) { BeginTime = begin });
            tt.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(-10, 0, dur) { BeginTime = begin, EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
            i++;
        }
    }
}
