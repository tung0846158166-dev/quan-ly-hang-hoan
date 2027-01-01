using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using QuanLyHangHoan.App.Services;
using QuanLyHangHoan.Core.Alerts;
using QuanLyHangHoan.Core.Models;
using QuanLyHangHoan.Data;

namespace QuanLyHangHoan.App.ViewModels;

public sealed record SortOptionItem(string Key, string Label);

public enum ReturnTableScope
{
    All,
    ShopeeReturn,
    ShopeeCancelled,
    TikTokReturn,
    /// <summary>Bảng đơn mới: các đơn tạo tay / quét tạo từ điện thoại (đánh dấu NewOrderMarker), nằm sẵn ở bảng chính.</summary>
    NewCreated,
    /// <summary>Đơn ngoài sàn (Facebook, Zalo, tại shop...): chủ shop tự tạo bằng form tạo nhanh (27/11/2026).</summary>
    OffPlatform,
    /// <summary>Màn "Hàng hoàn" gộp (18/12/2026): mọi sàn, mọi loại đơn trong một bảng, chia theo chặng (<see cref="ReturnOrdersViewModel.Stage"/>).</summary>
    Returns
}

public sealed partial class OrderTypeChipItem : ObservableObject
{
    public OrderTypeChipItem(string key, string label)
    {
        Key = key;
        Label = label;
    }

    public string Key { get; }
    public string Label { get; }

    [ObservableProperty]
    private int _count;

    [ObservableProperty]
    private bool _isSelected;

    public string DisplayText => $"{Label} ({Count:N0})";
    /// <summary>Loại không có đơn nào thì ẩn nút cho gọn (trừ "tất cả" và nút đang chọn).</summary>
    public bool IsShown => Key == "all" || Count > 0 || IsSelected;

    partial void OnCountChanged(int value)
    {
        OnPropertyChanged(nameof(DisplayText));
        OnPropertyChanged(nameof(IsShown));
    }
    partial void OnIsSelectedChanged(bool value) => OnPropertyChanged(nameof(IsShown));
}

public sealed partial class ReturnOrdersViewModel : ObservableObject, IPageVisibilityAware
{
    // trang ẩn: giữ trang đơn mới nhất, mở ra mới đưa lên bảng (27/11/2026: hết lag khi cập nhật)
    private bool _pageVisible = true;
    private IReadOnlyList<ReturnOrderRowViewModel>? _pendingVisible;
    public bool HasPendingRows => _pendingVisible is not null;
    public void SetPageVisible(bool visible)
    {
        _pageVisible = visible;
        if (visible && _pendingVisible is { } p) { _pendingVisible = null; ShowRows(p); }
    }

    private readonly IReturnOrderProvider _provider;
    private readonly AlertPolicy _alertPolicy;
    private readonly Action<string, string, string>? _onOpenPhoto;
    private readonly IOrderEditService? _editService;
    private readonly IOrderActionDialogService? _dialogService;
    private readonly Func<Task>? _onDataChangedAsync;
    private readonly Action<IReadOnlyList<(string OrderId, string Tracking)>>? _onOrdersDeleted;
    private readonly Action<string, bool>? _onNotify;
    private readonly Action<Order>? _onOpenDetail;
    private readonly Services.IOrderExportService? _exportService;
    private readonly Services.INewOrderCreator? _newOrderCreator;
    private readonly Services.INewOrderDialogService? _newOrderDialog;
    private readonly WriteGate _writeGate;
    private readonly Func<Core.Stats.ProductCatalog>? _productCatalog;
    private readonly IClipboardService? _clipboard;
    private List<ReturnOrderRowViewModel> _allRows = [];
    /// <summary>Dòng của bảng theo mã nội bộ (dùng cho thao tác từ kết quả tìm kiếm).</summary>
    public ReturnOrderRowViewModel? FindRow(string id) => _allRows.FirstOrDefault(r => r.Source.Id == id);
    private IReadOnlyList<ReturnOrderRowViewModel> _selectedRows = Array.Empty<ReturnOrderRowViewModel>();
    private long _lastLoadMs;
    private bool _suppressFilterRefresh;

    public ReturnOrdersViewModel(
        IReturnOrderProvider provider,
        ReturnTableScope scope = ReturnTableScope.All,
        AlertPolicy? alertPolicy = null,
        Action<string, string, string>? onOpenPhoto = null,
        IOrderEditService? editService = null,
        IOrderActionDialogService? dialogService = null,
        Func<Task>? onDataChangedAsync = null,
        Action<IReadOnlyList<(string OrderId, string Tracking)>>? onOrdersDeleted = null,
        Action<string, bool>? onNotify = null,
        Action<Order>? onOpenDetail = null,
        Services.IOrderExportService? exportService = null,
        Services.INewOrderCreator? newOrderCreator = null,
        Services.INewOrderDialogService? newOrderDialog = null,
        bool loadInitialData = true,
        WriteGate? writeGate = null,
        Func<Core.Stats.ProductCatalog>? productCatalog = null,
        IClipboardService? clipboard = null)
    {
        _provider = provider;
        _clipboard = clipboard;
        _productCatalog = productCatalog;
        _newOrderCreator = newOrderCreator;
        _newOrderDialog = newOrderDialog;
        _exportService = exportService;
        _writeGate = writeGate ?? WriteGate.AlwaysOpen;
        if (!ReferenceEquals(_writeGate, WriteGate.AlwaysOpen))
        {
            _writeGate.Changed += OnWriteGateChanged;
        }
        Scope = scope;
        _alertPolicy = alertPolicy ?? AlertThresholds.MainPolicy;
        _onOpenPhoto = onOpenPhoto;
        _editService = editService;
        _dialogService = dialogService;
        _onDataChangedAsync = onDataChangedAsync;
        _onOrdersDeleted = onOrdersDeleted;
        _onNotify = onNotify;
        _onOpenDetail = onOpenDetail;

        SortOptions =
        [
            new SortOptionItem("import_desc", "Mới nạp (Mới → Cũ)"),   // mặc định: đơn mới nạp nhất lên đầu (chủ dự án 26/11/2026)
            new SortOptionItem("default", "Theo STT"),
            new SortOptionItem("alert_desc", "Cảnh báo: Đỏ → Vàng → An toàn"),
            new SortOptionItem("return_desc", "Ngày hoàn (Mới → Cũ)"),
            new SortOptionItem("return_asc", "Ngày hoàn (Cũ → Mới)"),
            new SortOptionItem("recv_desc", "Nhận tại kho (Mới → Cũ)"),
            new SortOptionItem("recv_asc", "Nhận tại kho (Cũ → Mới)"),
            new SortOptionItem("ship_desc", "Ngày giao (Mới → Cũ)"),
            new SortOptionItem("price_desc", "Giá trị (Cao → Thấp)"),
            new SortOptionItem("arrived_asc", "Về shop lâu nhất trước")
        ];
        _selectedSortOption = SortOptions[0];

        OrderTypeChips = BuildOrderTypeChips(scope);
        UpdateOrderTypeChipSelection();

        if (loadInitialData) LoadOrders(_provider.GetReturnOrders(40));   // app thật: bỏ qua, MainViewModel nạp một lần duy nhất (tránh tải cả CSDL nhiều lần lúc khởi động)
    }

    public ReturnTableScope Scope { get; }
    public IReadOnlyList<SortOptionItem> SortOptions { get; }
    public IReadOnlyList<OrderTypeChipItem> OrderTypeChips { get; }
    public bool CanWrite => _writeGate.CanWrite;
    public string? WriteDisabledTooltip => _writeGate.TooltipReason;

    private void OnWriteGateChanged()
    {
        OnPropertyChanged(nameof(CanWrite));
        OnPropertyChanged(nameof(WriteDisabledTooltip));
        CreateNewOrderCommand.NotifyCanExecuteChanged();
        CreatePlatformOrderCommand.NotifyCanExecuteChanged();
        ReceiveRowCommand.NotifyCanExecuteChanged();
        ChangeStatusCommand.NotifyCanExecuteChanged();
        EditUserNoteCommand.NotifyCanExecuteChanged();
        EditNoteCommand.NotifyCanExecuteChanged();
        ToggleWatchlistCommand.NotifyCanExecuteChanged();
        ArchiveRowCommand.NotifyCanExecuteChanged();
        DeleteRowCommand.NotifyCanExecuteChanged();
        BulkMarkReceivedCommand.NotifyCanExecuteChanged();
        BulkArchiveCommand.NotifyCanExecuteChanged();
        BulkWatchlistCommand.NotifyCanExecuteChanged();
        BulkDeleteCommand.NotifyCanExecuteChanged();
        HandleDeleteKeyCommand.NotifyCanExecuteChanged();
        BulkComplainCommand.NotifyCanExecuteChanged();
        BulkNotNeededCommand.NotifyCanExecuteChanged();
        MarkAllOldCancelsNotNeededCommand.NotifyCanExecuteChanged();
        MarkDirtyRowCommand.NotifyCanExecuteChanged(); MarkTornRowCommand.NotifyCanExecuteChanged(); UnmarkDefectRowCommand.NotifyCanExecuteChanged();
        MarkWrongRowCommand.NotifyCanExecuteChanged(); MarkMissingRowCommand.NotifyCanExecuteChanged(); MarkEmptyRowCommand.NotifyCanExecuteChanged();
        ComplainRowCommand.NotifyCanExecuteChanged();
    }


    /// <summary>Khiếu nại một đơn: trạng thái "Đang xử lý", đơn hiện ở bảng Khiếu nại (chủ dự án 26/11/2026).</summary>
    [RelayCommand(CanExecute = nameof(CanWrite))]
    public async Task ComplainRowAsync(ReturnOrderRowViewModel? row = null)
    {
        var target = row ?? SelectedRow;
        if (target is null) return;
        await ComplainAsync([target]);
    }

    /// <summary>Hàng BẨN / RÁCH (08/12/2026): đánh dấu cả đơn; bấm chuột phải trên một dòng đang chọn thì áp cho mọi dòng đang chọn.</summary>
    [RelayCommand(CanExecute = nameof(CanWrite))]
    public Task MarkDirtyRowAsync(ReturnOrderRowViewModel? row = null) => SetDefectAsync(row, "Bẩn");
    [RelayCommand(CanExecute = nameof(CanWrite))]
    public Task MarkTornRowAsync(ReturnOrderRowViewModel? row = null) => SetDefectAsync(row, "Rách");
    [RelayCommand(CanExecute = nameof(CanWrite))]
    public Task UnmarkDefectRowAsync(ReturnOrderRowViewModel? row = null) => SetDefectAsync(row, "");

    /// <summary>Mở kiện thấy sai / thiếu / túi rỗng (27/12/2026): đánh dấu VÀ đưa sang Khiếu nại luôn (đơn ngoài sàn không có nơi khiếu nại nên chỉ đánh dấu).</summary>
    [RelayCommand(CanExecute = nameof(CanWrite))]
    public Task MarkWrongRowAsync(ReturnOrderRowViewModel? row = null) => SetDefectAsync(row, ProblemKinds.Wrong, complain: true);
    [RelayCommand(CanExecute = nameof(CanWrite))]
    public Task MarkMissingRowAsync(ReturnOrderRowViewModel? row = null) => SetDefectAsync(row, ProblemKinds.Missing, complain: true);
    [RelayCommand(CanExecute = nameof(CanWrite))]
    public Task MarkEmptyRowAsync(ReturnOrderRowViewModel? row = null) => SetDefectAsync(row, ProblemKinds.Empty, complain: true);

    /// <summary>Chép nội dung khiếu nại soạn sẵn (mã đơn, sản phẩm, giờ nhận, lỗi) để dán lên sàn.</summary>
    [RelayCommand]
    public void CopyComplaintText(ReturnOrderRowViewModel? row = null)
    {
        if ((row ?? SelectedRow) is not { } target || _clipboard is null) return;
        _clipboard.SetText(ComplaintsViewModel.DraftText(target.Source));
        _onNotify?.Invoke($"Đã chép nội dung khiếu nại đơn {target.Source.OrderId}. Dán vào ô khiếu nại trên sàn.", false);
    }

    private async Task<EditResult> MarkAndComplainAsync(Order o, string value)
    {
        var marked = await _editService!.SetDefectAsync(o.Id, value);
        if (marked.Kind != EditKind.Saved || o.ComplaintStatus.Length > 0 || Core.Models.OffPlatform.Is(o)) return marked;
        var filed = await _editService.SetComplaintAsync(o.Id, ComplaintStatuses.Processing, value, expectedOld: "");
        return filed.Kind == EditKind.Saved ? filed : new EditResult(EditKind.Invalid, $"Đã đánh dấu {value} nhưng chưa chuyển sang Khiếu nại: {filed.Message}");
    }

    private async Task SetDefectAsync(ReturnOrderRowViewModel? row, string value, bool complain = false)
    {
        if (!CanWrite || _editService is null) return;
        var target = row ?? SelectedRow;
        if (target is null) return;
        var bulk = GetBulkTargets();
        var targets = bulk.Contains(target) ? bulk.Where(r => r.Source.Defect != value).ToList() : (target.Source.Defect != value ? [target] : new List<ReturnOrderRowViewModel>());
        if (targets.Count == 0) { _onNotify?.Invoke(value.Length == 0 ? "Đơn chưa được đánh dấu có vấn đề." : $"Đơn đã được đánh dấu {value}.", false); return; }
        var (saved, _, _) = await OrderEditHelper.RunBulkAsync(targets, r => complain ? MarkAndComplainAsync(r.Source, value) : _editService.SetDefectAsync(r.Source.Id, value), _onDataChangedAsync, _onNotify);
        if (saved > 0) _onNotify?.Invoke(value.Length == 0 ? $"Đã bỏ đánh dấu {saved:N0} đơn." : $"Đã đánh dấu {saved:N0} đơn: {value} (xem ở tab Có vấn đề{(complain ? " và Khiếu nại" : "")}).", false);
    }

    /// <summary>Khiếu nại TẤT CẢ các dòng đang chọn (đơn đã khiếu nại thì giữ nguyên trạng thái).</summary>
    [RelayCommand(CanExecute = nameof(CanWrite))]
    public Task BulkComplainAsync() => ComplainAsync(GetBulkTargets());

    private async Task ComplainAsync(IReadOnlyList<ReturnOrderRowViewModel> picked)
    {
        if (!CanWrite || _editService is null) return;
        var targets = picked.Where(r => r.ComplaintStatus.Length == 0).ToList();
        if (targets.Count == 0)
        {
            _onNotify?.Invoke(picked.Count == 0 ? "Chưa chọn đơn nào." : "Các đơn đã chọn đều đang ở bảng Khiếu nại.", false);
            return;
        }
        // chủ dự án 27/11/2026: khiếu nại phải có lý do (nhiều đơn: một lý do cho tất cả)
        var first = targets[0];
        var received = targets.All(r => !AlertThresholds.IsOrderPending(r.Status));
        var reason = ComplaintsViewModel.AskReason(_dialogService, "⚖️ Lý do khiếu nại",
            targets.Count == 1 ? $"Mã đơn: {first.Source.OrderId}  •  MVĐ: {first.Source.Track}" : $"{targets.Count:N0} đơn đang chọn (cùng một lý do) • trạng thái \"Đang xử lý\"",
            "Chọn nhanh, cần thì ghi thêm:", _onNotify, ClaimReasons.ForClaim(received),
            // kiện chưa về kho, chỉ một đơn: chọn sẵn lý do đúng với đường đi của kiện
            targets.Count == 1 && !received ? ClaimReasons.Suggest(first.Source.Progress.Shipped is not null, first.Source.Progress.Delivered || first.Source.Progress.Reviewed, first.Source.Progress.Refunded is not null) : "");
        if (reason is null) return;
        var (saved, _, _) = await OrderEditHelper.RunBulkAsync(
            targets,
            r => _editService.SetComplaintAsync(r.Source.Id, ComplaintStatuses.Processing, reason, expectedOld: ""),
            _onDataChangedAsync,
            _onNotify);
        if (saved > 0) _onNotify?.Invoke($"Đã chuyển {saved:N0} đơn sang tab Khiếu nại.", false);
    }

    [ObservableProperty]
    private bool _isDemoMode;

    public bool ShowPlatformFilter => Scope is ReturnTableScope.All or ReturnTableScope.NewCreated or ReturnTableScope.Returns;
    public bool ShowCreateButton => Scope is ReturnTableScope.NewCreated or ReturnTableScope.OffPlatform or ReturnTableScope.Returns;
    public string CreateButtonText => Scope == ReturnTableScope.Returns ? "Thêm đơn ngoài sàn" : Scope == ReturnTableScope.OffPlatform ? "➕ Tạo đơn ngoài sàn (Ctrl+N)" : "➕ Tạo đơn mới";
    public bool ShowOrderTypeFilter => Scope is ReturnTableScope.TikTokReturn or ReturnTableScope.ShopeeReturn or ReturnTableScope.Returns;

    public string ScreenTitle => Scope switch
    {
        ReturnTableScope.ShopeeReturn => "🟠 Shopee — Hoàn hàng",
        ReturnTableScope.ShopeeCancelled => "🚫 Shopee — Đơn hủy",
        ReturnTableScope.TikTokReturn => "⚫ TikTok — Hoàn hàng",
        ReturnTableScope.NewCreated => "📥 Bảng đơn mới",
        ReturnTableScope.OffPlatform => "🏪 Đơn ngoài sàn",
        _ => "🚚 Bảng Hàng Hoàn Về"
    };

    public string ScreenSubtitle => Scope switch
    {
        ReturnTableScope.ShopeeReturn =>
            $"Bao gồm mọi đơn Shopee không phải \"{OrderTypeNames.Cancelled}\" (Trả hàng/Hoàn tiền & Giao không thành công) • {AlertRuleDescription}",
        ReturnTableScope.ShopeeCancelled =>
            $"Bộ lọc đơn Shopee có loại \"{OrderTypeNames.Cancelled}\" trên bảng đơn chung • Vàng > {AlertThresholds.YellowHours:0}h • Đỏ > {AlertThresholds.RedHours:0}h kể từ lúc XÁC NHẬN HỦY (đơn hủy không có giờ về shop)",
        ReturnTableScope.TikTokReturn =>
            $"Hiển thị tất cả loại đơn TikTok (THẤT THOÁT, Trả hàng/Hoàn tiền, Giao không thành công, Chỉ hoàn tiền) • {AlertRuleDescription}",
        ReturnTableScope.NewCreated =>
            $"Đơn tạo tay hoặc quét tạo từ điện thoại, nằm sẵn ở bảng chính. Bấm \"➕ Tạo đơn mới\" để thêm • {AlertRuleDescription}",
        ReturnTableScope.OffPlatform =>
            $"Đơn bán qua Facebook, Zalo, tại shop... (không có trên sàn). Tạo nhanh từ dữ liệu sản phẩm sẵn có; không mã vận đơn thì tự sinh mã NS... để quét nhận • {AlertRuleDescription}",
        _ => AlertRuleDescription
    };

    public string AlertRuleDescription =>
        $"Vàng > {AlertThresholds.YellowHours:0}h • Đỏ > {AlertThresholds.RedHours:0}h kể từ lúc hàng về chưa xử lý";

    // 26/12/2026: GIỮ MỘT danh sách cố định cho bảng và chỉ thay từng dòng bên trong (Replace/Add/Remove).
    // Trước đây mỗi lần đổi tab/trang là một danh sách mới => DataGrid dựng lại toàn bộ dòng (~0,3 giây đơ); nay nó tái dùng các dòng đã dựng.
    private readonly System.Collections.ObjectModel.ObservableCollection<ReturnOrderRowViewModel> _window = [];
    public IReadOnlyList<ReturnOrderRowViewModel> VisibleOrders => _window;

    private void ShowRows(IReadOnlyList<ReturnOrderRowViewModel> page)
    {
        OnPropertyChanging(nameof(VisibleOrders));
        var n = Math.Min(_window.Count, page.Count);
        for (var i = 0; i < n; i++) if (!ReferenceEquals(_window[i], page[i])) _window[i] = page[i];
        while (_window.Count > page.Count) _window.RemoveAt(_window.Count - 1);
        for (var i = n; i < page.Count; i++) _window.Add(page[i]);
        OnPropertyChanged(nameof(VisibleOrders));
    }

    [ObservableProperty]
    private ReturnOrderRowViewModel? _selectedRow;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasMultipleSelected))]
    [NotifyPropertyChangedFor(nameof(HasAnySelected))]
    private int _selectedCount;

    public bool HasMultipleSelected => SelectedCount > 1;
    public bool HasAnySelected => SelectedCount > 0;
    public IReadOnlyList<ReturnOrderRowViewModel> SelectedRows => _selectedRows;

    // ---- Xuất Excel/CSV (chỉ đọc dữ liệu đơn; xem OrderExportService) ----
    [ObservableProperty] private string _exportStatus = "";
    [ObservableProperty] private bool _exportStatusIsError;
    [ObservableProperty] private bool _isExporting;

    [RelayCommand]
    private Task ExportVisibleAsync(string? format) => ExportAsync(_filtered.Select(r => r.Source).ToList(), format);   // xuất tất cả đơn đã lọc, không chỉ trang đang xem

    [RelayCommand]
    private Task ExportSelectedAsync(string? format) => ExportAsync(SelectedRows.Select(r => r.Source).ToList(), format);

    /// <summary>Excel tổng hợp sản phẩm (gộp tên/màu/size + mã đơn) của mọi đơn đang lọc — cho kế toán nhập kho.</summary>
    [RelayCommand]
    private async Task ExportProductSummaryAsync()
    {
        if (_exportService is null || IsExporting) return;
        IsExporting = true;
        ExportStatus = "Đang xuất...";
        ExportStatusIsError = false;
        try
        {
            var src = (SelectedRows.Count > 1 ? SelectedRows : _filtered).Select(r => r.Source).ToList();
            var r = await _exportService.ExportProductSummaryAsync(src, SourceTableName);
            ExportStatus = r.Message;
            ExportStatusIsError = !r.Ok && !r.Cancelled;
            _onNotify?.Invoke(r.Message, ExportStatusIsError);
        }
        finally { IsExporting = false; }
    }

    private async Task ExportAsync(IReadOnlyList<Order> orders, string? format)
    {
        if (_exportService is null || IsExporting) return;
        IsExporting = true;
        ExportStatus = "Đang xuất...";
        ExportStatusIsError = false;
        try
        {
            var fmt = string.Equals(format, "csv", StringComparison.OrdinalIgnoreCase) ? Services.ExportFormat.Csv : Services.ExportFormat.Xlsx;
            var r = await _exportService.ExportAsync(orders, SourceTableName, fmt);
            ExportStatus = r.Message;
            ExportStatusIsError = !r.Ok && !r.Cancelled;
            if (!r.Cancelled) _onNotify?.Invoke(r.Message, !r.Ok);
        }
        finally { IsExporting = false; }
    }

    public string SourceTableName => Scope switch
    {
        ReturnTableScope.ShopeeReturn => "Shopee - Hoàn hàng",
        ReturnTableScope.ShopeeCancelled => "Shopee - Đơn hủy",
        ReturnTableScope.TikTokReturn => "TikTok - Hoàn hàng",
        ReturnTableScope.NewCreated => "Bảng đơn mới",
        ReturnTableScope.OffPlatform => "Đơn ngoài sàn",
        ReturnTableScope.Returns => "Hàng hoàn",
        _ => "Bảng chính"
    };

    /// <summary>"➕ Tạo đơn mới": hỏi thông tin, tạo thẳng vào bảng chính, tải lại và chọn đúng đơn vừa tạo.</summary>
    [RelayCommand(CanExecute = nameof(CanWrite))]
    public async Task CreateNewOrderAsync()
    {
        if (!CanWrite) return;
        if (_newOrderCreator is null || _newOrderDialog is null) { _onNotify?.Invoke("Chưa sẵn sàng tạo đơn.", true); return; }
        if (Scope is ReturnTableScope.OffPlatform or ReturnTableScope.Returns) { await CreateOffPlatformAsync(); return; }
        await CreatePlatformOrderAsync();
    }

    /// <summary>Tạo tay một đơn Shopee / TikTok (form cũ của Bảng đơn mới; nút thứ hai ở màn Hàng hoàn).</summary>
    [RelayCommand(CanExecute = nameof(CanWrite))]
    public async Task CreatePlatformOrderAsync()
    {
        if (!CanWrite) return;
        if (_newOrderCreator is null || _newOrderDialog is null) { _onNotify?.Invoke("Chưa sẵn sàng tạo đơn.", true); return; }
        var input = _newOrderDialog.Ask();
        if (input is null) return;                                   // hủy: không làm gì
        Data.NewOrderResult result;
        try { result = await _newOrderCreator.CreateAsync(input); }
        catch (Exception ex) { _onNotify?.Invoke("Không tạo được đơn: " + ex.Message, true); return; }
        if (!result.Ok)
        {
            _onNotify?.Invoke(result.Outcome == "duplicate" ? "⚠️ " + result.Message : "Không tạo được đơn: " + result.Message, true);
            return;
        }
        if (_onDataChangedAsync is not null) await _onDataChangedAsync();
        SelectOrder(result.OrderId, result.Code);
        _onNotify?.Invoke($"✅ Đã tạo đơn {result.Code} ({result.Platform})", false);
    }

    /// <summary>
    /// Đơn ngoài sàn: mở form tạo nhanh (gợi ý sản phẩm từ dữ liệu sẵn có). Form tự gửi tạo từng đơn (có "Tạo & nhập đơn tiếp");
    /// đóng form thì tải lại một lần và chọn đơn vừa tạo cuối cùng.
    /// </summary>
    private async Task CreateOffPlatformAsync()
    {
        Core.Stats.ProductCatalog catalog;
        try { catalog = _productCatalog?.Invoke() ?? Core.Stats.ProductCatalog.Build(_allRows.Select(r => r.Source)); }
        catch { catalog = Core.Stats.ProductCatalog.Empty; }
        var form = new OffPlatformOrderFormViewModel(catalog) { Create = _newOrderCreator!.CreateAsync };
        await _newOrderDialog!.RunOffPlatformAsync(form);
        if (form.Created.Count == 0) return;
        if (_onDataChangedAsync is not null) await _onDataChangedAsync();
        var last = form.Created[^1];
        SelectOrder(last.OrderId, last.Code);
        _onNotify?.Invoke(form.Created.Count == 1 ? $"✅ Đã tạo đơn ngoài sàn {last.Code}" : $"✅ Đã tạo {form.Created.Count:N0} đơn ngoài sàn", false);
    }

    /// <summary>Giao diện nghe sự kiện này để bỏ chọn mọi dòng trên lưới (nút "Bỏ chọn", phím Esc).</summary>
    public event Action? ClearSelectionRequested;

    [RelayCommand]
    private void ClearSelection()
    {
        ClearSelectionRequested?.Invoke();
        // Không có giao diện (test/demo không hiển thị lưới): vẫn đặt lại trạng thái chọn.
        if (ClearSelectionRequested is null) UpdateSelectedRows(null);
    }

    public void UpdateSelectedRows(IEnumerable<ReturnOrderRowViewModel>? rows)
    {
        _selectedRows = rows?.ToList() ?? [];
        SelectedCount = _selectedRows.Count;
    }

    [ObservableProperty]
    private string _platformFilter = "all"; // "all" | PlatformNames.Shopee | PlatformNames.TikTok

    [ObservableProperty]
    private string _orderTypeFilter = "all";

    [ObservableProperty]
    private string _statusFilter = "all"; // "all" | "pending" | "received" | "yellow" | "red" | "lost" | "unneeded"

    [ObservableProperty]
    private string _searchText = string.Empty;

    // ---- Bộ lọc nâng cao (theo cột) ----
    [ObservableProperty] private bool _showAdvancedFilters;
    [ObservableProperty] private string _productFilter = string.Empty;
    [ObservableProperty] private string _carrierFilter = AllCarriers;
    [ObservableProperty] private string _photoFilter = "all"; // all | with | without
    [ObservableProperty] private DateTime? _dateFrom;
    [ObservableProperty] private DateTime? _dateTo;
    // lọc theo ngày nhận tại kho (chủ dự án 27/11/2026)
    [ObservableProperty] private DateTime? _recvDateFrom;
    [ObservableProperty] private DateTime? _recvDateTo;
    // lọc theo giờ hàng về shop (cột "Giờ hàng về shop", chủ dự án 28/11/2026)
    [ObservableProperty] private DateTime? _arrivedFrom;
    [ObservableProperty] private DateTime? _arrivedTo;
    public const string ArrivedAll = "Giờ về: tất cả";
    public const string ArrivedYes = "Đã về shop";
    public const string ArrivedNo = "Chưa về shop";
    public IReadOnlyList<string> ArrivedOptions { get; } = [ArrivedAll, ArrivedYes, ArrivedNo];
    [ObservableProperty] private string _arrivedOption = ArrivedAll;
    // ---- Bộ lọc gọn (chủ dự án 28/11/2026): MỘT ô chọn loại ngày + MỘT ô lịch chọn khoảng ngày
    public const string DateByReturn = "Ngày hoàn / hủy";
    public const string DateByArrived = "Giờ hàng về shop";
    public const string DateByRecv = "Ngày nhận kho";
    public IReadOnlyList<string> DateFieldOptions { get; } = [DateByReturn, DateByArrived, DateByRecv];
    [ObservableProperty] private string _dateField = DateByReturn;
    [ObservableProperty] private DateTime? _rangeFrom;
    [ObservableProperty] private DateTime? _rangeTo;
    partial void OnDateFieldChanged(string value) => ApplyDateRange();
    partial void OnRangeFromChanged(DateTime? value) => ApplyDateRange();
    partial void OnRangeToChanged(DateTime? value) => ApplyDateRange();

    /// <summary>Đưa khoảng ngày vào đúng cột theo loại ngày đang chọn; hai cột còn lại bỏ lọc.</summary>
    private void ApplyDateRange()
    {
        var was = _suppressFilterRefresh;
        _suppressFilterRefresh = true;
        try
        {
            DateFrom = DateField == DateByReturn ? RangeFrom : null;
            DateTo = DateField == DateByReturn ? RangeTo : null;
            ArrivedFrom = DateField == DateByArrived ? RangeFrom : null;
            ArrivedTo = DateField == DateByArrived ? RangeTo : null;
            RecvDateFrom = DateField == DateByRecv ? RangeFrom : null;
            RecvDateTo = DateField == DateByRecv ? RangeTo : null;
        }
        finally { _suppressFilterRefresh = was; }
        AdvancedFilterChanged();
    }

    /// <summary>Hai lựa chọn "đã về / chưa về shop" nằm chung ô Trạng thái kiện (bộ lọc gọn 28/11/2026).</summary>
    public const string StatusArrivedYes = "📦 Đã về shop (có giờ hàng về)";
    public const string StatusArrivedNo = "🚚 Chưa về shop";

    partial void OnArrivedFromChanged(DateTime? value) => AdvancedFilterChanged();
    partial void OnArrivedToChanged(DateTime? value) => AdvancedFilterChanged();
    partial void OnArrivedOptionChanged(string value) => AdvancedFilterChanged();
    [ObservableProperty] private ObservableCollection<string> _carrierOptions = [AllCarriers];

    public const string AllCarriers = "Tất cả ĐVVC";

    // ---- Lọc theo cột "Trạng thái kiện" (trạng thái trên sàn), chủ dự án 26/11/2026 ----
    public const string AllPlatformStatuses = "Tất cả trạng thái kiện";
    public const string EmptyPlatformStatus = "(Trống)";
    [ObservableProperty] private string _platformStatusFilter = AllPlatformStatuses;
    [ObservableProperty] private ObservableCollection<string> _platformStatusOptions = [AllPlatformStatuses];
    partial void OnPlatformStatusFilterChanged(string value) => AdvancedFilterChanged();

    private void RebuildPlatformStatusOptions()
    {
        var all = _allRows.Select(r => r.PlatformStatus?.Trim() ?? string.Empty).ToList();
        var set = all.Where(c => c.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(c => c, StringComparer.CurrentCultureIgnoreCase).ToList();
        if (all.Any(c => c.Length == 0)) set.Add(EmptyPlatformStatus);
        var keep = PlatformStatusFilter;
        if (PlatformStatusOptions.SequenceEqual([AllPlatformStatuses, StatusArrivedYes, StatusArrivedNo, .. set])) return;
        PlatformStatusOptions = new ObservableCollection<string>([AllPlatformStatuses, StatusArrivedYes, StatusArrivedNo, .. set]);
        PlatformStatusFilter = PlatformStatusOptions.Contains(keep) ? keep : AllPlatformStatuses;
    }
    public IReadOnlyList<string> PhotoOptions { get; } = ["Ảnh: tất cả", "Có ảnh", "Chưa có ảnh"];

    [ObservableProperty] private string _photoOption = "Ảnh: tất cả";

    /// <summary>Số bộ lọc nâng cao đang bật (hiện trên nút Bộ lọc).</summary>
    public int AdvancedFilterCount =>
        (ProductFilter.Trim().Length > 0 ? 1 : 0)
        + (CarrierFilter != AllCarriers ? 1 : 0)
        + (PlatformStatusFilter != AllPlatformStatuses ? 1 : 0)
        + (PhotoFilter != "all" ? 1 : 0)
        + (DateFrom.HasValue || DateTo.HasValue ? 1 : 0)
        + (RecvDateFrom.HasValue || RecvDateTo.HasValue ? 1 : 0)
        + (ArrivedFrom.HasValue || ArrivedTo.HasValue || ArrivedOption != ArrivedAll ? 1 : 0);

    public string AdvancedFilterButtonText => AdvancedFilterCount == 0 ? "🔎 Bộ lọc" : $"🔎 Bộ lọc ({AdvancedFilterCount})";

    private void AdvancedFilterChanged()
    {
        OnPropertyChanged(nameof(AdvancedFilterCount));
        OnPropertyChanged(nameof(AdvancedFilterButtonText));
        if (!_suppressFilterRefresh) ApplyFiltersAndSort();
    }

    partial void OnProductFilterChanged(string value) => AdvancedFilterChanged();
    partial void OnCarrierFilterChanged(string value) => AdvancedFilterChanged();
    partial void OnPhotoFilterChanged(string value) => AdvancedFilterChanged();
    partial void OnDateFromChanged(DateTime? value) => AdvancedFilterChanged();
    partial void OnDateToChanged(DateTime? value) => AdvancedFilterChanged();
    partial void OnRecvDateFromChanged(DateTime? value) => AdvancedFilterChanged();
    partial void OnRecvDateToChanged(DateTime? value) => AdvancedFilterChanged();
    partial void OnPhotoOptionChanged(string value)
        => PhotoFilter = value == "Có ảnh" ? "with" : value == "Chưa có ảnh" ? "without" : "all";

    [RelayCommand]
    private void ToggleAdvancedFilters() => ShowAdvancedFilters = !ShowAdvancedFilters;

    private bool MatchesAdvanced(ReturnOrderRowViewModel row)
    {
        if (CarrierFilter != AllCarriers && !row.Carrier.Equals(CarrierFilter, StringComparison.OrdinalIgnoreCase)) return false;
        if (PlatformStatusFilter == StatusArrivedYes) { if (row.ArrivedAtDate is null) return false; }
        else if (PlatformStatusFilter == StatusArrivedNo) { if (row.ArrivedAtDate is not null) return false; }
        else if (PlatformStatusFilter != AllPlatformStatuses)
        {
            var ps = row.PlatformStatus?.Trim() ?? string.Empty;
            if (PlatformStatusFilter == EmptyPlatformStatus ? ps.Length > 0 : !ps.Equals(PlatformStatusFilter, StringComparison.OrdinalIgnoreCase)) return false;
        }
        if (PhotoFilter == "with" && !row.HasPhoto) return false;
        if (PhotoFilter == "without" && row.HasPhoto) return false;
        if (_productKw.Length > 0 && !row.ItemsBlob.Contains(_productKw, StringComparison.Ordinal)) return false;
        if (DateFrom.HasValue || DateTo.HasValue)
        {
            var d = row.ReturnDateParsed ?? row.ArrivedAtDate ?? row.ShipDateParsed;
            if (d is null) return false;
            if (DateFrom.HasValue && d.Value.Date < DateFrom.Value.Date) return false;
            if (DateTo.HasValue && d.Value.Date > DateTo.Value.Date) return false;
        }
        if (ArrivedOption == ArrivedYes && row.ArrivedAtDate is null) return false;
        if (ArrivedOption == ArrivedNo && row.ArrivedAtDate is not null) return false;
        if (ArrivedFrom.HasValue || ArrivedTo.HasValue)
        {
            var a = row.ArrivedAtDate;
            if (a is null) return false;
            if (ArrivedFrom.HasValue && a.Value.Date < ArrivedFrom.Value.Date) return false;
            if (ArrivedTo.HasValue && a.Value.Date > ArrivedTo.Value.Date) return false;
        }
        if (RecvDateFrom.HasValue || RecvDateTo.HasValue)
        {
            var r = row.RecvDateParsed;
            if (r is null) return false;
            if (RecvDateFrom.HasValue && r.Value.Date < RecvDateFrom.Value.Date) return false;
            if (RecvDateTo.HasValue && r.Value.Date > RecvDateTo.Value.Date) return false;
        }
        return true;
    }

    private string _productKw = string.Empty;

    private void RebuildCarrierOptions()
    {
        var set = _allRows.Select(r => r.Carrier?.Trim() ?? string.Empty)
            .Where(c => c.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(c => c, StringComparer.CurrentCultureIgnoreCase).ToList();
        var keep = CarrierFilter;
        if (CarrierOptions.SequenceEqual([AllCarriers, .. set])) return;
        CarrierOptions = new ObservableCollection<string>([AllCarriers, .. set]);
        CarrierFilter = CarrierOptions.Contains(keep) ? keep : AllCarriers;
    }

    // ---- Bấm tiêu đề cột để sắp xếp: tự sắp bằng so sánh trực tiếp (nhanh với 50.000 dòng) ----
    private string? _colSortMember;
    private bool _colSortDesc;

    public bool SortByColumn(string? member, out ListSortDirection direction)
    {
        direction = ListSortDirection.Ascending;
        if (string.IsNullOrWhiteSpace(member) || ColumnComparison(member, false) is null) return false;
        if (_colSortMember == member) _colSortDesc = !_colSortDesc; else { _colSortMember = member; _colSortDesc = false; }
        direction = _colSortDesc ? ListSortDirection.Descending : ListSortDirection.Ascending;
        ApplyFiltersAndSort();
        return true;
    }

    private static Comparison<ReturnOrderRowViewModel>? ColumnComparison(string member, bool desc)
    {
        static int S(string? a, string? b) => string.Compare(a, b, StringComparison.CurrentCultureIgnoreCase);
        static int D(DateTime? a, DateTime? b) => a.HasValue && b.HasValue ? a.Value.CompareTo(b.Value) : a.HasValue ? -1 : b.HasValue ? 1 : 0;
        Comparison<ReturnOrderRowViewModel>? c = member switch
        {
            "Stt" => (a, b) => a.Stt.CompareTo(b.Stt),
            "AlertPriority" => (a, b) => { var p = a.AlertPriority.CompareTo(b.AlertPriority); return p != 0 ? p : a.ElapsedHours.CompareTo(b.ElapsedHours); },
            "Platform" => (a, b) => S(a.Platform, b.Platform),
            "OrderType" => (a, b) => S(a.OrderType, b.OrderType),
            "OrderId" => (a, b) => S(a.OrderId, b.OrderId),
            "DisplayTracking" => (a, b) => S(a.DisplayTracking, b.DisplayTracking),
            "Status" => (a, b) => S(a.Status, b.Status),
            "PlatformStatus" => (a, b) => S(a.PlatformStatus, b.PlatformStatus),
            "ShipDateParsed" => (a, b) => D(a.ShipDateParsed, b.ShipDateParsed),
            "ReturnDateParsed" => (a, b) => D(a.ReturnDateParsed, b.ReturnDateParsed),
            "ArrivedAtDate" => (a, b) => D(a.ArrivedAtDate, b.ArrivedAtDate),
            "ClaimDue" => (a, b) => D(a.ClaimDue, b.ClaimDue),
            "RecvDate" => (a, b) => S(a.RecvDate, b.RecvDate),
            "Carrier" => (a, b) => S(a.Carrier, b.Carrier),
            "ItemsSummary" => (a, b) => S(a.ItemsSummary, b.ItemsSummary),
            "TotalQty" => (a, b) => a.TotalQty.CompareTo(b.TotalQty),
            "Price" => (a, b) => a.Price.CompareTo(b.Price),
            "HasPhoto" => (a, b) => a.HasPhoto.CompareTo(b.HasPhoto),
            "NoteDisplay" => (a, b) => S(a.NoteDisplay, b.NoteDisplay),
            _ => null
        };
        if (c is null || !desc) return c;
        var asc = c;
        return (a, b) => asc(b, a);
    }

    [ObservableProperty]
    private SortOptionItem _selectedSortOption;

    [ObservableProperty]
    private bool _isLoading;

    [ObservableProperty]
    private bool _isEmpty;

    [ObservableProperty]
    private string _statusBarText = string.Empty;

    [ObservableProperty]
    private int _totalCount;

    [ObservableProperty]
    private int _visibleCount;

    [ObservableProperty]
    private int _shopeeCount;

    [ObservableProperty]
    private int _tikTokCount;

    [ObservableProperty]
    private int _pendingCount;

    [ObservableProperty]
    private int _receivedCount;

    [ObservableProperty]
    private int _yellowAlertCount;

    [ObservableProperty]
    private int _redAlertCount;

    [ObservableProperty]
    private int _lostCount;

    [ObservableProperty]
    private int _unneededCount;

    public bool IsPlatformAll => PlatformFilter == "all";
    public bool IsPlatformShopee => PlatformFilter == PlatformNames.Shopee;
    public bool IsPlatformTikTok => PlatformFilter == PlatformNames.TikTok;

    public bool IsStatusAll => StatusFilter == "all";
    public bool IsStatusPending => StatusFilter == "pending";
    public bool IsStatusReceived => StatusFilter == "received";
    public bool IsStatusYellow => StatusFilter == "yellow";
    public bool IsStatusRed => StatusFilter == "red";
    // Chờ quá lâu (27/12/2026): hai danh sách để kiểm tra, không tự đổi trạng thái
    public const string SuspectLostFilter = "suspect", OldCancelFilter = "oldcancel", NeedClaimFilter = "claim", PackedCancelFilter = "packedcancel";
    /// <summary>Hủy sau đóng gói (chủ dự án 01/01/2027): đơn hủy có người quét đóng gói mà kho chưa nhận lại hàng.</summary>
    public bool IsStatusPackedCancel => StatusFilter == PackedCancelFilter;
    [ObservableProperty] private int _packedCancelCount;
    private static bool IsPackedCancel(ReturnOrderRowViewModel row) => row.Source.PackedBy.Length > 0 && AlertThresholds.IsOrderPending(row.Status) && IsCancelledRow(row);
    /// <summary>Cần khiếu nại (27/12/2026): sàn báo đã về mà kho chưa quét, chưa khiếu nại; đơn sắp hết hạn lên đầu.</summary>
    public bool IsStatusNeedClaim => StatusFilter == NeedClaimFilter;
    [ObservableProperty] private int _needClaimCount;
    /// <summary>Số đơn đã qua 24 giờ nhưng còn trong hạn 2 ngày (của cả bảng, cho việc cần làm ở Trang chủ).</summary>
    public int ClaimSoonTotal => _allRows.Count(r => r.NeedsClaim && r.ClaimOpen && !r.ClaimTikTokOpen && r.AlertLevel == AlertLevel.Red);
    public int ClaimTikTokTotal => _allRows.Count(r => r.ClaimTikTokOpen);
    public bool IsStatusSuspectLost => StatusFilter == SuspectLostFilter;
    public bool IsStatusOldCancel => StatusFilter == OldCancelFilter;
    [ObservableProperty] private int _suspectLostCount;
    [ObservableProperty] private int _oldCancelCount;
    public bool ShowLongWaitStrip => IsStatusSuspectLost || IsStatusOldCancel || IsStatusNeedClaim;
    public string LongWaitText => IsStatusNeedClaim
        ? $"Shopee cho {ClaimWindow.Length.TotalDays:0} ngày từ lúc hàng về; TikTok tính riêng từng đơn, hạn trong app là dự kiến (đã lấy sớm 1 ngày), hạn đúng xem trên Seller Center. {_filtered.Count(r => r.ClaimOpen):N0} đơn còn hạn (gấp nhất ở trên), {_filtered.Count(r => !r.ClaimOpen):N0} đơn đã hết hạn. Tìm trong kho trước; không thấy thì bấm Khiếu nại rồi chép nội dung gửi sàn."
        : IsStatusSuspectLost
        ? $"{_filtered.Count:N0} kiện hoàn sàn báo đã về trên {LongWait.SuspectLostDays} ngày hoặc đã hoàn tiền cho khách, mà kho chưa quét nhận{(_filtered.Count(r => r.Source.RefundedAt.Length > 0) is > 0 and var paid ? $" ({paid:N0} kiện đã hoàn tiền)" : "")}. Tìm lại trong kho; không thấy thì chọn đơn rồi bấm Khiếu nại, hoặc Xuất danh sách gửi đơn vị vận chuyển."
        : $"{_filtered.Count:N0} đơn hủy chờ quá {LongWait.OldCancelDays} ngày. Hàng của đơn hủy gần như luôn về trong {LongWait.OldCancelDays} ngày, nên các đơn này nhiều khả năng không có hàng về. Xem lại rồi chuyển sang Không cần nhận để danh sách chờ gọn lại.";
    private static bool IsCancelledRow(ReturnOrderRowViewModel row) => AlertThresholds.IsCancelledOrder(row.Source);
    private static bool IsSuspectLost(ReturnOrderRowViewModel row) => LongWait.IsSuspectLost(AlertThresholds.IsOrderPending(row.Status), IsCancelledRow(row), row.ArrivedAtDate, row.EvaluatedAt, row.Source.RefundedAt.Length > 0 || row.Source.Progress.ClaimReached(row.EvaluatedAt));
    // đơn đã đóng gói có danh sách riêng: hàng đã rời kệ nên không được gom vào nút "Chuyển tất cả sang Không cần nhận"
    private static bool IsOldCancel(ReturnOrderRowViewModel row) => row.Source.PackedBy.Length == 0 && LongWait.IsOldCancel(AlertThresholds.IsOrderPending(row.Status), IsCancelledRow(row), row.ArrivedAtDate, row.EvaluatedAt);

    public bool IsStatusLost => StatusFilter == "lost";
    public bool IsStatusUnneeded => StatusFilter == "unneeded";

    public event Action? CountsUpdated;

    public static bool MatchesScope(Order order, ReturnTableScope scope)
    {
        return scope switch
        {
            ReturnTableScope.ShopeeReturn =>
                order.Platform.Equals(PlatformNames.Shopee, StringComparison.OrdinalIgnoreCase)
                && OrderTypeNames.IsShopeeReturn(order.OrderType),
            ReturnTableScope.ShopeeCancelled =>
                order.Platform.Equals(PlatformNames.Shopee, StringComparison.OrdinalIgnoreCase)
                && OrderTypeNames.IsCancelled(order.OrderType),
            ReturnTableScope.TikTokReturn =>
                order.Platform.Equals(PlatformNames.TikTok, StringComparison.OrdinalIgnoreCase),
            ReturnTableScope.NewCreated => NewOrderMarker.IsNewlyCreated(order),
            ReturnTableScope.OffPlatform => Core.Models.OffPlatform.Is(order),
            _ => true
        };
    }

    public const string StageAll = "all", StageIncoming = "incoming", StageWaiting = "waiting", StageReceived = "received", StageOther = "other";

    /// <summary>Chặng của kiện trên đường về (màn "Hàng hoàn" gộp): đang về / về shop chờ nhận / đã nhận; "Bị mất" và "Không cần nhận" chỉ có ở tab Tất cả.</summary>
    public static string StageOf(ReturnOrderRowViewModel row)
    {
        if (row.Status.Equals(ReceiveStatus.Received, StringComparison.OrdinalIgnoreCase) || row.Status.Equals("Đã nhận", StringComparison.OrdinalIgnoreCase)) return StageReceived;
        if (!AlertThresholds.IsOrderPending(row.Status)) return StageOther;
        return row.ArrivedAtDate is null ? StageIncoming : StageWaiting;
    }

    /// <summary>Chặng đang xem (tab của màn "Hàng hoàn").</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowAlertFilter))]
    [NotifyPropertyChangedFor(nameof(ShowFullStatusFilter))]
    private string _stage = StageAll;

    public bool ShowAlertFilter => Stage == StageWaiting;
    public bool ShowFullStatusFilter => Stage == StageAll;

    // số đếm của CẢ bảng, không theo bộ lọc đang chọn (dùng cho tab, menu, khay hệ thống)
    public int IncomingTotal { get; private set; }
    public int WaitingTotal { get; private set; }
    public int ReceivedTotal { get; private set; }
    public int RedTotal { get; private set; }
    public int YellowTotal { get; private set; }
    [ObservableProperty] private int _offPlatformCount;
    [ObservableProperty] private int _platformAllCount;
    public bool IsPlatformOff => PlatformFilter == OffPlatform.Name;

    partial void OnStageChanged(string value)
    {
        var was = _suppressFilterRefresh;
        _suppressFilterRefresh = true;
        try { StatusFilter = "all"; _colSortMember = null; SelectedSortOption = DefaultSort(); }
        finally { _suppressFilterRefresh = was; }
        if (!_suppressFilterRefresh) ApplyFiltersAndSort();
    }

    /// <summary>Thứ tự hợp với từng chặng: chờ nhận thì kiện để lâu nhất lên đầu, đã nhận thì mới nhận lên đầu.</summary>
    private SortOptionItem DefaultSort()
    {
        var key = Stage switch { StageWaiting => "arrived_asc", StageReceived => "recv_desc", _ => SortOptions[0].Key };
        return SortOptions.First(o => o.Key == key);
    }

    private bool InStage(ReturnOrderRowViewModel row) => Stage == StageAll || StageOf(row) == Stage;
    /// <summary>
    /// 01/01/2027: "Cần khiếu nại" và "Nghi thất lạc" ở tab Chờ nhận gồm cả kiện sàn CHƯA báo về (khách gửi quá lâu, sàn đã hoàn tiền);
    /// chính các kiện này cần khiếu nại nhất mà trước đây nằm khuất ở tab Đang về.
    /// </summary>
    private bool MatchesStage(ReturnOrderRowViewModel row) => InStage(row)
        || Stage == StageWaiting && StageOf(row) == StageIncoming && (IsStatusNeedClaim && row.NeedsClaim || IsStatusSuspectLost && IsSuspectLost(row));

    /// <summary>Chặng của một đơn trong bảng (null = bảng không có đơn đó).</summary>
    public string? StageFor(string orderId, string track) => FindRow(_allRows, orderId, track) is { } r ? StageOf(r) : null;

    private void RecalculateTotals()
    {
        int inc = 0, wait = 0, recv = 0, red = 0, yellow = 0;
        foreach (var r in _allRows)
        {
            switch (StageOf(r)) { case StageIncoming: inc++; break; case StageWaiting: wait++; break; case StageReceived: recv++; break; }
            if (r.AlertLevel == AlertLevel.Red) red++; else if (r.AlertLevel == AlertLevel.Yellow) yellow++;
        }
        IncomingTotal = inc; WaitingTotal = wait; ReceivedTotal = recv; RedTotal = red; YellowTotal = yellow;
    }

    /// <summary>Số trên nút sàn (theo chặng) và nút loại đơn (theo chặng + sàn) của màn gộp.</summary>
    private void RecalculateReturnsFacets()
    {
        if (Scope != ReturnTableScope.Returns) return;
        int all = 0, shopee = 0, tiktok = 0, off = 0, typed = 0;
        var types = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var r in _allRows)
        {
            if (!MatchesStage(r)) continue;
            all++;
            if (r.Platform.Equals(PlatformNames.Shopee, StringComparison.OrdinalIgnoreCase)) shopee++;
            else if (r.Platform.Equals(PlatformNames.TikTok, StringComparison.OrdinalIgnoreCase)) tiktok++;
            else if (OffPlatform.Is(r.Platform)) off++;
            if (!MatchesPlatform(r)) continue;
            typed++;
            var k = r.OrderType?.Trim() ?? "";
            types[k] = types.GetValueOrDefault(k) + 1;
        }
        PlatformAllCount = all; ShopeeCount = shopee; TikTokCount = tiktok; OffPlatformCount = off;
        foreach (var c in OrderTypeChips) c.Count = c.Key == "all" ? typed : types.GetValueOrDefault(c.Key);
    }

    // ---- khung chi tiết bên phải ----
    public bool HasDetail => SelectedRow is not null;
    public bool SelectedCanReceive => SelectedRow is { } r && AlertThresholds.IsOrderPending(r.Status);
    partial void OnSelectedRowChanged(ReturnOrderRowViewModel? value)
    {
        OnPropertyChanged(nameof(HasDetail));
        OnPropertyChanged(nameof(SelectedCanReceive));
    }

    /// <summary>Nhận xong một kiện (dòng, trạng thái cũ): MainViewModel hiện thông báo kèm nút Hoàn tác.</summary>
    public Action<ReturnOrderRowViewModel, string>? Received { get; set; }

    /// <summary>Nút "Đánh dấu đã nhận" ở khung chi tiết: chỉ đúng MỘT kiện đang chọn (không đụng kiện khác cùng mã đơn).</summary>
    [RelayCommand(CanExecute = nameof(CanWrite))]
    public async Task ReceiveRowAsync(ReturnOrderRowViewModel? row = null)
    {
        var target = row ?? SelectedRow;
        if (!CanWrite || target is null || _editService is null || !AlertThresholds.IsOrderPending(target.Status)) return;
        var old = target.Status;
        var result = await _editService.SetFieldAsync(target.Source.Id, EditField.Status, ReceiveStatus.Received, expectedOld: old);
        await OrderEditHelper.HandleResultAsync(result, _onDataChangedAsync, _onNotify);
        if (result.Kind == EditKind.Saved) Received?.Invoke(target, old);
    }

    partial void OnPlatformFilterChanged(string value)
    {
        OnPropertyChanged(nameof(IsPlatformOff));
        OnPropertyChanged(nameof(IsPlatformAll));
        OnPropertyChanged(nameof(IsPlatformShopee));
        OnPropertyChanged(nameof(IsPlatformTikTok));
        if (_suppressFilterRefresh) return;
        RecalculateStatusCounts();
        ApplyFiltersAndSort();
    }

    partial void OnOrderTypeFilterChanged(string value)
    {
        UpdateOrderTypeChipSelection();
        if (_suppressFilterRefresh) return;
        RecalculateStatusCounts();
        ApplyFiltersAndSort();
    }

    partial void OnStatusFilterChanged(string value)
    {
        OnPropertyChanged(nameof(IsStatusAll));
        OnPropertyChanged(nameof(IsStatusPending));
        OnPropertyChanged(nameof(IsStatusReceived));
        OnPropertyChanged(nameof(IsStatusYellow));
        OnPropertyChanged(nameof(IsStatusRed));
        OnPropertyChanged(nameof(IsStatusLost));
        OnPropertyChanged(nameof(IsStatusUnneeded));
        OnPropertyChanged(nameof(IsStatusSuspectLost));
        OnPropertyChanged(nameof(IsStatusNeedClaim));
        OnPropertyChanged(nameof(IsStatusOldCancel));
        OnPropertyChanged(nameof(IsStatusPackedCancel));
        if (_suppressFilterRefresh) return;
        ApplyFiltersAndSort();
    }

    partial void OnSearchTextChanged(string value)
    {
        if (!_suppressFilterRefresh) ApplyFiltersAndSort();
    }

    partial void OnSelectedSortOptionChanged(SortOptionItem value)
    {
        _colSortMember = null;
        if (!_suppressFilterRefresh) ApplyFiltersAndSort();
    }

    /// <summary>Dựng các dòng hiển thị (phần nặng: tính ngày, chuỗi tìm kiếm...). KHÔNG đụng giao diện nên gọi được từ luồng nền; áp kết quả bằng <see cref="LoadRows"/>.</summary>
    /// <summary>Dòng dùng lại tối đa chừng này rồi dựng mới (cảnh báo vàng/đỏ tính theo giờ).</summary>
    public static readonly TimeSpan RowReuseWindow = TimeSpan.FromMinutes(5);

    public List<ReturnOrderRowViewModel> BuildRows(IReadOnlyList<Order> orders, DateTime now, AlertPolicy? policyOverride = null)
    {
        var policy = policyOverride ?? _alertPolicy;
        var scope = Scope;
        var rows = new List<ReturnOrderRowViewModel>(orders.Count);
        // dòng của lần nạp trước (đọc bản chụp; lần nạp mới chỉ thay ở luồng giao diện)
        var previous = new Dictionary<string, ReturnOrderRowViewModel>(StringComparer.Ordinal);
        if (policyOverride is null) foreach (var r in _allRows) previous.TryAdd(r.Source.Id, r);
        var stt = 0;
        var replaced = QuanLyHangHoan.Core.Import.ReplacedTrackDetector.Find(orders);   // cảnh báo nghi sàn đổi mã vận đơn (29/11/2026)
        for (var i = 0; i < orders.Count; i++)
        {
            if (!MatchesScope(orders[i], scope)) continue;
            stt++;
            var fp = ReturnOrderRowViewModel.FingerprintOf(orders[i]);
            var hint = replaced.TryGetValue(orders[i].Id, out var sib) ? QuanLyHangHoan.Core.Import.ReplacedTrackDetector.HintText(sib) : "";
            // đơn không đổi, cùng số thứ tự, dựng chưa quá 5 phút (cảnh báo theo giờ vẫn đúng): dùng lại dòng cũ -> bảng không phải vẽ lại
            if (previous.TryGetValue(orders[i].Id, out var old) && old.Stt == stt && old.Fingerprint == fp
                && now >= old.BuiltAt && now - old.BuiltAt < RowReuseWindow && old.ReplacedHint == hint)
                rows.Add(old);
            else
                rows.Add(new ReturnOrderRowViewModel(orders[i], stt, now, policy, fp) { ReplacedHint = hint });
        }
        return rows;
    }

    public void LoadOrders(IReadOnlyList<Order> orders, DateTime? nowOverride = null, AlertPolicy? policyOverride = null)
    {
        var sw = Stopwatch.StartNew();
        var now = nowOverride ?? _provider.GetCurrentTime();
        LoadRows(BuildRows(orders, now, policyOverride), sw);
    }

    /// <summary>Áp danh sách dòng đã dựng lên bảng (nhanh: đếm, lọc, sắp xếp, dựng trang đầu). Chạy ở luồng giao diện.</summary>
    public void LoadRows(List<ReturnOrderRowViewModel> rows, Stopwatch? sw = null)
    {
        sw ??= Stopwatch.StartNew();
        var previousId = SelectedRow?.Source.Id;
        _allRows = rows;
        RebuildCarrierOptions();
        RebuildPlatformStatusOptions();
        sw.Stop();
        _lastLoadMs = sw.ElapsedMilliseconds;

        RecalculatePlatformAndOrderTypeCounts();
        RecalculateStatusCounts();
        ApplyFiltersAndSort(previousId, resetPage: false);   // nạp lại dữ liệu: giữ nguyên trang đang xem
        CountsUpdated?.Invoke();
    }

    /// <summary>Tìm dòng theo mã đơn + mã vận đơn (hoặc mã nội bộ); nếu mã vận đơn lệch thì nhận khi mã đơn chỉ có một dòng.</summary>
    public static ReturnOrderRowViewModel? FindRow(IEnumerable<ReturnOrderRowViewModel> rows, string orderId, string track)
    {
        var list = rows as IReadOnlyList<ReturnOrderRowViewModel> ?? rows.ToList();
        bool TrackMatches(ReturnOrderRowViewModel r) =>
            string.IsNullOrWhiteSpace(track)
            || r.Source.Track.Equals(track, StringComparison.OrdinalIgnoreCase)
            || r.Source.ReturnTrack.Equals(track, StringComparison.OrdinalIgnoreCase)
            || r.Source.ForwardTrack.Equals(track, StringComparison.OrdinalIgnoreCase)
            || r.Source.AltTrack.Equals(track, StringComparison.OrdinalIgnoreCase);
        var sameOrder = list.Where(r => r.OrderId.Equals(orderId, StringComparison.OrdinalIgnoreCase)).ToList();
        return sameOrder.FirstOrDefault(TrackMatches)
               ?? list.FirstOrDefault(r => r.Source.Id.Equals(orderId, StringComparison.OrdinalIgnoreCase))
               ?? (sameOrder.Count == 1 ? sameOrder[0] : null);
    }

    /// <summary>Bảng này có chứa đơn đó không (không đổi bộ lọc, không chọn).</summary>
    public bool HasRow(string orderId, string track) => FindRow(_allRows, orderId, track) is not null;

    public bool SelectOrder(string orderId, string track)
    {
        ResetAllFilters();

        var match = FindRow(_filtered, orderId, track);

        if (match is null) return false;
        GoToPageNumber(_filtered.IndexOf(match) / PageSize + 1);   // nhảy tới đúng trang chứa đơn
        SelectedRow = match;
        PendingReveal = match;
        StatusBarText = $"📍 Đang chọn đơn {match.OrderId} • {match.DisplayTracking} — dòng này được tô nổi bật trong bảng";
        RevealRequested?.Invoke(match);
        return true;
    }

    /// <summary>Dòng vừa được chọn bằng lệnh (từ Trang chủ/tìm kiếm) mà giao diện chưa cuộn tới. View xử lý rồi xóa.</summary>
    public ReturnOrderRowViewModel? PendingReveal { get; set; }

    /// <summary>Yêu cầu giao diện cuộn tới, đưa tiêu điểm và làm nổi bật dòng này.</summary>
    public event Action<ReturnOrderRowViewModel>? RevealRequested;

    [RelayCommand]
    private void SetPlatformFilter(string platform)
    {
        PlatformFilter = string.IsNullOrWhiteSpace(platform) ? "all" : platform;
    }

    [RelayCommand]
    private void SetOrderTypeFilter(string orderType)
    {
        OrderTypeFilter = string.IsNullOrWhiteSpace(orderType) ? "all" : orderType;
    }

    [RelayCommand]
    private void SetStatusFilter(string status)
    {
        StatusFilter = string.IsNullOrWhiteSpace(status) ? "all" : status;
    }

    [RelayCommand]
    private void ClearSearch()
    {
        SearchText = string.Empty;
    }

    [RelayCommand]
    private void ResetAllFilters()
    {
        _suppressFilterRefresh = true;
        try
        {
            PlatformFilter = "all";
            OrderTypeFilter = "all";
            StatusFilter = "all";
            SearchText = string.Empty;
            ProductFilter = string.Empty;
            CarrierFilter = AllCarriers;
            PlatformStatusFilter = AllPlatformStatuses;
            PhotoOption = "Ảnh: tất cả";
            DateFrom = null;
            DateTo = null;
            RecvDateFrom = null;
            RecvDateTo = null;
            ArrivedFrom = null;
            ArrivedTo = null;
            ArrivedOption = ArrivedAll;
            RangeFrom = null;
            RangeTo = null;
            DateField = DateByReturn;
            _colSortMember = null;
            SelectedSortOption = DefaultSort();
        }
        finally
        {
            _suppressFilterRefresh = false;
        }

        RecalculateStatusCounts();
        ApplyFiltersAndSort();
    }

    [RelayCommand]
    private void OpenPhoto(ReturnOrderRowViewModel? row)
    {
        if (row is null || !row.HasPhoto) return;
        _onOpenPhoto?.Invoke(row.PhotoId, row.OrderId, row.DisplayTracking);
    }

    [RelayCommand]
    private Task LoadSample40Async() => LoadFakeBatchAsync(40);

    [RelayCommand]
    private Task LoadStress50kAsync() => LoadFakeBatchAsync(50_000);

    public async Task LoadFakeBatchAsync(int count, CancellationToken cancellationToken = default)
    {
        if (IsLoading) return;
        IsLoading = true;
        StatusBarText = $"Đang sinh {count:N0} dòng dữ liệu giả...";
        try
        {
            var sw = Stopwatch.StartNew();
            var now = _provider.GetCurrentTime();
            var orders = await _provider.GetReturnOrdersAsync(count, cancellationToken);
            var rows = await Task.Run(() =>
            {
                var built = new List<ReturnOrderRowViewModel>(orders.Count);
                var stt = 0;
                for (var i = 0; i < orders.Count; i++)
                {
                    if (!MatchesScope(orders[i], Scope)) continue;
                    stt++;
                    built.Add(new ReturnOrderRowViewModel(orders[i], stt, now, _alertPolicy));
                }
                return built;
            }, cancellationToken);

            sw.Stop();
            _lastLoadMs = sw.ElapsedMilliseconds;
            _allRows = rows;
            RebuildCarrierOptions();
            RebuildPlatformStatusOptions();

            RecalculatePlatformAndOrderTypeCounts();
            RecalculateStatusCounts();
            ApplyFiltersAndSort();
        }
        finally
        {
            IsLoading = false;
        }
    }

    private void RecalculatePlatformAndOrderTypeCounts()
    {
        int shopee = 0, tiktok = 0;
        var typeCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

        foreach (var row in _allRows)
        {
            if (row.Platform.Equals(PlatformNames.Shopee, StringComparison.OrdinalIgnoreCase)) shopee++;
            else if (row.Platform.Equals(PlatformNames.TikTok, StringComparison.OrdinalIgnoreCase)) tiktok++;

            var key = row.OrderType?.Trim() ?? string.Empty;
            if (key.Length > 0)
            {
                typeCounts[key] = typeCounts.TryGetValue(key, out var c) ? c + 1 : 1;
            }
        }

        RecalculateTotals();
        TotalCount = _allRows.Count;
        ShopeeCount = shopee;
        TikTokCount = tiktok;

        foreach (var chip in OrderTypeChips)
        {
            chip.Count = chip.Key == "all"
                ? _allRows.Count
                : (typeCounts.TryGetValue(chip.Key, out var c) ? c : 0);
        }
        RecalculateReturnsFacets();
    }

    private void RecalculateStatusCounts()
    {
        int pending = 0, received = 0, yellow = 0, red = 0, lost = 0, unneeded = 0, suspect = 0, oldCancel = 0, packedCancel = 0, needClaim = 0;
        // 29/11/2026: số trên các nút trạng thái theo CÙNG bộ lọc đang chọn (ngày, giờ về, tìm kiếm...), chỉ trừ chính lọc trạng thái
        var kw = AlertThresholds.NormalizeForSearch(SearchText).Trim();
        var kws = SearchTokens();
        _productKw = AlertThresholds.NormalizeForSearch(ProductFilter).Trim();

        foreach (var row in _allRows)
        {
            var here = InStage(row);
            if (!here && !(Stage == StageWaiting && StageOf(row) == StageIncoming && (row.NeedsClaim || IsSuspectLost(row)))) continue;
            if (!MatchesPlatform(row)) continue;
            if (!MatchesOrderType(row)) continue;
            if (!MatchesAdvanced(row)) continue;
            if (kw.Length > 0 && !MatchesSearch(row, kw, kws)) continue;
            if (!here)
            {
                if (row.NeedsClaim) needClaim++;
                if (IsSuspectLost(row)) suspect++;
                continue;
            }

            if (row.Status.Equals(ReceiveStatus.Received, StringComparison.OrdinalIgnoreCase)
                || row.Status.Equals("Đã nhận", StringComparison.OrdinalIgnoreCase))
            {
                received++;
            }
            else if (row.Status.Equals(ReceiveStatus.NotNeeded, StringComparison.OrdinalIgnoreCase))
            {
                unneeded++;
            }
            else if (row.Status.Equals(ReceiveStatus.Lost, StringComparison.OrdinalIgnoreCase)
                || row.Status.Equals("Hư hỏng", StringComparison.OrdinalIgnoreCase))
            {
                lost++;
            }
            else
            {
                pending++;
                if (row.NeedsClaim) needClaim++;
                if (IsPackedCancel(row)) packedCancel++;
                if (IsSuspectLost(row)) suspect++;
                else if (IsOldCancel(row)) oldCancel++;
                if (row.AlertLevel == AlertLevel.Yellow) yellow++;
                else if (row.AlertLevel == AlertLevel.Red) red++;
            }
        }

        PendingCount = pending;
        ReceivedCount = received;
        YellowAlertCount = yellow;
        RedAlertCount = red;
        LostCount = lost;
        UnneededCount = unneeded;
        SuspectLostCount = suspect;
        NeedClaimCount = needClaim;
        OldCancelCount = oldCancel;
        PackedCancelCount = packedCancel;

        CountsUpdated?.Invoke();
    }

    /// <summary>Ô tìm có nhiều mã (cách nhau bởi dấu cách / phẩy / xuống dòng): khớp BẤT KỲ mã nào. null = tìm một cụm như cũ.</summary>
    private string[]? SearchTokens() => Services.MultiCodeQuery.Split(SearchText)?.Select(t => AlertThresholds.NormalizeForSearch(t).Trim()).ToArray();
    private static bool MatchesSearch(ReturnOrderRowViewModel row, string kw, string[]? kws)
        => kws is null ? row.SearchBlob.Contains(kw, StringComparison.Ordinal) : kws.Any(k => row.SearchBlob.Contains(k, StringComparison.Ordinal));

    public void ApplyFiltersAndSort(string? preserveOrderId = null, bool resetPage = true)
    {
        var sw = Stopwatch.StartNew();
        RecalculateReturnsFacets();
        RecalculateStatusCounts();
        var kw = AlertThresholds.NormalizeForSearch(SearchText).Trim();
        var hasKw = kw.Length > 0;
        var kws = SearchTokens();
        _productKw = AlertThresholds.NormalizeForSearch(ProductFilter).Trim();

        var filtered = new List<ReturnOrderRowViewModel>(_allRows.Count);
        foreach (var row in _allRows)
        {
            if (!MatchesStage(row)) continue;
            if (!MatchesPlatform(row)) continue;
            if (!MatchesOrderType(row)) continue;
            if (!MatchesStatus(row)) continue;
            if (!MatchesAdvanced(row)) continue;
            if (hasKw && !MatchesSearch(row, kw, kws)) continue;
            filtered.Add(row);
        }

        var sortKey = SelectedSortOption?.Key ?? "default";
        var colCmp = _colSortMember is null ? null : ColumnComparison(_colSortMember, _colSortDesc);
        if (colCmp is not null)
        {
            filtered.Sort((a, b) => { var r = colCmp(a, b); return r != 0 ? r : a.Stt.CompareTo(b.Stt); });
            sortKey = "column";
        }
        else if (IsStatusNeedClaim)
        {
            filtered.Sort((a, b) => { var r = ClaimWindow.CompareDue(a.ClaimDue ?? DateTime.MaxValue, b.ClaimDue ?? DateTime.MaxValue, a.EvaluatedAt); return r != 0 ? r : a.Stt.CompareTo(b.Stt); });
            sortKey = "claim";
        }
        switch (sortKey)
        {
            case "alert_desc":
                filtered.Sort((a, b) =>
                {
                    var p = b.AlertPriority.CompareTo(a.AlertPriority);
                    if (p != 0) return p;
                    var h = b.ElapsedHours.CompareTo(a.ElapsedHours);
                    return h != 0 ? h : a.Stt.CompareTo(b.Stt);
                });
                break;

            case "import_desc":
                // cùng mốc thời gian: dòng nạp sau (STT lớn hơn) lên trước
                filtered.Sort((a, b) => CompareNullableDateDesc(a.NewestKey, b.NewestKey, b.Stt, a.Stt));
                break;

            case "return_desc":
                filtered.Sort((a, b) => CompareNullableDateDesc(a.ReturnDateParsed, b.ReturnDateParsed, a.Stt, b.Stt));
                break;

            case "return_asc":
                filtered.Sort((a, b) => CompareNullableDateAsc(a.ReturnDateParsed, b.ReturnDateParsed, a.Stt, b.Stt));
                break;

            case "recv_desc":   // đơn chưa nhận (không có giờ nhận) luôn nằm cuối
                filtered.Sort((a, b) => CompareNullableDateDesc(a.RecvDateParsed, b.RecvDateParsed, a.Stt, b.Stt));
                break;

            case "recv_asc":
                filtered.Sort((a, b) => CompareNullableDateAsc(a.RecvDateParsed, b.RecvDateParsed, a.Stt, b.Stt));
                break;

            case "ship_desc":
                filtered.Sort((a, b) => CompareNullableDateDesc(a.ShipDateParsed, b.ShipDateParsed, a.Stt, b.Stt));
                break;

            case "arrived_asc":
                filtered.Sort((a, b) => CompareNullableDateAsc(a.ArrivedAtDate, b.ArrivedAtDate, a.Stt, b.Stt));
                break;

            case "price_desc":
                filtered.Sort((a, b) =>
                {
                    var p = b.Price.CompareTo(a.Price);
                    return p != 0 ? p : a.Stt.CompareTo(b.Stt);
                });
                break;
        }

        sw.Stop();
        _filtered = filtered;
        OnPropertyChanged(nameof(ShowLongWaitStrip));
        OnPropertyChanged(nameof(LongWaitText));
        MarkAllOldCancelsNotNeededCommand.NotifyCanExecuteChanged();
        TotalPages = Math.Max(1, (filtered.Count + PageSize - 1) / PageSize);
        if (resetPage) _currentPage = 1;
        RefreshPage(scrollTop: resetPage);
        VisibleCount = filtered.Count;
        IsEmpty = filtered.Count == 0;
        var targetId = preserveOrderId ?? SelectedRow?.Source.Id;
        if (!string.IsNullOrWhiteSpace(targetId))
        {
            SelectedRow = filtered.FirstOrDefault(r => r.Source.Id == targetId);
        }
        else if (SelectedRow is not null && !filtered.Contains(SelectedRow))
        {
            SelectedRow = null;
        }
        _filterMs = sw.ElapsedMilliseconds;
        UpdateStatusText();
    }

    // ---------------- Phân trang: mỗi trang 100 đơn cho nhẹ ----------------

    /// <summary>Số đơn mỗi trang. Bảng chỉ dựng đúng chừng này dòng nên 50.000 đơn vẫn mượt.</summary>
    public const int PageSize = 100;

    private List<ReturnOrderRowViewModel> _filtered = [];
    private int _currentPage = 1;
    private long _filterMs;

    /// <summary>Tất cả đơn sau khi lọc (mọi trang), dùng để xuất file và tìm đơn.</summary>
    public IReadOnlyList<ReturnOrderRowViewModel> FilteredOrders => _filtered;

    /// <summary>Đặt khi chuyển trang: giao diện cuộn bảng về đầu thay vì giữ vị trí cũ.</summary>
    public bool ResetScrollOnNextVisibleChange { get; set; }

    [ObservableProperty] private int _totalPages = 1;
    [ObservableProperty] private string _pageInput = "1";
    [ObservableProperty] private string _pageInfoText = "";

    public int CurrentPage
    {
        get => _currentPage;
        set => GoToPageNumber(value);
    }

    public bool ShowPager => _filtered.Count > PageSize;
    public bool CanGoPrev => _currentPage > 1;
    public bool CanGoNext => _currentPage < TotalPages;

    /// <summary>Chuyển tới trang n (tự cắt về 1..TotalPages). Trả về trang thực sự đã chuyển tới.</summary>
    public int GoToPageNumber(int page)
    {
        var p = Math.Clamp(page, 1, TotalPages);
        if (p != _currentPage)
        {
            _currentPage = p;
            RefreshPage(scrollTop: true);
            UpdateStatusText();
        }
        else
        {
            PageInput = p.ToString();
        }
        return p;
    }

    private void RefreshPage(bool scrollTop)
    {
        _currentPage = Math.Clamp(_currentPage, 1, TotalPages);
        ResetScrollOnNextVisibleChange = scrollTop;
        var skip = (_currentPage - 1) * PageSize;
        var page = _filtered.Count <= PageSize ? _filtered : _filtered.Skip(skip).Take(PageSize).ToList();
        if (!SameRows(page, _pendingVisible ?? VisibleOrders))
        {
            if (_pageVisible) { _pendingVisible = null; ShowRows(page); }
            else _pendingVisible = page;
        }
        else ResetScrollOnNextVisibleChange = false;
        PageInput = _currentPage.ToString();
        OnPropertyChanged(nameof(CurrentPage));
        OnPropertyChanged(nameof(ShowPager));
        OnPropertyChanged(nameof(CanGoPrev));
        OnPropertyChanged(nameof(CanGoNext));
        FirstPageCommand.NotifyCanExecuteChanged();
        PrevPageCommand.NotifyCanExecuteChanged();
        NextPageCommand.NotifyCanExecuteChanged();
        LastPageCommand.NotifyCanExecuteChanged();
    }

    private static bool SameRows(IReadOnlyList<ReturnOrderRowViewModel> a, IReadOnlyList<ReturnOrderRowViewModel> b)
    {
        if (a.Count != b.Count) return false;
        for (var i = 0; i < a.Count; i++) if (!ReferenceEquals(a[i], b[i])) return false;
        return true;
    }

    private void UpdateStatusText()
    {
        var from = _filtered.Count == 0 ? 0 : (_currentPage - 1) * PageSize + 1;
        var to = Math.Min(_currentPage * PageSize, _filtered.Count);
        PageInfoText = $"Trang {_currentPage:N0}/{TotalPages:N0}";
        StatusBarText =
            $"Đang hiển thị đơn {from:N0}–{to:N0} / {_filtered.Count:N0} đơn đã lọc (tổng {_allRows.Count:N0})  •  Nạp: {_lastLoadMs} ms  •  Lọc/Sắp xếp: {_filterMs} ms";
    }

    [RelayCommand(CanExecute = nameof(CanGoPrev))]
    private void FirstPage() => GoToPageNumber(1);

    [RelayCommand(CanExecute = nameof(CanGoPrev))]
    private void PrevPage() => GoToPageNumber(_currentPage - 1);

    [RelayCommand(CanExecute = nameof(CanGoNext))]
    private void NextPage() => GoToPageNumber(_currentPage + 1);

    [RelayCommand(CanExecute = nameof(CanGoNext))]
    private void LastPage() => GoToPageNumber(TotalPages);

    /// <summary>Nhảy tới trang gõ trong ô số trang (nhấn Enter). Nhập sai thì trả ô về trang hiện tại.</summary>
    [RelayCommand]
    private void GoToPageInput()
    {
        if (int.TryParse(PageInput?.Trim().Replace(".", "").Replace(",", ""), out var n)) GoToPageNumber(n);
        else PageInput = _currentPage.ToString();
    }

    // ---------------- Thao tác thủ công trên đơn (T013) ----------------

    [RelayCommand(CanExecute = nameof(CanWrite))]
    public async Task ChangeStatusAsync(ReturnOrderRowViewModel? row = null)
    {
        if (!CanWrite) return;
        var target = row ?? SelectedRow;
        if (target is null || _editService is null || _dialogService is null) return;

        var newStatus = _dialogService.PromptStatus(target.OrderId, target.DisplayTracking, target.Status);
        if (newStatus is null) return;

        var result = await _editService.SetFieldAsync(
            target.Source.Id,
            EditField.Status,
            newStatus,
            expectedOld: target.Status);
        await OrderEditHelper.HandleResultAsync(result, _onDataChangedAsync, _onNotify);
    }

    [RelayCommand(CanExecute = nameof(CanWrite))]
    public async Task EditUserNoteAsync(ReturnOrderRowViewModel? row = null)
    {
        if (!CanWrite) return;
        var target = row ?? SelectedRow;
        if (target is null || _editService is null || _dialogService is null) return;

        var newText = _dialogService.PromptMultilineText(
            "Ghi chú của tôi",
            $"Mã đơn: {target.OrderId}  •  MVĐ: {target.DisplayTracking}",
            "Nội dung ghi chú của tôi:",
            target.Source.UserNote);
        if (newText is null) return;

        var result = await _editService.SetFieldAsync(
            target.Source.Id,
            EditField.UserNote,
            newText,
            expectedOld: target.Source.UserNote);
        await OrderEditHelper.HandleResultAsync(result, _onDataChangedAsync, _onNotify);
    }

    [RelayCommand(CanExecute = nameof(CanWrite))]
    public async Task EditNoteAsync(ReturnOrderRowViewModel? row = null)
    {
        if (!CanWrite) return;
        var target = row ?? SelectedRow;
        if (target is null || _editService is null || _dialogService is null) return;

        var newText = _dialogService.PromptMultilineText(
            "Sửa lý do",
            $"Mã đơn: {target.OrderId}  •  MVĐ: {target.DisplayTracking}",
            "Lý do hoàn / hủy:",
            target.Source.Note);
        if (newText is null) return;

        var result = await _editService.SetFieldAsync(
            target.Source.Id,
            EditField.Note,
            newText,
            expectedOld: target.Source.Note);
        await OrderEditHelper.HandleResultAsync(result, _onDataChangedAsync, _onNotify);
    }

    [RelayCommand(CanExecute = nameof(CanWrite))]
    public async Task ToggleWatchlistAsync(ReturnOrderRowViewModel? row = null)
    {
        if (!CanWrite) return;
        var target = row ?? SelectedRow;
        if (target is null || _editService is null || _dialogService is null) return;

        // Đang chọn nhiều dòng và bấm "Theo dõi" trên một dòng trong số đó: áp dụng cho TẤT CẢ dòng đang chọn
        // (trước đây chỉ dòng được bấm chuột phải được thêm, các dòng còn lại bị bỏ sót).
        if (HasMultipleSelected && _selectedRows.Contains(target))
        {
            await BulkWatchlistAsync();
            return;
        }

        var edited = _dialogService.PromptWatchlist(
            target.OrderId,
            target.DisplayTracking,
            target.IsWatchlist,
            target.Source.WatchlistReason);
        if (edited is null) return;

        var oldFlag = target.IsWatchlist ? "1" : "0";
        var newFlag = edited.Value.IsWatchlist ? "1" : "0";
        var flagResult = await _editService.SetFieldAsync(
            target.Source.Id,
            EditField.IsWatchlist,
            newFlag,
            expectedOld: oldFlag);

        if (flagResult.Kind is not (EditKind.Saved or EditKind.NoChange))
        {
            await OrderEditHelper.HandleResultAsync(flagResult, _onDataChangedAsync, _onNotify);
            return;
        }

        var reasonResult = await _editService.SetFieldAsync(
            target.Source.Id,
            EditField.WatchlistReason,
            edited.Value.Reason,
            expectedOld: target.Source.WatchlistReason);

        if (reasonResult.Kind == EditKind.NoChange && flagResult.Kind == EditKind.Saved)
        {
            if (_onDataChangedAsync is not null) await _onDataChangedAsync();
            return;
        }

        await OrderEditHelper.HandleResultAsync(reasonResult, _onDataChangedAsync, _onNotify);
    }

    [RelayCommand(CanExecute = nameof(CanWrite))]
    public async Task ArchiveRowAsync(ReturnOrderRowViewModel? row = null)
    {
        if (!CanWrite) return;
        var target = row ?? SelectedRow;
        if (target is null || _editService is null) return;

        var result = await _editService.ArchiveAsync(target.Source.Id);
        await OrderEditHelper.HandleResultAsync(result, _onDataChangedAsync, _onNotify);
    }

    [RelayCommand(CanExecute = nameof(CanWrite))]
    public async Task DeleteRowAsync(ReturnOrderRowViewModel? row = null)
    {
        if (!CanWrite) return;
        var target = row ?? SelectedRow;
        if (target is null || _editService is null || _dialogService is null) return;

        if (!_dialogService.ConfirmDeleteSingle(target.DisplayTracking, target.OrderId, SourceTableName))
            return;

        var result = await _editService.DeleteAsync(target.Source.Id, SourceTableName);
        if (result.Kind == EditKind.Saved)
        {
            _onOrdersDeleted?.Invoke([(target.Source.Id, target.DisplayTracking)]);
        }
        await OrderEditHelper.HandleResultAsync(result, _onDataChangedAsync, _onNotify);
    }

    [RelayCommand]
    public async Task ShowHistoryAsync(ReturnOrderRowViewModel? row = null)
    {
        var target = row ?? SelectedRow;
        if (target is null || _editService is null || _dialogService is null) return;

        var entries = await _editService.GetHistoryAsync(target.Source.Id);
        _dialogService.ShowHistory(target.OrderId, target.DisplayTracking, entries);
    }

    [RelayCommand(CanExecute = nameof(CanWrite))]
    public async Task BulkMarkReceivedAsync()
    {
        if (!CanWrite) return;
        var targets = GetBulkTargets();
        if (targets.Count == 0 || _editService is null || _dialogService is null) return;

        if (!_dialogService.ConfirmBulkAction(
                "Đánh dấu đã nhận",
                targets.Count,
                $"Chuyển trạng thái {targets.Count:N0} kiện đang chọn sang \"{ReceiveStatus.Received}\"."))
            return;

        await OrderEditHelper.RunBulkAsync(
            targets,
            r => _editService.SetFieldAsync(r.Source.Id, EditField.Status, ReceiveStatus.Received, expectedOld: r.Status),
            _onDataChangedAsync,
            _onNotify);
    }

    /// <summary>Các đơn đang chọn -> "Không cần nhận" (27/12/2026).</summary>
    [RelayCommand(CanExecute = nameof(CanWrite))]
    public Task BulkNotNeededAsync() => NotNeededAsync(GetBulkTargets());

    /// <summary>Danh sách "Đơn hủy chờ quá 16 ngày": chuyển TẤT CẢ đơn đang lọc (mọi trang) sang "Không cần nhận".</summary>
    [RelayCommand(CanExecute = nameof(CanTidyOldCancels))]
    public Task MarkAllOldCancelsNotNeededAsync() => IsStatusOldCancel ? NotNeededAsync(_filtered.ToList()) : Task.CompletedTask;
    private bool CanTidyOldCancels() => CanWrite && IsStatusOldCancel && _filtered.Count > 0;

    private async Task NotNeededAsync(IReadOnlyList<ReturnOrderRowViewModel> picked)
    {
        if (!CanWrite || _editService is null || _dialogService is null) return;
        var targets = picked.Where(r => AlertThresholds.IsOrderPending(r.Status)).ToList();   // không đụng đơn đã nhận / bị mất
        if (targets.Count == 0) { _onNotify?.Invoke("Không có đơn nào đang chờ nhận trong các đơn đã chọn.", false); return; }
        if (!_dialogService.ConfirmBulkAction("Không cần nhận", targets.Count,
                $"Chuyển {targets.Count:N0} đơn sang \"{ReceiveStatus.NotNeeded}\". Đơn không bị xóa: xem lại ở tab Tất cả, nút Không cần, và đổi lại được nếu hàng về."))
            return;
        var results = await _editService.SetStatusManyAsync(targets.Select(r => (r.Source.Id, r.Status)).ToList(), ReceiveStatus.NotNeeded);
        var saved = results.Count(r => r.Kind == EditKind.Saved);
        var error = results.FirstOrDefault(r => r.Kind is not (EditKind.Saved or EditKind.NoChange))?.Message;
        if (saved > 0 && _onDataChangedAsync is not null) await _onDataChangedAsync();
        _onNotify?.Invoke(error is null ? $"Đã chuyển {saved:N0} đơn sang Không cần nhận." : $"Đã chuyển {saved:N0}/{targets.Count:N0} đơn. Lỗi: {error}", error is not null);
    }

    [RelayCommand(CanExecute = nameof(CanWrite))]
    public async Task BulkArchiveAsync()
    {
        if (!CanWrite) return;
        var targets = GetBulkTargets();
        if (targets.Count == 0 || _editService is null || _dialogService is null) return;

        if (!_dialogService.ConfirmBulkAction(
                "Dời sang kho lưu trữ",
                targets.Count,
                $"Dời {targets.Count:N0} kiện đang chọn sang Kho lưu trữ."))
            return;

        await OrderEditHelper.RunBulkAsync(
            targets,
            r => _editService.ArchiveAsync(r.Source.Id),
            _onDataChangedAsync,
            _onNotify);
    }

    /// <summary>Thêm (hoặc bỏ) theo dõi cho TẤT CẢ các dòng đang chọn, hỏi lý do một lần.</summary>
    [RelayCommand(CanExecute = nameof(CanWrite))]
    public async Task BulkWatchlistAsync()
    {
        if (!CanWrite) return;
        var targets = GetBulkTargets();
        if (targets.Count == 0 || _editService is null || _dialogService is null) return;

        var edited = _dialogService.PromptWatchlist($"{targets.Count:N0} đơn đang chọn", "", true, "");
        if (edited is null) return;
        var newFlag = edited.Value.IsWatchlist ? "1" : "0";
        var reason = edited.Value.Reason;

        var (saved, _, _) = await OrderEditHelper.RunBulkAsync(
            targets,
            async r =>
            {
                var f = await _editService.SetFieldAsync(r.Source.Id, EditField.IsWatchlist, newFlag, expectedOld: r.IsWatchlist ? "1" : "0");
                if (f.Kind is not (EditKind.Saved or EditKind.NoChange)) return f;
                var rr = await _editService.SetFieldAsync(r.Source.Id, EditField.WatchlistReason, reason, expectedOld: r.Source.WatchlistReason);
                return rr.Kind == EditKind.NoChange ? f : rr;
            },
            _onDataChangedAsync,
            _onNotify);

        if (saved > 0)
            _onNotify?.Invoke(edited.Value.IsWatchlist
                ? $"Đã thêm {saved:N0} đơn vào tab Theo dõi."
                : $"Đã bỏ theo dõi {saved:N0} đơn.", false);
    }

    [RelayCommand(CanExecute = nameof(CanWrite))]
    public async Task BulkDeleteAsync()
    {
        if (!CanWrite) return;
        var targets = GetBulkTargets();
        if (targets.Count == 0 || _editService is null || _dialogService is null) return;

        if (!_dialogService.ConfirmBulkAction(
                "Xóa đơn hàng",
                targets.Count,
                $"Xóa {targets.Count:N0} kiện đang chọn khỏi \"{SourceTableName}\". Lưu ý: đơn vẫn khôi phục được ở màn Đã xóa."))
            return;

        await OrderEditHelper.RunBulkAsync(
            targets,
            r => _editService.DeleteAsync(r.Source.Id, SourceTableName),
            _onDataChangedAsync,
            _onNotify,
            savedRows => _onOrdersDeleted?.Invoke(savedRows.Select(r => (r.Source.Id, r.DisplayTracking)).ToList()));
    }

    [RelayCommand]
    public void OpenDetail(ReturnOrderRowViewModel? row = null)
    {
        var target = row ?? SelectedRow;
        if (target is null) return;
        _onOpenDetail?.Invoke(target.Source);
    }

    [RelayCommand(CanExecute = nameof(CanWrite))]
    public Task HandleDeleteKeyAsync()
    {
        if (!CanWrite) return Task.CompletedTask;
        if (SelectedRows.Count > 1)
        {
            return BulkDeleteAsync();
        }
        return DeleteRowAsync(SelectedRows.FirstOrDefault() ?? SelectedRow);
    }

    private IReadOnlyList<ReturnOrderRowViewModel> GetBulkTargets()
    {
        if (SelectedRows.Count > 0) return SelectedRows;
        return SelectedRow is not null ? [SelectedRow] : Array.Empty<ReturnOrderRowViewModel>();
    }

    private static IReadOnlyList<OrderTypeChipItem> BuildOrderTypeChips(ReturnTableScope scope)
    {
        return scope switch
        {
            ReturnTableScope.TikTokReturn =>
            [
                new OrderTypeChipItem("all", "Tất cả loại"),
                .. OrderTypeNames.TikTokTypes.Select(t => new OrderTypeChipItem(t, t))
            ],
            ReturnTableScope.ShopeeReturn =>
            [
                new OrderTypeChipItem("all", "Tất cả loại"),
                .. OrderTypeNames.ShopeeReturnTypes.Select(t => new OrderTypeChipItem(t, t))
            ],
            ReturnTableScope.Returns =>
            [
                new OrderTypeChipItem("all", "Mọi loại"),
                .. OrderTypeNames.ShopeeReturnTypes.Append(OrderTypeNames.Cancelled).Concat(OrderTypeNames.TikTokTypes).Concat(OffPlatform.OrderTypes)
                    .Distinct(StringComparer.OrdinalIgnoreCase).Select(t => new OrderTypeChipItem(t, t))
            ],
            _ => []
        };
    }

    private void UpdateOrderTypeChipSelection()
    {
        foreach (var chip in OrderTypeChips)
        {
            chip.IsSelected = chip.Key.Equals(OrderTypeFilter, StringComparison.OrdinalIgnoreCase);
        }
    }

    private bool MatchesPlatform(ReturnOrderRowViewModel row)
    {
        if (PlatformFilter == "all") return true;
        return row.Platform.Equals(PlatformFilter, StringComparison.OrdinalIgnoreCase);
    }

    private bool MatchesOrderType(ReturnOrderRowViewModel row)
    {
        if (OrderTypeFilter == "all") return true;
        return row.OrderType.Equals(OrderTypeFilter, StringComparison.OrdinalIgnoreCase);
    }

    private bool MatchesStatus(ReturnOrderRowViewModel row)
    {
        return StatusFilter switch
        {
            "all" => true,
            "pending" => AlertThresholds.IsOrderPending(row.Status),
            "received" => row.Status.Equals(ReceiveStatus.Received, StringComparison.OrdinalIgnoreCase)
                       || row.Status.Equals("Đã nhận", StringComparison.OrdinalIgnoreCase),
            "yellow" => row.AlertLevel == AlertLevel.Yellow,
            "red" => row.AlertLevel == AlertLevel.Red,
            SuspectLostFilter => IsSuspectLost(row),
            NeedClaimFilter => row.NeedsClaim,
            OldCancelFilter => IsOldCancel(row),
            PackedCancelFilter => IsPackedCancel(row),
            "lost" => row.Status.Equals(ReceiveStatus.Lost, StringComparison.OrdinalIgnoreCase)
                   || row.Status.Equals("Hư hỏng", StringComparison.OrdinalIgnoreCase),
            "unneeded" => row.Status.Equals(ReceiveStatus.NotNeeded, StringComparison.OrdinalIgnoreCase),
            _ => true
        };
    }

    private static int CompareNullableDateDesc(DateTime? a, DateTime? b, int sttA, int sttB)
    {
        if (a.HasValue && b.HasValue)
        {
            var cmp = b.Value.CompareTo(a.Value);
            return cmp != 0 ? cmp : sttA.CompareTo(sttB);
        }
        if (a.HasValue) return -1;
        if (b.HasValue) return 1;
        return sttA.CompareTo(sttB);
    }

    private static int CompareNullableDateAsc(DateTime? a, DateTime? b, int sttA, int sttB)
    {
        if (a.HasValue && b.HasValue)
        {
            var cmp = a.Value.CompareTo(b.Value);
            return cmp != 0 ? cmp : sttA.CompareTo(sttB);
        }
        if (a.HasValue) return -1;
        if (b.HasValue) return 1;
        return sttA.CompareTo(sttB);
    }
}
