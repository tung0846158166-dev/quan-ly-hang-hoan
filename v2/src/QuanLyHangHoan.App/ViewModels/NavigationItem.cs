using CommunityToolkit.Mvvm.ComponentModel;

namespace QuanLyHangHoan.App.ViewModels;

public sealed partial class NavigationItem : ObservableObject
{
    public NavigationItem(
        string key,
        string icon,
        string title,
        string section,
        Func<ObservableObject> createViewModel,
        string badge = "",
        bool showSectionHeader = false)
    {
        Key = key;
        Icon = icon;
        Title = title;
        Section = section;
        CreateViewModel = createViewModel;
        _badge = badge;
        ShowSectionHeader = showSectionHeader && !string.IsNullOrWhiteSpace(section);
    }

    public string Key { get; }
    public string Icon { get; }

    /// <summary>01/12/2026 (giao diện kính mờ): biểu tượng nét mảnh (Segoe Fluent Icons / MDL2 Assets, có sẵn trên Windows 10/11) theo mục.</summary>
    public string Glyph => Key switch
    {
        "home" => "",
        "shopee_return" => "",
        "shopee_cancelled" => "",
        "tiktok_return" => "",
        "off_platform" => "",
        "scan_receive" => "",
        "phone_sync" => "",
        "return_watch" => "",
        "received_stock" => "",
        "returns" => "\uE7A8",
        "new_orders" => "",
        "watchlist" => "",
        "complaints" => "",
        "defects" => "",
        "archive" => "",
        "deleted" => "",
        "file_import" => "",
        "folder_watch" => "",
        "google_sheet" => "",
        "salework" => "",
        "stats" => "",
        "legacy_import" => "",
        "activity" => "",
        "settings" => "",
        "help" => "",
        _ => "",
    };

    /// <summary>Chấm màu theo nhóm (như nhóm "Projects" trong mẫu): Shopee cam, TikTok hồng, Ngoài sàn xanh lá; còn lại không chấm.</summary>
    public string DotColor => Section switch
    {
        "SHOPEE" => "#F97316",
        "TIKTOK" => "#F472B6",
        "NGOÀI SÀN" => "#34D399",
        _ => "",
    };
    public bool HasDot => DotColor.Length > 0;
    public string Title { get; }
    public string Section { get; }
    public bool ShowSectionHeader { get; }
    /// <summary>Kẻ một vạch ngăn phía trên (nhóm Cài đặt / Trợ giúp).</summary>
    public bool HasTopGap { get; init; }
    public Func<ObservableObject> CreateViewModel { get; }

    [ObservableProperty]
    private string _badge;

    [ObservableProperty]
    private bool _isSelected;

    [ObservableProperty]
    private bool _isVisible = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(GroupChevron))]
    [NotifyPropertyChangedFor(nameof(ShowCollapsedGroupBadge))]
    private bool _isGroupCollapsed;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowCollapsedGroupBadge))]
    private string _groupBadge = string.Empty;

    public string GroupChevron => IsGroupCollapsed ? "▸" : "▾";

    public bool ShowCollapsedGroupBadge => IsGroupCollapsed && !string.IsNullOrWhiteSpace(GroupBadge);
}
