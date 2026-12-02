using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using QuanLyHangHoan.App.ViewModels;

namespace QuanLyHangHoan.App;

/// <summary>
/// Khối trắng chỉ báo mục menu đang chọn (01/12/2026, theo chuyển động của mẫu "Glassy Sidebar" chủ dự án gửi):
/// đổi mục thì khối TRƯỢT tới mục mới theo 2 pha kiểu giọt nước — kéo giãn về phía mục mới rồi co lại, có nảy nhẹ.
/// Thu gọn: hình tròn; mở rộng: "lưỡi" trắng nối liền cột trắng bên phải (có 2 góc lượn vào).
/// Chỉ dùng dịch chuyển / kích thước / độ mờ (card đồ họa vẽ), không tốn CPU.
/// </summary>
public partial class MainWindow
{
    private MainViewModel? _navVm;
    private bool _navIndicatorPlaced;
    private double _navTop, _navHeight;

    private void InitNavIndicator()
    {
        // tấm nội dung: bo góc thật (cắt cả phần con vẽ tràn góc)
        ContentPanel.SizeChanged += (_, _) => ContentPanel.Clip = new RectangleGeometry(new Rect(0, 0, ContentPanel.ActualWidth, ContentPanel.ActualHeight), 24, 24);
        DataContextChanged += (_, _) => AttachNavIndicator();
        Loaded += (_, _) => { AttachNavIndicator(); QueueNavIndicator(animate: false); };
        NavList.SizeChanged += (_, _) => QueueNavIndicator(animate: false);
        NavScroll.ScrollChanged += (_, _) => { if (_navIndicatorPlaced) QueueNavIndicator(animate: false); };
        SidebarShell.SizeChanged += (_, _) => QueueNavIndicator(animate: false);
    }

    private void AttachNavIndicator()
    {
        if (_navVm is not null) _navVm.PropertyChanged -= OnNavVmChanged;
        _navVm = DataContext as MainViewModel;
        if (_navVm is not null) _navVm.PropertyChanged += OnNavVmChanged;
    }

    private void OnNavVmChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(MainViewModel.SelectedNavigation))
        {
            // đặt mốc NGAY (trước khi trang mới được dựng): trang mới chờ giọt trắng chạy xong
            QueueNavIndicator(animate: true);
        }
        else if (e.PropertyName is nameof(MainViewModel.IsSidebarExpanded)) { AnimateSidebar(_navVm!.IsSidebarExpanded); QueueNavIndicator(animate: false); }
    }

    // Mở/thu thanh menu KHÔNG giật: trong lúc chuyển động tấm nội dung chỉ TRƯỢT (card đồ họa vẽ), không tính lại bố cục mỗi khung;
    // tới nơi mới đặt lề thật một lần.
    private const double SidebarCollapsedW = 76, SidebarExpandedW = 244;
    private void AnimateSidebar(bool expanded)
    {
        var dx = SidebarExpandedW - SidebarCollapsedW;
        var dur = new Duration(TimeSpan.FromMilliseconds(220));
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        if (ContentPanel.RenderTransform is not TranslateTransform tt || tt.IsFrozen) { tt = new TranslateTransform(); ContentPanel.RenderTransform = tt; }
        var shellAnim = new DoubleAnimation(expanded ? SidebarExpandedW : SidebarCollapsedW, dur) { EasingFunction = ease };
        if (expanded)
        {
            var slide = new DoubleAnimation(0, dx, dur) { EasingFunction = ease };
            slide.Completed += (_, _) =>
            {
                if (_navVm?.IsSidebarExpanded != true) return;
                tt.BeginAnimation(TranslateTransform.XProperty, null); tt.X = 0;
                ContentPanel.Margin = new Thickness(dx, 10, 10, 10);   // tính lại bố cục MỘT lần
            };
            tt.BeginAnimation(TranslateTransform.XProperty, slide);
        }
        else
        {
            ContentPanel.Margin = new Thickness(0, 10, 10, 10);       // tính lại bố cục MỘT lần, rồi trượt về
            tt.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(dx, 0, dur) { EasingFunction = ease });
        }
        SidebarShell.BeginAnimation(WidthProperty, shellAnim);
    }

    private void QueueNavIndicator(bool animate) =>
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () => PlaceNavIndicator(animate));

    private Button? SelectedNavButton()
    {
        if (_navVm?.SelectedNavigation is not { } item) return null;
        if (NavList.ItemContainerGenerator.ContainerFromItem(item) is not ContentPresenter cp) return null;
        cp.ApplyTemplate();
        return cp.ContentTemplate?.FindName("NavBtn", cp) as Button;
    }

    private void PlaceNavIndicator(bool animate)
    {
        var btn = SelectedNavButton();
        if (btn is null || !btn.IsVisible || btn.ActualHeight <= 0)
        {
            NavIndicator.BeginAnimation(OpacityProperty, null);
            NavIndicator.Opacity = 0;
            return;
        }
        var expanded = _navVm?.IsSidebarExpanded == true;
        var p = btn.TranslatePoint(new Point(0, 0), NavIndicatorCanvas);
        double left, width, top, height;
        if (expanded)
        {
            left = p.X;
            width = Math.Max(0, NavIndicatorCanvas.ActualWidth - p.X);
            top = p.Y - 2;
            height = btn.ActualHeight + 4;
            NavIndicatorBody.CornerRadius = new CornerRadius(20, 0, 0, 20);
        }
        else
        {
            // thu gọn (ảnh 38): vẫn là "lưỡi" nối vào tấm nội dung, đầu trái bo tròn quanh biểu tượng
            var size = Math.Min(44, Math.Max(btn.ActualHeight + 4, 36));
            left = p.X + (btn.ActualWidth - size) / 2;
            width = Math.Max(0, NavIndicatorCanvas.ActualWidth - left);
            top = p.Y + (btn.ActualHeight - size) / 2;
            height = size;
            NavIndicatorBody.CornerRadius = new CornerRadius(size / 2, 0, 0, size / 2);
        }
        NavFilletTop.Visibility = NavFilletBottom.Visibility = Visibility.Visible;
        // ảnh 39: lưỡi nằm sát mép trên tấm nội dung thì góc lượn phía trên đè vào góc bo của tấm -> lộ mẩu thừa; khi đó bỏ góc lượn trên
        var yInPanel = NavIndicatorCanvas.TranslatePoint(new Point(0, top), ContentPanel).Y;
        if (yInPanel - 12 < 26) NavFilletTop.Visibility = Visibility.Collapsed;
        NavIndicator.BeginAnimation(Canvas.LeftProperty, null);
        NavIndicator.BeginAnimation(WidthProperty, null);
        Canvas.SetLeft(NavIndicator, left);
        NavIndicator.Width = width;

        if (!animate || !_navIndicatorPlaced || !PageHostAnimationsOn())
        {
            NavIndicator.BeginAnimation(Canvas.TopProperty, null);
            NavIndicator.BeginAnimation(HeightProperty, null);
            Canvas.SetTop(NavIndicator, top);
            NavIndicator.Height = height;
            _navTop = top; _navHeight = height;
            if (!_navIndicatorPlaced || NavIndicator.Opacity < 1)
                NavIndicator.BeginAnimation(OpacityProperty, new DoubleAnimation(1, TimeSpan.FromMilliseconds(200)));
            _navIndicatorPlaced = true;
            return;
        }

        // Giọt trắng TRƯỢT liên tục từ hàng cũ tới hàng mới (như mẫu xem chậm): giữa đường phình cao ~1,5 lần và lệch sát mép trái,
        // tới nơi thì thu về đúng viên thuốc. Thời gian theo quãng đường (đi xa lâu hơn chút, nhưng không quá 0,55 s).
        var distance = Math.Abs(top - _navTop);
        var total = TimeSpan.FromMilliseconds(Math.Clamp(240 + distance * 0.5, 280, 380));
        var mid = TimeSpan.FromTicks(total.Ticks / 2);
        var move = new CubicEase { EasingMode = EasingMode.EaseInOut };
        var swellIn = new SineEase { EasingMode = EasingMode.EaseOut };
        var swellOut = new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.3 };
        var swellH = Math.Max(height, _navHeight) * 1.5;
        var midCenter = (_navTop + _navHeight / 2 + top + height / 2) / 2;

        var topAnim = new DoubleAnimationUsingKeyFrames();
        topAnim.KeyFrames.Add(new EasingDoubleKeyFrame(midCenter - swellH / 2, KeyTime.FromTimeSpan(mid), move));
        topAnim.KeyFrames.Add(new EasingDoubleKeyFrame(top, KeyTime.FromTimeSpan(total), swellOut));
        var heightAnim = new DoubleAnimationUsingKeyFrames();
        heightAnim.KeyFrames.Add(new EasingDoubleKeyFrame(swellH, KeyTime.FromTimeSpan(mid), swellIn));
        heightAnim.KeyFrames.Add(new EasingDoubleKeyFrame(height, KeyTime.FromTimeSpan(total), swellOut));
        NavIndicator.BeginAnimation(Canvas.TopProperty, topAnim);
        NavIndicator.BeginAnimation(HeightProperty, heightAnim);
        {
            var leftAnim = new DoubleAnimationUsingKeyFrames();
            leftAnim.KeyFrames.Add(new EasingDoubleKeyFrame(0, KeyTime.FromTimeSpan(mid), swellIn));
            leftAnim.KeyFrames.Add(new EasingDoubleKeyFrame(left, KeyTime.FromTimeSpan(total), swellOut));
            var widthAnim = new DoubleAnimationUsingKeyFrames();
            widthAnim.KeyFrames.Add(new EasingDoubleKeyFrame(left + width, KeyTime.FromTimeSpan(mid), swellIn));
            widthAnim.KeyFrames.Add(new EasingDoubleKeyFrame(width, KeyTime.FromTimeSpan(total), swellOut));
            NavIndicator.BeginAnimation(Canvas.LeftProperty, leftAnim);
            NavIndicator.BeginAnimation(WidthProperty, widthAnim);
        }
        _navTop = top; _navHeight = height;
        StartInkTracking(total);
    }

    // Hàng nào giọt trắng đang phủ thì chữ tạm đổi màu tối (đọc được trên nền trắng, như mẫu); hết chuyển động thì trả về như cũ.
    private DateTime _inkUntil;
    private bool _inkHooked;
    private void StartInkTracking(TimeSpan total)
    {
        _inkUntil = DateTime.UtcNow + total + TimeSpan.FromMilliseconds(60);
        if (_inkHooked) return;
        _inkHooked = true;
        CompositionTarget.Rendering += OnInkFrame;
    }

    private void OnInkFrame(object? sender, EventArgs e)
    {
        var done = DateTime.UtcNow > _inkUntil;
        var bTop = Canvas.GetTop(NavIndicator); var bBottom = bTop + NavIndicator.ActualHeight;
        var bLeft = Canvas.GetLeft(NavIndicator);
        var dark = TryFindResource("SidebarActiveFgBrush") as Brush;
        foreach (var item in NavList.Items)
        {
            if (NavList.ItemContainerGenerator.ContainerFromItem(item) is not ContentPresenter cp) continue;
            if (cp.ContentTemplate?.FindName("NavBtn", cp) is not Button btn || !btn.IsVisible) continue;
            if (done) { btn.ClearValue(ForegroundProperty); continue; }
            var y = btn.TranslatePoint(new Point(0, 0), NavIndicatorCanvas).Y;
            var cover = Math.Min(bBottom, y + btn.ActualHeight) - Math.Max(bTop, y);
            if (cover > btn.ActualHeight * 0.55 && bLeft < 40) btn.Foreground = dark; else btn.ClearValue(ForegroundProperty);
        }
        if (done) { CompositionTarget.Rendering -= OnInkFrame; _inkHooked = false; }
    }

    private static bool PageHostAnimationsOn() => Views.PageHost.AnimationsEnabled;
}
