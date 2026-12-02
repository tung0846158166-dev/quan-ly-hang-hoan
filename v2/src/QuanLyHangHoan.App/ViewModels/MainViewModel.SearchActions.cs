using CommunityToolkit.Mvvm.Input;
using QuanLyHangHoan.App.Services;

namespace QuanLyHangHoan.App.ViewModels;

/// <summary>
/// 02/12/2026 (chủ dự án): chuột phải vào kết quả tìm kiếm để thao tác luôn, không phải mở bảng đơn.
/// Thao tác đi qua ĐÚNG bảng đang chứa đơn (cùng lệnh của menu chuột phải trong bảng) nên giữ nguyên kiểm tra quyền ghi + hỏi xác nhận.
/// </summary>
public sealed partial class MainViewModel
{
    // ---- nút "Mở rộng" kết quả tìm kiếm (02/12/2026): tìm nhiều đơn mà danh sách không hiện hết
    [CommunityToolkit.Mvvm.ComponentModel.ObservableProperty]
    [CommunityToolkit.Mvvm.ComponentModel.NotifyPropertyChangedFor(nameof(CanExpandGlobalSearch))]
    [CommunityToolkit.Mvvm.ComponentModel.NotifyPropertyChangedFor(nameof(ShowGlobalSearchFooter))]
    [CommunityToolkit.Mvvm.ComponentModel.NotifyPropertyChangedFor(nameof(GlobalSearchListMaxHeight))]
    [CommunityToolkit.Mvvm.ComponentModel.NotifyPropertyChangedFor(nameof(GlobalSearchDropdownMaxHeight))]
    private bool _isGlobalSearchExpanded;

    [CommunityToolkit.Mvvm.ComponentModel.ObservableProperty]
    [CommunityToolkit.Mvvm.ComponentModel.NotifyPropertyChangedFor(nameof(CanExpandGlobalSearch))]
    [CommunityToolkit.Mvvm.ComponentModel.NotifyPropertyChangedFor(nameof(ShowGlobalSearchFooter))]
    [CommunityToolkit.Mvvm.ComponentModel.NotifyPropertyChangedFor(nameof(ExpandGlobalSearchText))]
    private int _globalSearchTotal;

    /// <summary>Có kết quả bị cắt bớt hoặc danh sách dài hơn khung gọn.</summary>
    public bool CanExpandGlobalSearch => !IsGlobalSearchExpanded && (GlobalSearchTotal > GlobalSearchResults.Count || GlobalSearchResults.Count > 7);
    public bool ShowGlobalSearchFooter => CanExpandGlobalSearch || HasGlobalSearchOverflow || IsGlobalSearchExpanded;
    public string ExpandGlobalSearchText => $"Mở rộng — xem tất cả {GlobalSearchTotal:N0} kiện";
    public double GlobalSearchListMaxHeight => IsGlobalSearchExpanded ? 600 : 400;
    public double GlobalSearchDropdownMaxHeight => IsGlobalSearchExpanded ? 680 : 470;

    [RelayCommand]
    private async Task ExpandGlobalSearch()
    {
        IsGlobalSearchExpanded = true;
        if (!string.IsNullOrWhiteSpace(GlobalSearchText)) await ExecuteGlobalSearchAsync(GlobalSearchText);
    }

    [RelayCommand]
    private void CollapseGlobalSearch() => IsGlobalSearchExpanded = false;

    private ReturnOrdersViewModel? TableFor(string navKey) => navKey switch
    {
        "shopee_return" => ShopeeReturnVm,
        "shopee_cancelled" => ShopeeCancelledVm,
        "tiktok_return" => TikTokReturnVm,
        "off_platform" => OffPlatformVm,
        _ => null,
    };

    [RelayCommand]
    private void GlobalSearchAction(string? action)
    {
        var t = SelectedGlobalSearchResult;
        if (t is null || string.IsNullOrWhiteSpace(action)) return;
        switch (action)
        {
            case "detail": OpenOrderDetail(t.Source); return;
            case "table": GoToGlobalSearchTable(t); return;
            case "copy_order": CopyText(t.OrderId, "mã đơn"); return;
            case "copy_track": CopyText(t.DisplayTracking, "mã vận đơn"); return;
        }

        var table = TableFor(t.TargetNavKey);
        var row = table?.FindRow(t.Source.Id);
        if (table is null || row is null)
        {
            // đơn ở Kho lưu trữ / Đã xóa: các thao tác này làm trong bảng riêng của nó
            ShowToast($"Đơn này đang ở {t.LocationLabel}: mở bảng đó để thao tác.", false);
            GoToGlobalSearchTable(t);
            return;
        }
        CloseGlobalSearchDropdown();
        System.Windows.Input.ICommand? cmd = action switch
        {
            "status" => table.ChangeStatusCommand,
            "note" => table.EditUserNoteCommand,
            "reason" => table.EditNoteCommand,
            "watch" => table.ToggleWatchlistCommand,
            "complain" => table.ComplainRowCommand,
            "archive" => table.ArchiveRowCommand,
            "history" => table.ShowHistoryCommand,
            "delete" => table.DeleteRowCommand,
            _ => null,
        };
        if (cmd?.CanExecute(row) == true) cmd.Execute(row);
        else if (cmd is not null) ShowToast(table.WriteDisabledTooltip ?? "Chưa thao tác được lúc này.", false);
    }

    private void CopyText(string? text, string what)
    {
        if (string.IsNullOrWhiteSpace(text)) return;
        try { System.Windows.Clipboard.SetText(text.Trim()); ShowToast($"Đã sao chép {what}: {text.Trim()}", false); }
        catch { ShowToast("Không sao chép được, thử lại.", false); }
    }
}
