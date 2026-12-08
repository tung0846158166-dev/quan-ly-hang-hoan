using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using QuanLyHangHoan.App.Services;
using QuanLyHangHoan.App.ViewModels;

namespace QuanLyHangHoan.App.Views;

/// <summary>
/// Khung hiển thị trang (thay cho một ContentControl duy nhất). Chủ dự án 27/11/2026: đổi tab bị lag vì mỗi lần mở tab WPF dựng lại
/// TOÀN BỘ giao diện bảng (đo trên dữ liệu thật: 1–1,4 giây mỗi lần mở bảng Shopee/TikTok). Ở đây:
/// <list type="bullet">
/// <item>Trang NẶNG (bảng đơn, lưu trữ, thống kê...) dựng MỘT lần rồi giữ lại, đổi tab chỉ ẩn/hiện (đo lại: ~10 ms).</item>
/// <item>Trang đang ẩn không vẽ lại khi có dữ liệu mới (<see cref="IPageVisibilityAware"/>): giữ bản mới nhất, mở ra mới đưa lên bảng.</item>
/// <item>Lúc người dùng đang rảnh tay, dựng sẵn ngầm các bảng chính để lần đầu mở cũng nhanh (<see cref="PrewarmEnabled"/>).</item>
/// </list>
/// Trang nhẹ hoặc cần làm mới mỗi lần mở (Cài đặt, quét, nhật ký...) vẫn dựng lại như cũ.
/// </summary>
public sealed class PageHost : Grid
{
    /// <summary>Bật dựng sẵn ngầm (app thật bật lúc khởi động; test tắt để cây giao diện chỉ có trang đang mở).</summary>
    public static bool PrewarmEnabled { get; set; }

    /// <summary>Test: chọn trang được giữ lại (null = mặc định).</summary>
    public static Func<object?, bool>? TestFilter { get; set; }

    private readonly Dictionary<object, ContentControl> _cached = new(ReferenceEqualityComparer.Instance);
    private ContentControl? _transient;
    private ContentControl? _active;
    private MainViewModel? _vm;
    private DispatcherTimer? _prewarmTimer;
    private DateTime _attachedAt;

    public PageHost()
    {
        DataContextChanged += (_, _) => Attach(DataContext as MainViewModel);
    }

    public static bool IsCacheable(object? page) => TestFilter is { } tf ? tf(page) : page is ReturnOrdersViewModel or ArchivedOrdersViewModel or DeletedOrdersViewModel
        or WatchlistViewModel or ComplaintsViewModel or DefectsViewModel or ReturnWatchViewModel or StatisticsViewModel or HomeViewModel or ReceivedStockViewModel;

    /// <summary>Giao diện đang hiện.</summary>
    public FrameworkElement? ActiveView => _active;

    private void Attach(MainViewModel? vm)
    {
        if (_vm is not null) _vm.PropertyChanged -= OnVmPropertyChanged;
        _prewarmTimer?.Stop();
        _vm = vm;
        Children.Clear();
        _cached.Clear();
        _transient = null;
        _active = null;
        if (vm is null) return;
        vm.PropertyChanged += OnVmPropertyChanged;
        Show(vm.CurrentPage);
        _attachedAt = DateTime.UtcNow;
        if (PrewarmEnabled)
        {
            _prewarmTimer = new DispatcherTimer(DispatcherPriority.ApplicationIdle) { Interval = TimeSpan.FromMilliseconds(400) };
            _prewarmTimer.Tick += (_, _) => PrewarmNext();
            _prewarmTimer.Start();
        }
    }

    private void OnVmPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(MainViewModel.CurrentPage)) return;
        // 02/12/2026: đang có chuyển động menu (giọt trắng) thì đợi nó chạy xong mới dựng trang mới — dựng trang làm khựng chuyển động
        var wait = DeferUntil - DateTime.UtcNow;
        if (wait > TimeSpan.Zero)
        {
            _deferTimer ??= new DispatcherTimer(DispatcherPriority.Normal);
            _deferTimer.Stop();
            _deferTimer.Interval = wait;
            _deferTimer.Tick -= OnDeferTick; _deferTimer.Tick += OnDeferTick;
            _deferTimer.Start();
            return;
        }
        Show(_vm?.CurrentPage);
    }

    /// <summary>Hết mốc này mới dựng trang mới (do chuyển động menu đặt).</summary>
    public static DateTime DeferUntil { get; set; }
    private DispatcherTimer? _deferTimer;
    private void OnDeferTick(object? sender, EventArgs e) { _deferTimer?.Stop(); Show(_vm?.CurrentPage); }

    private void Show(object? page)
    {
        var swTrace = System.Diagnostics.Stopwatch.StartNew();
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () => { var ms = swTrace.ElapsedMilliseconds; _ = System.Threading.Tasks.Task.Run(() => { try { System.IO.File.AppendAllText(System.IO.Path.Combine(System.IO.Path.GetTempPath(), "qlhh-nav-trace.txt"), DateTime.Now.ToString("HH:mm:ss.fff") + " " + page?.GetType().Name + " dựng xong sau " + ms + " ms" + Environment.NewLine); } catch { } }); });
        ContentControl target;
        if (page is not null && IsCacheable(page))
        {
            if (!_cached.TryGetValue(page, out var cached))
            {
                cached = NewHost(page);
                _cached[page] = cached;
                Children.Add(cached);
            }
            target = cached;
            if (_transient is not null) { Children.Remove(_transient); _transient = null; }
        }
        else
        {
            if (_transient is null) { _transient = NewHost(page); Children.Add(_transient); }
            else _transient.Content = page;
            target = _transient;
        }
        _active = target;
        // báo trang đang hiện TRƯỚC khi hiện ra (đưa danh sách mới nhất lên bảng); các trang khác ẩn và giữ danh sách chờ
        foreach (var (pg, host) in _cached)
            if (pg is IPageVisibilityAware aware) aware.SetPageVisible(ReferenceEquals(host, target));
        foreach (UIElement c in Children) c.Visibility = ReferenceEquals(c, target) ? Visibility.Visible : Visibility.Collapsed;
        // đợi bố cục trang mới xong mới chạy chuyển động (trước đây chuyển động bắt đầu rồi đứng hình trong lúc dựng trang)
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () => { if (ReferenceEquals(_active, target)) PlayEnter(target); });
    }

    /// <summary>01/12/2026 giao diện kính mờ: đổi trang thì nội dung trượt lên + hiện dần (0,24 s, chỉ dùng độ mờ/dịch chuyển nên không tốn CPU).</summary>
    public static bool AnimationsEnabled { get; set; } = true;
    private static void PlayEnter(FrameworkElement el)
    {
        if (!AnimationsEnabled) return;
        if (el.RenderTransform is not System.Windows.Media.TranslateTransform tt || tt.IsFrozen) { tt = new System.Windows.Media.TranslateTransform(); el.RenderTransform = tt; }
        var dur = new Duration(TimeSpan.FromMilliseconds(120));
        var ease = new System.Windows.Media.Animation.CubicEase { EasingMode = System.Windows.Media.Animation.EasingMode.EaseOut };
        el.BeginAnimation(OpacityProperty, new System.Windows.Media.Animation.DoubleAnimation(0.55, 1, dur) { EasingFunction = ease });
        tt.BeginAnimation(System.Windows.Media.TranslateTransform.YProperty, new System.Windows.Media.Animation.DoubleAnimation(6, 0, dur) { EasingFunction = ease });
    }

    /// <summary>
    /// Một nhịp việc ngầm lúc rảnh tay (03/12/2026: mở bảng khựng 0,4–0,8 s vì chưa kịp dựng sẵn, hoặc có dữ liệu mới lúc bảng đang ẩn):
    /// dựng MỘT bảng chưa từng mở, hoặc đưa dữ liệu mới lên MỘT bảng đang ẩn. Mỗi nhịp một việc nên không chặn lâu.
    /// </summary>
    private void PrewarmNext()
    {
        if (_vm is not { } vm || !IsVisible || _warming) return;
        if (UserActivity.SinceLast < TimeSpan.FromMilliseconds(700)) return;
        var hasData = vm.ShopeeReturnVm.TotalCount + vm.TikTokReturnVm.TotalCount + vm.ArchivedOrdersVm.TotalCount > 0;
        if (!hasData && DateTime.UtcNow - _attachedAt < TimeSpan.FromSeconds(30)) return;
        object? next = new object[] { vm.ShopeeReturnVm, vm.TikTokReturnVm, vm.ShopeeCancelledVm, vm.OffPlatformVm, vm.ReceivedStockVm, vm.ReturnWatchVm,
                vm.WatchlistVm, vm.ComplaintsVm, vm.ArchivedOrdersVm, vm.NewCreatedVm, vm.HomeVm, vm.StatisticsVm, vm.DeletedOrdersVm }
            .FirstOrDefault(p => IsCacheable(p) && !_cached.ContainsKey(p));
        if (next is not null)
        {
            if (ReferenceEquals(next, vm.StatisticsVm)) vm.PrepareStatistics();   // tính số liệu trước, rồi mới dựng giao diện
            var host = NewHost(next);
            _cached[next] = host;
            Children.Insert(0, host);
            WarmHidden(next, host);
            return;
        }
        foreach (var (page, cached) in _cached)
            if (!ReferenceEquals(cached, _active) && page is IPageVisibilityAware { HasPendingRows: true }) { WarmHidden(page, cached); return; }
        vm.PrepareStatistics();   // đã dựng hết: lúc rảnh tay tính sẵn Thống kê sau mỗi lần dữ liệu đổi
    }

    private bool _warming;

    /// <summary>Hidden: được đo và dựng dòng nhưng không vẽ, không nhận chuột; xong thì Collapsed lại.</summary>
    private void WarmHidden(object page, ContentControl host)
    {
        _warming = true;
        host.Visibility = Visibility.Hidden;
        host.IsHitTestVisible = false;
        if (page is IPageVisibilityAware aware) aware.SetPageVisible(true);
        Dispatcher.BeginInvoke(DispatcherPriority.ContextIdle, () =>
        {
            _warming = false;
            host.IsHitTestVisible = true;
            if (ReferenceEquals(host, _active)) return;            // người dùng vừa mở đúng trang này
            host.Visibility = Visibility.Collapsed;
            if (page is IPageVisibilityAware a) a.SetPageVisible(false);
        });
    }

    private static ContentControl NewHost(object? page) => new()
    {
        Content = page,
        Focusable = false,
        HorizontalContentAlignment = HorizontalAlignment.Stretch,
        VerticalContentAlignment = VerticalAlignment.Stretch,
    };
}
