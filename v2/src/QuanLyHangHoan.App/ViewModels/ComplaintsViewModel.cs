using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using QuanLyHangHoan.App.Services;
using QuanLyHangHoan.Core.Models;
using QuanLyHangHoan.Data;

namespace QuanLyHangHoan.App.ViewModels;

/// <summary>Một dòng ở bảng Khiếu nại.</summary>
public sealed class ComplaintRowViewModel
{
    private static readonly CultureInfo Vi = CultureInfo.GetCultureInfo("vi-VN");

    public ComplaintRowViewModel(Order source, int stt, bool isArchived)
    {
        Source = source;
        Stt = stt;
        IsArchived = isArchived;
        var ret = source.ReturnTrack.Trim();
        var fwd = (source.Track.Length > 0 ? source.Track : source.ForwardTrack).Trim();
        DisplayTracking = ret.Length > 0 && fwd.Length > 0 && !ret.Equals(fwd, StringComparison.OrdinalIgnoreCase) ? $"{ret} / {fwd}" : (ret.Length > 0 ? ret : fwd);
        ItemsSummary = string.Join("; ", ItemDisplay.ParcelItems(source).Where(i => i.Product.Length > 0)
            .Select(i => i.Product + (i.Color.Length + i.Size.Length > 0 ? $" ({string.Join(", ", new[] { i.Color, i.Size }.Where(x => x.Length > 0))})" : "") + $" × {i.Qty}"));
        SearchBlob = AlertThresholds.NormalizeForSearch(string.Join(" ", source.OrderId, source.ReturnOrderId, source.Track, source.ReturnTrack,
            source.ForwardTrack, source.AltTrack, ItemsSummary, source.ComplaintNote, source.UserNote, source.Note));
    }

    public Order Source { get; }
    public int Stt { get; }
    public bool IsArchived { get; }
    public string Location => IsArchived ? "Kho lưu trữ" : "Bảng chính";
    public string Platform => Source.Platform;
    public string OrderId => Source.OrderId;
    public string DisplayTracking { get; }
    public string Status => Source.Status;
    public string PlatformStatus => Source.PlatformStatusText;
    public string PriceFormatted => Source.Price > 0 ? Source.Price.ToString("N0", Vi) + " đ" : "";
    public string ItemsSummary { get; }
    public string ComplaintStatus => Source.ComplaintStatus;
    public string ComplaintAt => Source.ComplaintAt;
    public string ComplaintNote => Source.ComplaintNote;
    /// <summary>Ghi chú khiếu nại trên một dòng (bảng): các dòng lý do nối bằng " | ".</summary>
    public string ComplaintNoteOneLine => string.Join("  |  ", Source.ComplaintNote.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
    /// <summary>Dòng lý do / ghi chú mới nhất.</summary>
    public string LastReason => Source.ComplaintNote.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).LastOrDefault() ?? "";
    public string ComplaintDoneAt => Source.ComplaintDoneAt;
    /// <summary>Khiếu nại Thành công: ngày sẽ tự vào Kho lưu trữ (30 ngày sau khi xong).</summary>
    public string AutoArchiveText
    {
        get
        {
            if (IsArchived || Source.ComplaintStatus != ComplaintStatuses.Success) return "";
            var d = QuanLyHangHoan.Core.Alerts.ArchivePolicy.ParseRecvDate(Source.ComplaintDoneAt);
            return d is null ? "" : "Tự lưu trữ " + (d.Value + QuanLyHangHoan.Core.Alerts.ArchivePolicy.ComplaintSuccessAfter).ToString("dd/MM/yyyy");
        }
    }
    public string SearchBlob { get; }
}

/// <summary>
/// Bảng Khiếu nại (chủ dự án 26/11/2026): đơn đã bấm "Khiếu nại" ở bảng đơn. Mỗi đơn chọn trạng thái Đang xử lý / Thành công / Thất bại,
/// ghi chú khiếu nại, bỏ khiếu nại. Lọc theo trạng thái (mặc định: đang khiếu nại) + tìm kiếm. Dữ liệu lưu trên cloud (mọi máy thấy như nhau).
/// </summary>
public sealed partial class ComplaintsViewModel : ObservableObject, IPageVisibilityAware
{
    // trang ẩn: giữ danh sách mới nhất, mở ra mới đưa lên bảng (27/11/2026: hết lag khi cập nhật)
    private bool _pageVisible = true;
    private List<ComplaintRowViewModel>? _pendingRows;
    public bool HasPendingRows => _pendingRows is not null;
    public void SetPageVisible(bool visible)
    {
        _pageVisible = visible;
        if (visible && _pendingRows is { } p) { _pendingRows = null; VisibleRows = p; }
    }

    private readonly IOrderEditService? _editService;
    private readonly IOrderActionDialogService? _dialogService;
    private readonly Func<Task>? _onDataChangedAsync;
    private readonly Action<string, bool>? _onNotify;
    private readonly Action<Order>? _onOpenDetail;
    private readonly WriteGate _writeGate;
    private readonly IClipboardService? _clipboard;
    private readonly IImageFilePickerService? _filePicker;
    private readonly IPhotoProvider? _photoProvider;
    private List<ComplaintRowViewModel> _allRows = [];

    public ComplaintsViewModel(
        IOrderEditService? editService = null,
        IOrderActionDialogService? dialogService = null,
        Func<Task>? onDataChangedAsync = null,
        Action<string, bool>? onNotify = null,
        Action<Order>? onOpenDetail = null,
        WriteGate? writeGate = null,
        IClipboardService? clipboard = null,
        IImageFilePickerService? filePicker = null,
        IPhotoProvider? photoProvider = null)
    {
        _photoProvider = photoProvider;
        _filePicker = filePicker;
        _clipboard = clipboard;
        _editService = editService;
        _dialogService = dialogService;
        _onDataChangedAsync = onDataChangedAsync;
        _onNotify = onNotify;
        _onOpenDetail = onOpenDetail;
        _writeGate = writeGate ?? WriteGate.AlwaysOpen;
        if (!ReferenceEquals(_writeGate, WriteGate.AlwaysOpen)) _writeGate.Changed += () => OnPropertyChanged(nameof(CanWrite));
    }

    public bool CanWrite => _writeGate.CanWrite;
    public string? WriteDisabledTooltip => _writeGate.TooltipReason;

    /// <summary>Trạng thái khiếu nại để chọn ở từng dòng.</summary>
    public IReadOnlyList<string> StatusChoices { get; } = ComplaintStatuses.All;

    public event Action? CountsUpdated;

    [ObservableProperty] private IReadOnlyList<ComplaintRowViewModel> _visibleRows = Array.Empty<ComplaintRowViewModel>();
    [ObservableProperty] private ComplaintRowViewModel? _selectedRow;
    /// <summary>"processing" (mặc định: đang khiếu nại) | "success" | "failed" | "all".</summary>
    [ObservableProperty] private string _statusFilter = "processing";
    [ObservableProperty] private string _searchText = "";
    [ObservableProperty] private int _processingCount;
    [ObservableProperty] private int _successCount;
    [ObservableProperty] private int _failedCount;
    [ObservableProperty] private int _totalCount;
    [ObservableProperty] private bool _isEmpty = true;
    [ObservableProperty] private string _statusBarText = "";

    partial void OnStatusFilterChanged(string value)
    {
        OnPropertyChanged(nameof(IsFilterProcessing)); OnPropertyChanged(nameof(IsFilterSuccess));
        OnPropertyChanged(nameof(IsFilterFailed)); OnPropertyChanged(nameof(IsFilterAll));
        ApplyFilters();
    }

    public bool IsFilterProcessing => StatusFilter is not ("success" or "failed" or "all");
    public bool IsFilterSuccess => StatusFilter == "success";
    public bool IsFilterFailed => StatusFilter == "failed";
    public bool IsFilterAll => StatusFilter == "all";
    partial void OnSearchTextChanged(string value) => ApplyFilters();

    [RelayCommand]
    private void SetStatusFilter(string? filter) => StatusFilter = string.IsNullOrWhiteSpace(filter) ? "processing" : filter;

    [RelayCommand]
    private void ClearSearch() => SearchText = "";

    public void LoadOrders(IReadOnlyList<Order> activeOrders, IReadOnlyList<Order> archivedOrders, DateTime now)
    {
        var rows = new List<ComplaintRowViewModel>();
        var stt = 0;
        foreach (var o in activeOrders) if (o.ComplaintStatus.Length > 0) rows.Add(new ComplaintRowViewModel(o, ++stt, false));
        foreach (var o in archivedOrders) if (o.ComplaintStatus.Length > 0) rows.Add(new ComplaintRowViewModel(o, ++stt, true));
        // mới khiếu nại trước
        rows.Sort((a, b) => Compare(b.ComplaintAt, a.ComplaintAt));
        _allRows = rows;
        ProcessingCount = rows.Count(r => r.ComplaintStatus == ComplaintStatuses.Processing);
        SuccessCount = rows.Count(r => r.ComplaintStatus == ComplaintStatuses.Success);
        FailedCount = rows.Count(r => r.ComplaintStatus == ComplaintStatuses.Failed);
        TotalCount = rows.Count;
        ApplyFilters();
        CountsUpdated?.Invoke();
    }

    /// <summary>n đơn khiếu nại mới nhất (mọi trạng thái, cả kho lưu trữ) cho trang chủ.</summary>
    public IReadOnlyList<ComplaintRowViewModel> Recent(int n) => _allRows.Take(n).ToList();

    private static int Compare(string a, string b)
    {
        var da = AlertThresholds.TryParseVietnamDateTime(a);
        var db = AlertThresholds.TryParseVietnamDateTime(b);
        return Nullable.Compare(da, db);
    }

    private void ApplyFilters()
    {
        var kw = AlertThresholds.NormalizeForSearch(SearchText).Trim();
        var want = StatusFilter switch
        {
            "success" => ComplaintStatuses.Success,
            "failed" => ComplaintStatuses.Failed,
            "all" => null,
            _ => ComplaintStatuses.Processing,
        };
        var previous = SelectedRow?.Source.Id;
        var rows = _allRows.Where(r => (want is null || r.ComplaintStatus == want) && (kw.Length == 0 || r.SearchBlob.Contains(kw, StringComparison.Ordinal))).ToList();
        if (_pageVisible) { _pendingRows = null; VisibleRows = rows; } else _pendingRows = rows;
        SelectedRow = previous is null ? null : rows.FirstOrDefault(r => r.Source.Id == previous);
        IsEmpty = rows.Count == 0;
        StatusBarText = $"Đang hiển thị {rows.Count:N0} / {TotalCount:N0} đơn khiếu nại  •  Đang xử lý {ProcessingCount:N0} • Thành công {SuccessCount:N0} • Thất bại {FailedCount:N0}";
    }

    /// <summary>
    /// Đổi trạng thái khiếu nại của một đơn (chọn ở ô trạng thái). Chủ dự án 27/11/2026: BẮT BUỘC ghi lý do; Hủy / bỏ trống thì không đổi.
    /// Trả true nếu đã gửi thay đổi (ô chọn dùng để quay về trạng thái cũ khi không đổi).
    /// </summary>
    public async Task<bool> SetStatusAsync(ComplaintRowViewModel row, string status)
    {
        if (!CanWrite || _editService is null || status == row.ComplaintStatus || !ComplaintStatuses.All.Contains(status)) return false;
        var title = $"Lý do: {row.ComplaintStatus} → {status}";
        var subtitle = $"Mã đơn: {row.OrderId}  •  MVĐ: {row.DisplayTracking}";
        const string label = "Chọn nhanh hoặc ghi lý do (sàn trả lời gì, được đền bao nhiêu...):";
        var options = ClaimReasons.ForStatus(status, !AlertThresholds.IsOrderPending(row.Source.Status));
        string? reason;
        IReadOnlyList<byte[]> shots = Array.Empty<byte[]>();
        if (status == ComplaintStatuses.Success && _dialogService is not null)
        {
            // Thành công (08/12/2026): thêm ô dán ảnh chụp màn hình (sàn chấp nhận / tiền đền)
            if (_dialogService.PromptComplaintSuccess(title, subtitle, label, options) is not { } got) return false;
            if (string.IsNullOrWhiteSpace(got.Text)) { _onNotify?.Invoke("Chưa nhập lý do nên chưa lưu. Hãy ghi lý do.", true); return false; }
            reason = got.Text.Trim(); shots = got.Images;
        }
        else reason = AskReason(_dialogService, title, subtitle, label, _onNotify, options);
        if (reason is null) return false;
        var r = await _editService.SetComplaintAsync(row.Source.Id, status, reason, expectedOld: row.ComplaintStatus);
        if (r.Kind == EditKind.Saved && shots.Count > 0) await UploadShotsAsync(row.Source.Id, shots);
        await OrderEditHelper.HandleResultAsync(r, _onDataChangedAsync, _onNotify);
        return true;
    }

    /// <summary>Hỏi lý do (bắt buộc). null = Hủy hoặc bỏ trống (đã báo).</summary>
    internal static string? AskReason(IOrderActionDialogService? dialogs, string title, string subtitle, string label, Action<string, bool>? notify, IReadOnlyList<string> options, string initial = "")
    {
        if (dialogs is null) return null;
        var text = dialogs.PromptReason(title, subtitle, label, options, initial);
        if (text is null) return null;
        if (string.IsNullOrWhiteSpace(text)) { notify?.Invoke("Chưa nhập lý do nên chưa lưu. Hãy ghi lý do.", true); return null; }
        return text.Trim();
    }

    [RelayCommand]
    private Task SetStatusFromMenuAsync(object? arg) =>
        arg is object[] { Length: 2 } a && a[0] is ComplaintRowViewModel row && a[1] is string s ? SetStatusAsync(row, s) : Task.CompletedTask;

    [RelayCommand]
    public async Task EditNoteAsync(ComplaintRowViewModel? row = null)
    {
        var target = row ?? SelectedRow;
        if (!CanWrite || target is null || _editService is null || _dialogService is null) return;
        var text = _dialogService.PromptMultilineText("Ghi chú khiếu nại", $"Mã đơn: {target.OrderId}  •  MVĐ: {target.DisplayTracking}",
            "Ghi chú (đã gửi gì, sàn trả lời gì, được đền bao nhiêu...):", target.ComplaintNote);
        if (text is null) return;
        var r = await _editService.SetFieldAsync(target.Source.Id, EditField.ComplaintNote, text, expectedOld: target.ComplaintNote);
        await OrderEditHelper.HandleResultAsync(r, _onDataChangedAsync, _onNotify);
    }

    private async Task UploadShotsAsync(string parcelId, IReadOnlyList<byte[]> shots)
    {
        var ok = 0; string? err = null;
        foreach (var img in shots)
        {
            var p = await _editService!.AddComplaintPhotoAsync(parcelId, img);
            if (p.Kind == EditKind.Saved) ok++; else err ??= p.Message;
        }
        _onNotify?.Invoke(err is null ? $"Đã lưu {ok} ảnh khiếu nại." : $"Lưu được {ok}/{shots.Count} ảnh khiếu nại: {err}", err is not null);
    }

    /// <summary>Thêm ảnh chụp màn hình cho đơn ĐÃ khiếu nại (mọi trạng thái), không đổi trạng thái (chủ dự án 08/12/2026).</summary>
    [RelayCommand]
    public async Task AddPhotosAsync(ComplaintRowViewModel? row = null)
    {
        var target = row ?? SelectedRow;
        if (!CanWrite || target is null || _editService is null || _dialogService is null) return;
        var shots = _dialogService.PromptComplaintPhotos($"Thêm ảnh khiếu nại ({target.ComplaintStatus})", $"Mã đơn: {target.OrderId}  •  MVĐ: {target.DisplayTracking}");
        if (shots is null) return;
        if (shots.Count == 0) { _onNotify?.Invoke("Chưa dán ảnh nào.", true); return; }
        await UploadShotsAsync(target.Source.Id, shots);
    }

    /// <summary>Thêm video làm bằng chứng cho đơn đã khiếu nại (29/12/2026).</summary>
    [RelayCommand]
    public async Task AddVideoAsync(ComplaintRowViewModel? row = null)
    {
        var target = row ?? SelectedRow;
        if (!CanWrite || target is null || _editService is null || _filePicker is null) return;
        if (_filePicker.PickVideoFile($"Chọn video khiếu nại đơn {target.OrderId}") is not { } file) return;
        _onNotify?.Invoke("Đang gửi video lên cloud, cứ làm việc khác…", false);
        var r = await _editService.AddComplaintVideoAsync(target.Source.Id, file);
        _onNotify?.Invoke(r.Kind == EditKind.Saved ? $"Đã lưu video khiếu nại đơn {target.OrderId}. Xem ở Chi tiết đơn." : $"Chưa lưu được video: {r.Message}", r.Kind != EditKind.Saved);
    }

    /// <summary>Nội dung khiếu nại soạn sẵn của một đơn (27/12/2026). Không có thông tin khách.</summary>
    internal static string DraftText(Order o)
    {
        var problem = o.Defect.Length > 0 ? o.Defect : AlertThresholds.IsOrderPending(o.Status) || o.RecvDate.Length == 0 ? "" : ComplaintDraft.Unspecified;
        var last = o.ComplaintNote.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).FirstOrDefault() ?? "";
        var cut = last.IndexOf(": ", StringComparison.Ordinal);   // "ngày giờ · trạng thái: lý do" -> chỉ lấy lý do
        var note = cut >= 0 ? last[(cut + 2)..] : last;
        if (o.Defect.Length == 0 && ClaimReasons.Split(note) is { Reason.Length: > 0 } picked)   // lý do chọn nhanh lúc khiếu nại (02/01/2027)
        {
            note = picked.Extra;
            if (problem.Length == 0 || !ClaimReasons.NotReceived.Contains(picked.Reason)) problem = picked.Reason;   // kho đã nhận thì không viết "chưa nhận được"
        }
        else if (note == problem || problem.Length == 0) note = "";     // chưa nhận kiện: câu mẫu đã nói đủ
        else if (note.StartsWith(problem + ": ", StringComparison.Ordinal)) note = note[(problem.Length + 2)..];
        var partial = o.Items.Any(i => i.ReturnedQty > 0);
        var products = string.Join(", ", o.Items.Where(i => i.Product.Length > 0 && (!partial || i.ReturnedQty > 0)).Select(i =>
        {
            var qty = partial ? i.ReturnedQty : Math.Max(1, i.Qty);
            return string.Join(" ", new[] { i.Product.Trim(), i.Color.Trim(), i.Size.Trim(), qty > 1 ? "x" + qty : "" }.Where(x => x.Length > 0));
        }));
        var way = o.Progress;   // kiện TikTok khách trả: nói đúng sàn báo đã giao hay khách đã gửi mà chưa tới
        string At(DateTime? t) => t?.ToString("dd/MM/yyyy HH:mm", System.Globalization.CultureInfo.InvariantCulture) ?? "";
        return ComplaintDraft.Build(o.OrderId, o.ReturnTrack.Length > 0 ? o.ReturnTrack : o.Track, o.Platform, products, problem, note,
            way.Shipped is null ? AlertThresholds.ArrivedText(o) : way.Delivered ? At(way.ClaimFrom) : "", way.Shipped is not null && !way.Delivered ? At(way.Shipped) : "");
    }

    /// <summary>Thư mục chứa ảnh, video tải về; đổi được trong test.</summary>
    public string PackageRoot { get; init; } = ClaimPackage.DefaultRoot;
    public Action<string> OpenFolder { get; init; } = f => System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo { FileName = f, UseShellExecute = true });

    /// <summary>Một nút cho việc gửi khiếu nại: tải hết ảnh, video về một thư mục, chép sẵn nội dung, mở thư mục (29/12/2026).</summary>
    [RelayCommand]
    public async Task PrepareClaimAsync(ComplaintRowViewModel? row = null)
    {
        if ((row ?? SelectedRow) is not { } target || _clipboard is null) return;
        _clipboard.SetText(DraftText(target.Source));
        if (_photoProvider is null) { _onNotify?.Invoke("Đã chép nội dung. Ảnh, video chỉ tải được khi kết nối cloud.", true); return; }
        _onNotify?.Invoke("Đã chép nội dung, đang tải ảnh và video…", false);
        try
        {
            var (folder, photos, videos, failed) = await ClaimPackage.SaveAsync(_photoProvider, target.Source.Id, target.OrderId, target.Source.PhotoId, PackageRoot);
            if (photos + videos > 0) OpenFolder(folder);
            _onNotify?.Invoke(photos + videos + failed == 0 ? "Đã chép nội dung. Đơn này chưa có ảnh, video nào."
                : $"Đã tải {photos} ảnh, {videos} video và chép nội dung. Dán vào ô khiếu nại trên sàn." + (failed > 0 ? $" Còn {failed} tệp chưa tải được." : ""), photos + videos == 0 || failed > 0);
        }
        catch (Exception e) when (e is System.IO.IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        { _onNotify?.Invoke("Đã chép nội dung nhưng chưa lưu được ảnh, video: " + e.Message, true); }
    }

    [RelayCommand]
    public void CopyText(ComplaintRowViewModel? row = null)
    {
        if ((row ?? SelectedRow) is not { } target || _clipboard is null) return;
        _clipboard.SetText(DraftText(target.Source));
        _onNotify?.Invoke($"Đã chép nội dung khiếu nại đơn {target.OrderId}. Dán vào ô khiếu nại trên sàn.", false);
    }

    [RelayCommand]
    public async Task RemoveComplaintAsync(ComplaintRowViewModel? row = null)
    {
        var target = row ?? SelectedRow;
        if (!CanWrite || target is null || _editService is null || _dialogService is null) return;
        if (!_dialogService.ConfirmBulkAction("Bỏ khiếu nại", 1, $"Bỏ đơn {target.OrderId} khỏi bảng Khiếu nại (xóa trạng thái, ngày và ghi chú khiếu nại).")) return;
        var r = await _editService.SetFieldAsync(target.Source.Id, EditField.ComplaintStatus, "", expectedOld: target.ComplaintStatus);
        await OrderEditHelper.HandleResultAsync(r, _onDataChangedAsync, _onNotify);
    }

    [RelayCommand]
    public void OpenDetail(ComplaintRowViewModel? row = null)
    {
        var target = row ?? SelectedRow;
        if (target is not null) _onOpenDetail?.Invoke(target.Source);
    }
}
