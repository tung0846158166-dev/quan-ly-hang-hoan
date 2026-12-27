using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using QuanLyHangHoan.App.Services;
using QuanLyHangHoan.Core.Models;

namespace QuanLyHangHoan.App.ViewModels;

/// <summary>Một tab của màn "Hàng hoàn".</summary>
public sealed partial class ReturnsTab(string key, string title) : ObservableObject
{
    public string Key { get; } = key;
    public string Title { get; } = title;
    [ObservableProperty] private string _countText = "";
    [ObservableProperty] private bool _isSelected;
    /// <summary>Số cần chú ý (có kiện quá 24 giờ): hiện màu đỏ.</summary>
    [ObservableProperty] private bool _isUrgent;
}

/// <summary>
/// Màn "Hàng hoàn" gộp (chủ dự án duyệt 18/12/2026): thay 10 mục menu cũ bằng một màn có các tab theo chặng.
/// Đang về / Chờ nhận / Đã nhận / Tất cả dùng CHUNG một bảng (<see cref="Table"/>, lọc theo chặng);
/// Khiếu nại, Bẩn/rách, Theo dõi, Lưu trữ giữ nguyên màn cũ, chỉ chuyển vào tab.
/// </summary>
public sealed partial class ReturnsHubViewModel : ObservableObject, IPageVisibilityAware
{
    public const string ComplaintsTab = "complaints", DefectsTab = "defects", WatchlistTab = "watchlist", ArchiveTab = "archive", ScanTab = "scan_receive";
    private readonly MainViewModel _main;
    private bool _visible = true;

    public ReturnsHubViewModel(MainViewModel main)
    {
        _main = main;
        Tabs =
        [
            new(ReturnOrdersViewModel.StageIncoming, "Đang về"), new(ReturnOrdersViewModel.StageWaiting, "Chờ nhận"),
            new(ReturnOrdersViewModel.StageReceived, "Đã nhận"), new(ComplaintsTab, "Khiếu nại"), new(DefectsTab, "Có vấn đề"),
            new(WatchlistTab, "Theo dõi"), new(ArchiveTab, "Lưu trữ"), new(ReturnOrdersViewModel.StageAll, "Tất cả"), new(ScanTab, "Quét nhận"),
        ];
        _selectedTab = Tabs[1];
        _selectedTab.IsSelected = true;
        Table.Stage = _selectedTab.Key;
        _content = Table;
        RefreshCounts();
    }

    public IReadOnlyList<ReturnsTab> Tabs { get; }
    public ReturnOrdersViewModel Table => _main.ReturnsVm;
    public bool IsDemoMode => _main.IsDemoMode;

    [ObservableProperty] private ReturnsTab _selectedTab;
    [ObservableProperty] private ObservableObject _content;

    /// <summary>Kiểu xem thứ hai của tab: Đang về → "Theo chặng", Đã nhận → "Gom theo sản phẩm".</summary>
    [ObservableProperty] private bool _isAltView;

    public bool HasAltView => SelectedTab.Key is ReturnOrdersViewModel.StageIncoming or ReturnOrdersViewModel.StageReceived;
    public string AltViewText => SelectedTab.Key == ReturnOrdersViewModel.StageReceived ? "Gom theo sản phẩm" : "Theo chặng";

    [RelayCommand]
    public void OpenTab(string? key) => Open(key, alt: false);

    [RelayCommand]
    private void SetAltView(string? alt) => Open(SelectedTab.Key, alt == "1");

    public void Open(string? key, bool alt)
    {
        var tab = Tabs.FirstOrDefault(t => t.Key == key) ?? SelectedTab;
        foreach (var t in Tabs) t.IsSelected = ReferenceEquals(t, tab);
        SelectedTab = tab;
        OnPropertyChanged(nameof(HasAltView));
        OnPropertyChanged(nameof(AltViewText));
        IsAltView = alt && HasAltView;

        _main.ReceivedStockVm.SetShown(tab.Key == ReturnOrdersViewModel.StageReceived && IsAltView);
        ObservableObject next = tab.Key switch
        {
            ComplaintsTab => _main.ComplaintsVm,
            DefectsTab => _main.DefectsVm,
            WatchlistTab => _main.WatchlistVm,
            ArchiveTab => _main.ArchivedOrdersVm,
            ScanTab => _main.ScanReceiveVm,
            ReturnOrdersViewModel.StageIncoming when IsAltView => _main.ReturnWatchVm,
            ReturnOrdersViewModel.StageReceived when IsAltView => _main.ReceivedStockVm,
            _ => Table,
        };
        if (ReferenceEquals(next, Table)) Table.Stage = tab.Key;
        if (ReferenceEquals(next, _main.ReturnWatchVm)) _ = _main.ReturnWatchVm.RefreshIfStaleAsync(TimeSpan.FromMinutes(1));
        if (!ReferenceEquals(next, Content))
        {
            (Content as IPageVisibilityAware)?.SetPageVisible(false);
            (next as IPageVisibilityAware)?.SetPageVisible(_visible);
            Content = next;
        }
    }

    /// <summary>Khóa màn hình của menu cũ (thông báo, Trang chủ, Trợ lý AI, trang mở lần trước) → đúng tab + bộ lọc mới.</summary>
    public static bool IsLegacyKey(string key) => key is "shopee_return" or "shopee_cancelled" or "tiktok_return" or "off_platform" or "new_orders"
        or "return_watch" or "received_stock" or ComplaintsTab or DefectsTab or WatchlistTab or ArchiveTab or ScanTab
        or ReturnOrdersViewModel.StageIncoming or ReturnOrdersViewModel.StageWaiting or ReturnOrdersViewModel.StageReceived or "returns_red" or "returns_claim" or "returns_all";

    public void OpenLegacy(string key)
    {
        switch (key)
        {
            case "shopee_return": Filter(ReturnOrdersViewModel.StageWaiting, platform: PlatformNames.Shopee); break;
            case "tiktok_return": Filter(ReturnOrdersViewModel.StageWaiting, platform: PlatformNames.TikTok); break;
            case "shopee_cancelled": Filter(ReturnOrdersViewModel.StageAll, type: OrderTypeNames.Cancelled); break;
            case "off_platform": Filter(ReturnOrdersViewModel.StageAll, platform: OffPlatform.Name); break;
            case "returns_red": Filter(ReturnOrdersViewModel.StageWaiting, status: "red"); break;
            case "returns_claim": Filter(ReturnOrdersViewModel.StageWaiting, status: ReturnOrdersViewModel.NeedClaimFilter); break;
            case "new_orders" or "returns_all": Filter(ReturnOrdersViewModel.StageAll); break;
            case ReturnOrdersViewModel.StageIncoming or ReturnOrdersViewModel.StageWaiting or ReturnOrdersViewModel.StageReceived: Filter(key); break;
            case "return_watch": Open(ReturnOrdersViewModel.StageIncoming, alt: true); break;
            case "received_stock": Open(ReturnOrdersViewModel.StageReceived, alt: true); break;
            default: Open(key, alt: false); break;
        }
    }

    private void Filter(string stage, string platform = "all", string type = "all", string status = "all")
    {
        Open(stage, alt: false);
        Table.ResetAllFiltersCommand.Execute(null);
        Table.PlatformFilter = platform;
        Table.OrderTypeFilter = type;
        Table.StatusFilter = status;
    }

    public void RefreshCounts()
    {
        void Set(string key, int n) => Tabs.First(t => t.Key == key).CountText = n > 0 ? n.ToString("N0") : "";
        Set(ReturnOrdersViewModel.StageIncoming, Table.IncomingTotal);
        Set(ReturnOrdersViewModel.StageWaiting, Table.WaitingTotal);
        Set(ReturnOrdersViewModel.StageReceived, Table.ReceivedTotal);
        Set(ComplaintsTab, _main.ComplaintsVm.ProcessingCount);
        Set(DefectsTab, _main.DefectsVm.TotalCount);
        Set(WatchlistTab, _main.WatchlistVm.ActiveWatchlistCount);
        Set(ArchiveTab, _main.ArchivedOrdersVm.TotalCount);
        Tabs[1].IsUrgent = Table.RedTotal > 0;
    }

    public void SetPageVisible(bool visible)
    {
        _visible = visible;
        (Content as IPageVisibilityAware)?.SetPageVisible(visible);
    }

    public bool HasPendingRows => Content is IPageVisibilityAware { HasPendingRows: true };
}
