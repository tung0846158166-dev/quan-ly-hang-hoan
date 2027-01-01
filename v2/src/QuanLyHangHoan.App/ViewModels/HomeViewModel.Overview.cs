using System.Globalization;
using System.Windows;
using System.Windows.Media;
using CommunityToolkit.Mvvm.Input;

namespace QuanLyHangHoan.App.ViewModels;

/// <summary>Một thẻ gợi ý trên Trang chủ (dải "Gợi ý" theo video 4): câu ngắn có số in đậm + nút mở nhanh.</summary>
public sealed record HomeInsight(string Icon, string Lead, string Bold, string Tail, string ActionText, string NavKey, string AccentHex);

/// <summary>Một dòng "Cần làm trước" ở Trang chủ.</summary>
public sealed record HomeTask(int Count, string Text, string ActionText, string NavKey, string Level);

/// <summary>
/// Số liệu Trang chủ kiểu bảng điều khiển của video 4 (02/12/2026): lời chào theo giờ, đường xu hướng nhỏ trong thẻ,
/// so sánh với hôm qua, biểu đồ vùng 7 ngày, đồng hồ tiến độ nhận hàng hôm nay, dải gợi ý. Tất cả tính từ dữ liệu thật đã có.
/// </summary>
public sealed partial class HomeViewModel
{
    /// <summary>Mở một mục menu (MainViewModel gắn vào).</summary>
    public Action<string>? NavigateTo { get; set; }

    [RelayCommand]
    private void OpenInsight(string? key) { if (!string.IsNullOrWhiteSpace(key)) NavigateTo?.Invoke(key); }

    // ---- "Kho hôm nay" (18/12/2026): hàng vào → đã vào kho → cần xử lý. Chỉ số có thật; tồn kho / hàng bán ra chưa có dữ liệu nên chưa hiện.
    public int FlowIncoming { get; private set; }
    public int FlowWaiting { get; private set; }
    public int FlowRed { get; private set; }
    public int FlowYellow { get; private set; }
    public int FlowComplaints { get; private set; }
    public int FlowDefects { get; private set; }
    public int FlowWatch { get; private set; }
    public string FlowRedText => FlowRed > 0 ? $"{FlowRed:N0} kiện quá 24 giờ" : "không có kiện quá 24 giờ";

    /// <summary>Việc cần làm trước, gấp nhất ở trên; việc nào hết (số 0) thì không hiện.</summary>
    public IReadOnlyList<HomeTask> Tasks { get; private set; } = [];
    public bool HasNoTasks => Tasks.Count == 0;

    public void SetFlow(int incoming, int waiting, int red, int yellow, int complaints, int defects, int watch, int claimSoon = 0, int claimTikTok = 0)
    {
        FlowIncoming = incoming; FlowWaiting = waiting; FlowRed = red; FlowYellow = yellow; FlowComplaints = complaints; FlowDefects = defects; FlowWatch = watch;
        Tasks = new HomeTask[]
        {
            new(claimTikTok, "Đơn TikTok chưa về, cần khiếu nại", "Xem kiện", "returns_claim", "Red"),
            new(claimSoon, "Kiện sắp hết hạn khiếu nại (2 ngày)", "Xem kiện", "returns_claim", "Red"),
            new(red, "Nhận kiện hoàn quá 24 giờ", "Xem kiện", "returns_red", "Red"),
            new(yellow, "Kiện chờ từ 12 đến 24 giờ", "Xem kiện", "waiting", "Yellow"),
            new(complaints, "Theo dõi đơn đang khiếu nại", "Xem đơn", "complaints", ""),
            new(watch, "Xem lại đơn đang theo dõi", "Xem đơn", "watchlist", ""),
        }.Where(t => t.Count > 0).ToList();
        foreach (var n in new[] { nameof(FlowIncoming), nameof(FlowWaiting), nameof(FlowRed), nameof(FlowYellow), nameof(FlowComplaints), nameof(FlowDefects), nameof(FlowWatch), nameof(FlowRedText), nameof(Tasks), nameof(HasNoTasks) })
            OnPropertyChanged(n);
    }

    partial void OnOverallKpiChanged(PlatformKpiSummary value) => RaiseOverview();
    partial void OnDailyTrendPointsChanged(IReadOnlyList<DailyTrendPoint> value) => RaiseOverview();
    partial void OnTopReasonsChanged(IReadOnlyList<ReasonBarItem> value) => RaiseOverview();

    private void RaiseOverview()
    {
        foreach (var n in new[] { nameof(GreetingTitle), nameof(GreetingSubtitle), nameof(TodayDateText), nameof(ReceivedSpark), nameof(ReturnedSpark),
                     nameof(ReceivedDeltaText), nameof(ReceivedDeltaUp), nameof(ReturnedWeekText), nameof(ReturnedWeekCount), nameof(AreaReceived), nameof(AreaReceivedLine),
                     nameof(AreaReturnedLine), nameof(AreaLabels), nameof(AreaPoints), nameof(AreaMaxText), nameof(TodayPercent), nameof(GaugeArc), nameof(Insights) })
            OnPropertyChanged(n);
    }

    public string GreetingTitle
    {
        get
        {
            var h = DateTime.Now.Hour;
            var part = h < 11 ? "Chào buổi sáng" : h < 14 ? "Chào buổi trưa" : h < 18 ? "Chào buổi chiều" : "Chào buổi tối";
            return part + ", Lavi Studio";
        }
    }

    public string GreetingSubtitle
    {
        get
        {
            var k = OverallKpi;
            if (k is null) return "";
            return $"Hôm nay đã nhận {k.ReceivedTodayCount:N0} kiện • còn {k.PendingCount:N0} kiện đang chờ về • {k.RedAlertCount:N0} kiện quá 24h chưa nhận.";
        }
    }

    public string TodayDateText => DateTime.Now.ToString("ddd, dd/MM/yyyy", new CultureInfo("vi-VN"));

    private IReadOnlyList<DailyTrendPoint> Trend => DailyTrendPoints ?? Array.Empty<DailyTrendPoint>();

    /// <summary>Đường xu hướng nhỏ (hộp 100×30) của số kiện nhận về kho 7 ngày.</summary>
    public Geometry ReceivedSpark => Spark(Trend.Select(p => (double)p.ReceivedCount).ToList(), 100, 30);
    /// <summary>Đường xu hướng nhỏ của số kiện bị hoàn 7 ngày.</summary>
    public Geometry ReturnedSpark => Spark(Trend.Select(p => (double)p.TotalCount).ToList(), 100, 30);

    public bool ReceivedDeltaUp => Trend.Count >= 2 && Trend[^1].ReceivedCount >= Trend[^2].ReceivedCount;
    public string ReceivedDeltaText
    {
        get
        {
            if (Trend.Count < 2) return "";
            int today = Trend[^1].ReceivedCount, yest = Trend[^2].ReceivedCount;
            if (yest == 0) return today > 0 ? $"↗ +{today:N0} so với hôm qua" : "— như hôm qua";
            var pct = (today - yest) * 100.0 / yest;
            return (pct >= 0 ? "↗ +" : "↘ ") + pct.ToString("0.#", CultureInfo.GetCultureInfo("vi-VN")) + "% so với hôm qua";
        }
    }
    public int ReturnedWeekCount => Trend.Sum(p => p.TotalCount);
    public string ReturnedWeekText => $"≈ {ReturnedWeekCount / 7.0:0.#} kiện/ngày";

    // ---- biểu đồ vùng 7 ngày (hộp 600×170): vùng tô = nhận về kho, đường nét đứt = bị hoàn
    private const double AW = 600, AH = 170;
    private double AreaMax => Math.Max(1, Trend.Count == 0 ? 1 : Trend.Max(p => Math.Max(p.ReceivedCount, p.TotalCount)));
    public string AreaMaxText => AreaMax.ToString("N0");
    public Geometry AreaReceivedLine => Line(Trend.Select(p => (double)p.ReceivedCount).ToList(), AW, AH, AreaMax, close: false);
    public Geometry AreaReceived => Line(Trend.Select(p => (double)p.ReceivedCount).ToList(), AW, AH, AreaMax, close: true);
    public Geometry AreaReturnedLine => Line(Trend.Select(p => (double)p.TotalCount).ToList(), AW, AH, AreaMax, close: false);
    public IReadOnlyList<string> AreaLabels => Trend.Select(p => p.DateLabel).ToList();

    /// <summary>02/12/2026: số liệu từng ngày trên biểu đồ (chấm + số), Top tính theo khung cao 180.</summary>
    public IReadOnlyList<AreaPoint> AreaPoints => Trend.Select(p => new AreaPoint(p.DateLabel, p.ReceivedCount, p.TotalCount,
        Y(p.ReceivedCount, AH, AreaMax) * 180 / AH, Y(p.TotalCount, AH, AreaMax) * 180 / AH)).ToList();

    // ---- đồng hồ bán nguyệt: tiến độ nhận hàng hôm nay = đã nhận / (đã nhận + đang chờ)
    public int TodayPercent
    {
        get
        {
            var k = OverallKpi;
            var total = (k?.ReceivedTodayCount ?? 0) + (k?.PendingCount ?? 0);
            return total == 0 ? 0 : (int)Math.Round(100.0 * k!.ReceivedTodayCount / total);
        }
    }
    /// <summary>Cung tiến độ trên nửa vòng tròn tâm (100,100) bán kính 80.</summary>
    public Geometry GaugeArc
    {
        get
        {
            var f = Math.Clamp(TodayPercent / 100.0, 0.001, 0.999);
            var ang = Math.PI * (1 - f);
            var end = new Point(100 + 80 * Math.Cos(ang), 100 - 80 * Math.Sin(ang));
            var g = new StreamGeometry();
            using (var c = g.Open())
            {
                c.BeginFigure(new Point(20, 100), false, false);
                c.ArcTo(end, new Size(80, 80), 0, false, SweepDirection.Clockwise, true, true);
            }
            g.Freeze();
            return g;
        }
    }

    public IReadOnlyList<HomeInsight> Insights
    {
        get
        {
            var k = OverallKpi;
            var list = new List<HomeInsight>();
            if (k is not null)
            {
                list.Add(new HomeInsight("⏰", "", $"{k.RedAlertCount:N0} kiện", " quá 24h chưa nhận kho", "Xem hàng hoàn về →", "return_watch", "#EF4444"));
                list.Add(new HomeInsight("🟠", "Shopee còn ", $"{ShopeeKpi?.PendingCount ?? 0:N0} kiện", " đang chờ về", "Mở bảng →", "shopee_return", "#F97316"));
                list.Add(new HomeInsight("⚫", "TikTok còn ", $"{TikTokKpi?.PendingCount ?? 0:N0} kiện", " đang chờ về", "Mở bảng →", "tiktok_return", "#334155"));
            }
            if (TopReasons is { Count: > 0 } r)
                list.Add(new HomeInsight("💬", "Lý do hoàn nhiều nhất: ", r[0].Reason, $" ({r[0].Count:N0})", "Thống kê →", "stats", "#10B981"));
            return list;
        }
    }

    // ---- dựng đường
    private static Geometry Spark(IReadOnlyList<double> v, double w, double h)
        => Line(v, w, h, Math.Max(1, v.Count == 0 ? 1 : v.Max()), close: false);

    private static double X(int i, int n, double w) => (i + 0.5) * w / Math.Max(1, n);
    private static double Y(double v, double h, double max) => h - 18 - (h - 40) * v / max;   // chừa chỗ trên cho số

    private static Geometry Line(IReadOnlyList<double> v, double w, double h, double max, bool close)
    {
        var g = new StreamGeometry();
        if (v.Count == 0) { g.Freeze(); return g; }
        using (var c = g.Open())
        {
            Point P(int i) => new(X(i, v.Count, w), Y(v[i], h, max));   // giữa cột ngày -> thẳng hàng nhãn ngày
            var pts = Enumerable.Range(0, v.Count).Select(P).ToList();
            c.BeginFigure(close ? new Point(pts[0].X, h) : pts[0], close, close);
            if (close) c.LineTo(pts[0], true, true);
            // đường cong mềm (Catmull-Rom -> Bezier)
            for (var i = 0; i < pts.Count - 1; i++)
            {
                var p0 = pts[Math.Max(0, i - 1)]; var p1 = pts[i]; var p2 = pts[i + 1]; var p3 = pts[Math.Min(pts.Count - 1, i + 2)];
                var c1 = new Point(p1.X + (p2.X - p0.X) / 6, p1.Y + (p2.Y - p0.Y) / 6);
                var c2 = new Point(p2.X - (p3.X - p1.X) / 6, p2.Y - (p3.Y - p1.Y) / 6);
                c.BezierTo(c1, c2, p2, true, true);
            }
            if (close) c.LineTo(new Point(pts[^1].X, h), true, true);
        }
        g.Freeze();
        return g;
    }
}

/// <summary>Một ngày trên biểu đồ sóng trang chủ.</summary>
public sealed record AreaPoint(string Date, int Received, int Returned, double RecvTop, double RetTop)
{
    public System.Windows.Thickness RecvDot => new(0, RecvTop - 5, 0, 0);
    public System.Windows.Thickness RecvLabel => new(0, Math.Max(0, RecvTop - 24), 0, 0);
    public System.Windows.Thickness RetDot => new(0, RetTop - 4, 0, 0);
    // số cam: đường cam cao hơn đường xanh -> đặt trên chấm; thấp hơn -> đặt dưới chấm (không đè số xanh)
    public System.Windows.Thickness RetLabel => RetTop <= RecvTop ? new(0, Math.Max(0, RetTop - 24), 0, 0) : new(0, Math.Min(162, RetTop + 7), 0, 0);
    public string Tip => $"{Date}: nhận về kho {Received:N0} kiện · bị hoàn {Returned:N0} kiện";
}
