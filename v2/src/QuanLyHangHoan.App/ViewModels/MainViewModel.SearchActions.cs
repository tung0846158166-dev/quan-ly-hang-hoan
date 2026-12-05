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
            case "detail": OpenOrderDetail(FreshOrder(t.Source)); return;
            case "table": GoToGlobalSearchTable(t); return;
            case "copy_order": CopyText(t.OrderId, "mã đơn"); return;
            case "copy_track": CopyText(t.DisplayTracking, "mã vận đơn"); return;
        }

        var table = TableFor(t.TargetNavKey);
        var row = table?.FindRow(t.Source.Id);
        if (table is null || row is null)
        {
            // đơn ở Kho lưu trữ / Đã xóa: các thao tác này làm trong bảng riêng của nó
            // 06/12/2026: KHÔNG tự nhảy bảng / đóng danh sách tìm kiếm; muốn sang bảng thì dùng "Mở trong bảng đơn"
            ShowToast($"Đơn này đang ở {t.LocationLabel}: chọn «Mở trong bảng đơn» để thao tác ở bảng đó.", false);
            return;
        }
        // 06/12/2026 (chủ dự án): thao tác xong vẫn ở lại danh sách tìm kiếm (không đóng, không ra bảng đơn)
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
        if (cmd?.CanExecute(row) == true)
        {
            cmd.Execute(row);
            IsGlobalSearchOpen = true;
            RefreshGlobalSearchSoon();
        }
        else if (cmd is not null) ShowToast(table.WriteDisabledTooltip ?? "Chưa thao tác được lúc này.", false);
    }

    /// <summary>Tìm lại để danh sách hiện trạng thái mới sau thao tác (giữ nguyên ô tìm kiếm + dòng đang chọn).</summary>
    private async void RefreshGlobalSearchSoon(int delayMs = 400)
    {
        var q = GlobalSearchText;
        var keep = SelectedGlobalSearchResult?.Source.Id;
        if (string.IsNullOrWhiteSpace(q)) return;
        try
        {
            if (delayMs > 0) await Task.Delay(delayMs);
            await ExecuteGlobalSearchAsync(q);
            if (keep is not null)
                _dispatchToUi(() => { var again = GlobalSearchResults.FirstOrDefault(r => r.Source.Id == keep); if (again is not null) SelectedGlobalSearchResult = again; });
        }
        catch { /* tìm lại thất bại: giữ danh sách cũ */ }
    }

    /// <summary>Bản MỚI NHẤT của đơn (theo id) trong dữ liệu đã nạp lại; kết quả tìm kiếm có thể là bản chụp cũ.</summary>
    private Core.Models.Order FreshOrder(Core.Models.Order o) =>
        _searchActiveOrders.FirstOrDefault(x => x.Id == o.Id)
        ?? _searchArchivedOrders.FirstOrDefault(x => x.Id == o.Id)
        ?? o;

    private void CopyText(string? text, string what)
    {
        if (string.IsNullOrWhiteSpace(text)) return;
        try { System.Windows.Clipboard.SetText(text.Trim()); ShowToast($"Đã sao chép {what}: {text.Trim()}", false); }
        catch { ShowToast("Không sao chép được, thử lại.", false); }
    }
}
