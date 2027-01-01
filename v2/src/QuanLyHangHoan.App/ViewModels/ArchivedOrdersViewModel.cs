using System.Diagnostics;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using QuanLyHangHoan.App.Services;
using QuanLyHangHoan.Core.Models;

namespace QuanLyHangHoan.App.ViewModels;

public sealed class ArchivedOrderRowViewModel
{
    private static readonly CultureInfo ViCulture = CultureInfo.GetCultureInfo("vi-VN");

    public ArchivedOrderRowViewModel(Order source, int stt)
    {
        Source = source;
        Stt = stt;
        RecvDateParsed = AlertThresholds.TryParseVietnamDateTime(source.RecvDate);
        DisplayTracking = !string.IsNullOrWhiteSpace(source.ReturnTrack) ? source.ReturnTrack : source.Track;
        ItemsSummary = BuildItemsSummary(ItemDisplay.ParcelItems(source));
        ItemLines = ItemDisplay.Build(source);
        PartialChip = ItemDisplay.Chip(source);
        ItemsTooltip = ItemDisplay.Tooltip(source);
        TotalQty = source.Items.Count > 0 ? source.Items.Sum(i => Math.Max(i.Qty, 0)) : 0;
        PriceFormatted = string.Format(ViCulture, "{0:N0} đ", source.Price);
        PhotoIndicator = string.IsNullOrWhiteSpace(source.PhotoId) ? "—" : "📷 Có ảnh";
        NoteDisplay = !string.IsNullOrWhiteSpace(source.UserNote)
            ? source.UserNote
            : source.Note;

        SearchBlob = AlertThresholds.NormalizeForSearch(
            $"{source.OrderId} {source.Track} {source.ReturnTrack} {source.Platform} {source.Carrier} {ItemsSummary} {NoteDisplay} {source.RecvDate}");
    }

    public Order Source { get; }
    public int Stt { get; }
    public string RecvDate => Source.RecvDate;
    public DateTime? RecvDateParsed { get; }
    public string Platform => Source.Platform;
    public string OrderId => Source.OrderId;
    public string DisplayTracking { get; }
    public string ItemsSummary { get; }
    public IReadOnlyList<ItemLine> ItemLines { get; }
    public string PartialChip { get; }
    public string ItemsTooltip { get; }
    public int TotalQty { get; }
    public string Carrier => Source.Carrier;
    public decimal Price => Source.Price;
    public string PriceFormatted { get; }
    public string NoteDisplay { get; }
    public string Status => Source.Status;
    public string PhotoId => Source.PhotoId;
    public bool HasPhoto => !string.IsNullOrWhiteSpace(Source.PhotoId);
    public string PhotoIndicator { get; }
    public string SearchBlob { get; }
    private string? _itemsBlob;
    public string ItemsBlob => _itemsBlob ??= ItemDisplay.FilterBlob(ItemDisplay.ParcelItems(Source));
    private DateTime? _arrived, _returned;
    private bool _datesParsed;
    private void ParseDates()
    {
        if (_datesParsed) return;
        _arrived = AlertThresholds.AlertAnchor(Source);
        _returned = AlertThresholds.TryParseVietnamDateTime(Source.ReturnDate) ?? _arrived ?? AlertThresholds.TryParseVietnamDateTime(Source.ShipDate);
        _datesParsed = true;
    }
    /// <summary>Chỉ đọc khi lọc theo ngày / "đã về shop" (kho lưu trữ nhiều nghìn đơn), cùng cách tính với bảng Đã nhận.</summary>
    public DateTime? ArrivedAtDate { get { ParseDates(); return _arrived; } }
    public DateTime? ReturnDateOrNearest { get { ParseDates(); return _returned; } }

    private static string BuildItemsSummary(IReadOnlyList<OrderItem> items)
    {
        if (items.Count == 0) return "Chưa có sản phẩm";
        var first = items[0];
        var variant = string.Join("/", new[] { first.Color, first.Size }.Where(s => !string.IsNullOrWhiteSpace(s)));
        var firstText = string.IsNullOrWhiteSpace(variant)
            ? $"{first.Product} (x{first.Qty})"
            : $"{first.Product} ({variant} x{first.Qty})";
        return items.Count == 1 ? firstText : $"{firstText} +{items.Count - 1} món";
    }
}

public sealed partial class ArchivedOrdersViewModel : ObservableObject, IPageVisibilityAware
{
    private readonly PageGate<ArchivedOrderRowViewModel> _pageGate;
    public void SetPageVisible(bool visible) => _pageGate.SetVisible(visible);
    public bool HasPendingRows => _pageGate.HasPending;

    private static readonly CultureInfo ViCulture = CultureInfo.GetCultureInfo("vi-VN");
    private readonly IArchivedOrderProvider _provider;
    private readonly Action<string, string, string>? _onOpenPhoto;
    private readonly IOrderEditService? _editService;
    private readonly IOrderActionDialogService? _dialogService;
    private readonly Func<Task>? _onDataChangedAsync;
    private readonly Action<IReadOnlyList<(string OrderId, string Tracking)>>? _onOrdersDeleted;
    private readonly Action<string, bool>? _onNotify;
    private readonly Action<Order>? _onOpenDetail;
    private readonly Services.IOrderExportService? _exportService;
    private readonly WriteGate _writeGate;
    private List<ArchivedOrderRowViewModel> _allRows = [];

    // ---- Xuất Excel/CSV (chỉ đọc dữ liệu đơn) ----
    [ObservableProperty] private string _exportStatus = "";
    [ObservableProperty] private bool _exportStatusIsError;
    [ObservableProperty] private bool _isExporting;

    [RelayCommand]
    private async Task ExportVisibleAsync(string? format)
    {
        if (_exportService is null || IsExporting) return;
        IsExporting = true;
        ExportStatus = "Đang xuất...";
        ExportStatusIsError = false;
        try
        {
            var fmt = string.Equals(format, "csv", StringComparison.OrdinalIgnoreCase) ? Services.ExportFormat.Csv : Services.ExportFormat.Xlsx;
            var r = await _exportService.ExportAsync(Pager.All.Select(x => x.Source).ToList(), "Kho-luu-tru", fmt, archived: true);
            ExportStatus = r.Message;
            ExportStatusIsError = !r.Ok && !r.Cancelled;
            if (!r.Cancelled) _onNotify?.Invoke(r.Message, !r.Ok);
        }
        finally { IsExporting = false; }
    }
    private bool _suppressRefresh;

    public ArchivedOrdersViewModel(
        IArchivedOrderProvider provider,
        Action<string, string, string>? onOpenPhoto = null,
        IOrderEditService? editService = null,
        IOrderActionDialogService? dialogService = null,
        Func<Task>? onDataChangedAsync = null,
        Action<IReadOnlyList<(string OrderId, string Tracking)>>? onOrdersDeleted = null,
        Action<string, bool>? onNotify = null,
        Action<Order>? onOpenDetail = null,
        Services.IOrderExportService? exportService = null,
        bool loadInitialData = true,
        WriteGate? writeGate = null)
    {
        _provider = provider;
        _exportService = exportService;
        _onOpenPhoto = onOpenPhoto;
        _editService = editService;
        _dialogService = dialogService;
        _onDataChangedAsync = onDataChangedAsync;
        _onOrdersDeleted = onOrdersDeleted;
        _onNotify = onNotify;
        _onOpenDetail = onOpenDetail;
        _writeGate = writeGate ?? WriteGate.AlwaysOpen;
        if (!ReferenceEquals(_writeGate, WriteGate.AlwaysOpen))
        {
            _writeGate.Changed += OnWriteGateChanged;
        }
        SortOptions =
        [
            new SortOptionItem("default", "Mặc định (STT)"),
            new SortOptionItem("recv_desc", "Nhận tại kho (Mới → Cũ)"),
            new SortOptionItem("recv_asc", "Nhận tại kho (Cũ → Mới)"),
            new SortOptionItem("price_desc", "Giá trị (Cao → Thấp)")
        ];
        _selectedSortOption = SortOptions[0];
        _pageGate = new PageGate<ArchivedOrderRowViewModel>(p => VisibleOrders = p);   // trang ẩn: giữ danh sách, mở ra mới đưa lên bảng (27/11/2026)
        Pager = new Pager<ArchivedOrderRowViewModel>(_pageGate.Push);
        Filters.Changed += FilterChanged;

        if (loadInitialData) LoadOrders(_provider.GetArchivedOrders());
    }

    public TableFilterState Filters { get; } = new("Nhận tại kho");

    // ---- Bộ lọc giống bảng Đã nhận (chủ dự án 31/12/2026): ĐVVC, trạng thái kiện, ảnh, chọn loại ngày
    [ObservableProperty] private string _carrierFilter = ReturnOrdersViewModel.AllCarriers;
    [ObservableProperty] private IReadOnlyList<string> _carrierOptions = [ReturnOrdersViewModel.AllCarriers];
    [ObservableProperty] private string _platformStatusFilter = ReturnOrdersViewModel.AllPlatformStatuses;
    [ObservableProperty] private IReadOnlyList<string> _platformStatusOptions = [ReturnOrdersViewModel.AllPlatformStatuses];
    public IReadOnlyList<string> PhotoOptions { get; } = ["Ảnh: tất cả", "Có ảnh", "Chưa có ảnh"];
    [ObservableProperty] private string _photoOption = "Ảnh: tất cả";
    public IReadOnlyList<string> DateFieldOptions { get; } = [ReturnOrdersViewModel.DateByRecv, ReturnOrdersViewModel.DateByReturn, ReturnOrdersViewModel.DateByArrived];
    [ObservableProperty] private string _dateField = ReturnOrdersViewModel.DateByRecv;

    partial void OnCarrierFilterChanged(string value) => FilterChanged();
    partial void OnPlatformStatusFilterChanged(string value) => FilterChanged();
    partial void OnPhotoOptionChanged(string value) => FilterChanged();
    partial void OnDateFieldChanged(string value) => FilterChanged();

    // ô chọn trả null trong lúc danh sách lựa chọn được thay: coi như không lọc
    private bool CarrierOn => CarrierFilter is not (null or ReturnOrdersViewModel.AllCarriers);
    private bool PlatformStatusOn => PlatformStatusFilter is not (null or ReturnOrdersViewModel.AllPlatformStatuses);
    private bool PhotoOn => PhotoOption is "Có ảnh" or "Chưa có ảnh";

    public int FilterCount => Filters.Count + (CarrierOn ? 1 : 0) + (PlatformStatusOn ? 1 : 0) + (PhotoOn ? 1 : 0);
    public string FilterButtonText => FilterCount == 0 ? "🔎 Bộ lọc" : $"🔎 Bộ lọc ({FilterCount})";

    private void FilterChanged()
    {
        OnPropertyChanged(nameof(FilterCount));
        OnPropertyChanged(nameof(FilterButtonText));
        if (!_suppressRefresh) ApplyFiltersAndSort();
    }

    private DateTime? DateOf(ArchivedOrderRowViewModel r) => DateField switch
    {
        ReturnOrdersViewModel.DateByReturn => r.ReturnDateOrNearest,
        ReturnOrdersViewModel.DateByArrived => r.ArrivedAtDate,
        _ => r.RecvDateParsed,
    };

    private bool MatchesColumns(ArchivedOrderRowViewModel r)
    {
        if (CarrierOn && !r.Carrier.Trim().Equals(CarrierFilter, StringComparison.OrdinalIgnoreCase)) return false;
        if (PhotoOn && r.HasPhoto != (PhotoOption == "Có ảnh")) return false;
        if (!PlatformStatusOn) return true;
        var ps = r.Source.PlatformStatusText.Trim();
        return PlatformStatusFilter switch
        {
            ReturnOrdersViewModel.StatusArrivedYes => r.ArrivedAtDate is not null,
            ReturnOrdersViewModel.StatusArrivedNo => r.ArrivedAtDate is null,
            ReturnOrdersViewModel.EmptyPlatformStatus => ps.Length == 0,
            _ => ps.Equals(PlatformStatusFilter, StringComparison.OrdinalIgnoreCase),
        };
    }

    private void RebuildColumnOptions()
    {
        static List<string> Distinct(IEnumerable<string> v) => v.Select(x => x.Trim()).Where(x => x.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(x => x, StringComparer.CurrentCultureIgnoreCase).ToList();
        List<string> carriers = [ReturnOrdersViewModel.AllCarriers, .. Distinct(_allRows.Select(r => r.Carrier))];
        List<string> statuses = [ReturnOrdersViewModel.AllPlatformStatuses, ReturnOrdersViewModel.StatusArrivedYes, ReturnOrdersViewModel.StatusArrivedNo, .. Distinct(_allRows.Select(r => r.Source.PlatformStatusText))];
        if (_allRows.Any(r => string.IsNullOrWhiteSpace(r.Source.PlatformStatus))) statuses.Add(ReturnOrdersViewModel.EmptyPlatformStatus);
        _suppressRefresh = true;
        try
        {
            if (!CarrierOptions.SequenceEqual(carriers))
            { var keep = CarrierFilter; CarrierOptions = carriers; CarrierFilter = carriers.Contains(keep) ? keep : ReturnOrdersViewModel.AllCarriers; }
            if (!PlatformStatusOptions.SequenceEqual(statuses))
            { var keep = PlatformStatusFilter; PlatformStatusOptions = statuses; PlatformStatusFilter = statuses.Contains(keep) ? keep : ReturnOrdersViewModel.AllPlatformStatuses; }
        }
        finally { _suppressRefresh = false; }
    }

    public IReadOnlyList<SortOptionItem> SortOptions { get; }

    /// <summary>Chia trang 100 đơn/trang.</summary>
    public Pager<ArchivedOrderRowViewModel> Pager { get; private set; } = null!;

    [ObservableProperty]
    private bool _isDemoMode;

    [ObservableProperty]
    private IReadOnlyList<ArchivedOrderRowViewModel> _visibleOrders = Array.Empty<ArchivedOrderRowViewModel>();

    [ObservableProperty]
    private ArchivedOrderRowViewModel? _selectedRow;

    [ObservableProperty]
    private string _platformFilter = "all";

    [ObservableProperty]
    private string _searchText = string.Empty;

    /// <summary>Lọc theo loại đơn (Đơn hủy, Trả hàng/Hoàn tiền, ...), dựng từ chính các đơn trong kho lưu trữ (30/11/2026).</summary>
    [ObservableProperty]
    private IReadOnlyList<OrderTypeChipItem> _typeOptions = [new OrderTypeChipItem("all", "Tất cả loại đơn")];

    [ObservableProperty]
    private OrderTypeChipItem? _selectedType;

    partial void OnSelectedTypeChanged(OrderTypeChipItem? value)
    {
        if (!_suppressRefresh) ApplyFiltersAndSort();
    }

    private static string TypeOf(ArchivedOrderRowViewModel r) => string.IsNullOrWhiteSpace(r.Source.OrderType) ? "(Không rõ loại)" : r.Source.OrderType.Trim();

    private void RebuildTypeOptions()
    {
        var keep = SelectedType?.Key ?? "all";
        var all = new OrderTypeChipItem("all", "Tất cả loại đơn") { Count = _allRows.Count };
        var list = new List<OrderTypeChipItem> { all };
        list.AddRange(_allRows.GroupBy(TypeOf).OrderByDescending(g => g.Count())
            .Select(g => new OrderTypeChipItem(g.Key, g.Key) { Count = g.Count() }));
        _suppressRefresh = true;
        try { TypeOptions = list; SelectedType = list.FirstOrDefault(t => t.Key == keep) ?? all; }
        finally { _suppressRefresh = false; }
    }

    [ObservableProperty]
    private SortOptionItem _selectedSortOption;

    [ObservableProperty]
    private bool _isEmpty;

    [ObservableProperty]
    private int _totalCount;

    [ObservableProperty]
    private int _visibleCount;

    [ObservableProperty]
    private int _shopeeCount;

    [ObservableProperty]
    private int _tikTokCount;

    [ObservableProperty]
    private int _offPlatformCount;

    [ObservableProperty]
    private string _visibleTotalValueFormatted = "0 đ";

    [ObservableProperty]
    private string _statusBarText = string.Empty;

    public bool IsPlatformAll => PlatformFilter == "all";
    public bool IsPlatformShopee => PlatformFilter == PlatformNames.Shopee;
    public bool IsPlatformTikTok => PlatformFilter == PlatformNames.TikTok;
    public bool IsPlatformOff => PlatformFilter == OffPlatform.Name;

    partial void OnPlatformFilterChanged(string value)
    {
        OnPropertyChanged(nameof(IsPlatformAll));
        OnPropertyChanged(nameof(IsPlatformShopee));
        OnPropertyChanged(nameof(IsPlatformTikTok));
        OnPropertyChanged(nameof(IsPlatformOff));
        if (!_suppressRefresh) ApplyFiltersAndSort();
    }

    partial void OnSearchTextChanged(string value)
    {
        if (!_suppressRefresh) ApplyFiltersAndSort();
    }

    partial void OnSelectedSortOptionChanged(SortOptionItem value)
    {
        if (!_suppressRefresh) ApplyFiltersAndSort();
    }

    [RelayCommand]
    private void OpenPhoto(ArchivedOrderRowViewModel? row)
    {
        if (row is null || !row.HasPhoto) return;
        _onOpenPhoto?.Invoke(row.PhotoId, row.OrderId, row.DisplayTracking);
    }

    /// <summary>Dựng các dòng (phần nặng, không đụng giao diện: gọi được từ luồng nền); áp bằng <see cref="LoadRows"/>.</summary>
    public (List<ArchivedOrderRowViewModel> Rows, int Shopee, int TikTok) BuildRows(IReadOnlyList<Order> orders)
    {
        var rows = new List<ArchivedOrderRowViewModel>(orders.Count);
        int shopee = 0, tiktok = 0;

        for (var i = 0; i < orders.Count; i++)
        {
            var row = new ArchivedOrderRowViewModel(orders[i], i + 1);
            rows.Add(row);
            if (row.Platform.Equals(PlatformNames.Shopee, StringComparison.OrdinalIgnoreCase)) shopee++;
            else if (row.Platform.Equals(PlatformNames.TikTok, StringComparison.OrdinalIgnoreCase)) tiktok++;
        }
        return (rows, shopee, tiktok);
    }

    public void LoadOrders(IReadOnlyList<Order> orders) => LoadRows(BuildRows(orders));

    public void LoadRows((List<ArchivedOrderRowViewModel> Rows, int Shopee, int TikTok) built)
    {
        var (rows, shopee, tiktok) = built;
        var previousId = SelectedRow?.Source.Id;
        _allRows = rows;
        TotalCount = rows.Count;
        ShopeeCount = shopee;
        TikTokCount = tiktok;
        OffPlatformCount = rows.Count(r => OffPlatform.Is(r.Platform));
        RebuildTypeOptions();
        RebuildColumnOptions();

        ApplyFiltersAndSort(previousId, resetPage: false);
    }

    [RelayCommand]
    private void SetPlatformFilter(string platform)
    {
        PlatformFilter = string.IsNullOrWhiteSpace(platform) ? "all" : platform;
    }

    [RelayCommand]
    private void ClearSearch()
    {
        SearchText = string.Empty;
    }

    [RelayCommand]
    private void ResetAllFilters()
    {
        _suppressRefresh = true;
        try
        {
            PlatformFilter = "all";
            SearchText = string.Empty;
            SelectedType = TypeOptions[0];
            Filters.ResetSilently();
            CarrierFilter = ReturnOrdersViewModel.AllCarriers;
            PlatformStatusFilter = ReturnOrdersViewModel.AllPlatformStatuses;
            PhotoOption = PhotoOptions[0];
            DateField = ReturnOrdersViewModel.DateByRecv;
            FilterChanged();
            SelectedSortOption = SortOptions[0];
        }
        finally
        {
            _suppressRefresh = false;
        }

        ApplyFiltersAndSort();
    }

    public void ApplyFiltersAndSort(string? preserveOrderId = null, bool resetPage = true)
    {
        var sw = Stopwatch.StartNew();
        var kw = AlertThresholds.NormalizeForSearch(SearchText).Trim();
        var hasKw = kw.Length > 0;

        var filtered = new List<ArchivedOrderRowViewModel>(_allRows.Count);
        decimal totalVal = 0m;

        foreach (var row in _allRows)
        {
            if (PlatformFilter != "all" && !row.Platform.Equals(PlatformFilter, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }
            if (SelectedType is { Key: not "all" } st && TypeOf(row) != st.Key) continue;
            if (hasKw && !row.SearchBlob.Contains(kw, StringComparison.Ordinal))
            {
                continue;
            }
            if (!Filters.Matches(row.ItemsBlob, DateOf(row)) || !MatchesColumns(row)) continue;

            filtered.Add(row);
            totalVal += row.Price;
        }

        var sortKey = SelectedSortOption?.Key ?? "default";
        switch (sortKey)
        {
            case "recv_desc":
                filtered.Sort((a, b) => CompareNullableDateDesc(a.RecvDateParsed, b.RecvDateParsed, a.Stt, b.Stt));
                break;
            case "recv_asc":
                filtered.Sort((a, b) => CompareNullableDateAsc(a.RecvDateParsed, b.RecvDateParsed, a.Stt, b.Stt));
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
        Pager.SetItems(filtered, resetPage);
        VisibleCount = filtered.Count;
        VisibleTotalValueFormatted = string.Format(ViCulture, "{0:N0} đ", totalVal);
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

        StatusBarText = $"Đang hiển thị {Pager.RangeText} đơn lưu trữ (tổng {_allRows.Count:N0})  •  Tổng giá trị: {VisibleTotalValueFormatted}  •  Lọc: {sw.ElapsedMilliseconds} ms";
    }

    public bool SelectOrder(string orderId, string track)
    {
        ResetAllFilters();

        var match = Pager.All.FirstOrDefault(r =>
            r.OrderId.Equals(orderId, StringComparison.OrdinalIgnoreCase)
            && (string.IsNullOrWhiteSpace(track)
                || r.Source.Track.Equals(track, StringComparison.OrdinalIgnoreCase)
                || r.Source.ReturnTrack.Equals(track, StringComparison.OrdinalIgnoreCase)));

        if (match is null) return false;
        Pager.GoToItem(match);   // nhảy tới đúng trang chứa đơn
        SelectedRow = match;
        PendingReveal = match;
        StatusBarText = $"📍 Đang chọn đơn {match.OrderId} • {match.DisplayTracking} — dòng này được tô nổi bật trong bảng";
        RevealRequested?.Invoke(match);
        return true;
    }

    /// <summary>Dòng vừa được chọn bằng lệnh mà giao diện chưa cuộn tới (View xử lý rồi xóa).</summary>
    public ArchivedOrderRowViewModel? PendingReveal { get; set; }

    /// <summary>Yêu cầu giao diện cuộn tới và làm nổi bật dòng này.</summary>
    public event Action<ArchivedOrderRowViewModel>? RevealRequested;

    public bool CanWrite => _writeGate.CanWrite;
    public string? WriteDisabledTooltip => _writeGate.TooltipReason;

    private void OnWriteGateChanged()
    {
        OnPropertyChanged(nameof(CanWrite));
        OnPropertyChanged(nameof(WriteDisabledTooltip));
        UnarchiveRowCommand.NotifyCanExecuteChanged();
        DeleteRowCommand.NotifyCanExecuteChanged();
        HandleDeleteKeyCommand.NotifyCanExecuteChanged();
    }

    [RelayCommand(CanExecute = nameof(CanWrite))]
    public async Task UnarchiveRowAsync(ArchivedOrderRowViewModel? row = null)
    {
        if (!CanWrite) return;
        var target = row ?? SelectedRow;
        if (target is null || _editService is null) return;

        var result = await _editService.UnarchiveAsync(target.Source.Id);
        await OrderEditHelper.HandleResultAsync(result, _onDataChangedAsync, _onNotify);
    }

    [RelayCommand(CanExecute = nameof(CanWrite))]
    public async Task DeleteRowAsync(ArchivedOrderRowViewModel? row = null)
    {
        if (!CanWrite) return;
        var target = row ?? SelectedRow;
        if (target is null || _editService is null || _dialogService is null) return;

        if (!_dialogService.ConfirmDeleteSingle(target.DisplayTracking, target.OrderId, "Kho lưu trữ"))
            return;

        var result = await _editService.DeleteAsync(target.Source.Id, "Kho lưu trữ");
        if (result.Kind == QuanLyHangHoan.Data.EditKind.Saved)
        {
            _onOrdersDeleted?.Invoke([(target.Source.Id, target.DisplayTracking)]);
        }
        await OrderEditHelper.HandleResultAsync(result, _onDataChangedAsync, _onNotify);
    }

    [RelayCommand]
    public async Task ShowHistoryAsync(ArchivedOrderRowViewModel? row = null)
    {
        var target = row ?? SelectedRow;
        if (target is null || _editService is null || _dialogService is null) return;

        var entries = await _editService.GetHistoryAsync(target.Source.Id);
        _dialogService.ShowHistory(target.OrderId, target.DisplayTracking, entries);
    }

    [RelayCommand]
    public void OpenDetail(ArchivedOrderRowViewModel? row = null)
    {
        var target = row ?? SelectedRow;
        if (target is null) return;
        _onOpenDetail?.Invoke(target.Source);
    }

    [RelayCommand(CanExecute = nameof(CanWrite))]
    public Task HandleDeleteKeyAsync() => CanWrite ? DeleteRowAsync(SelectedRow) : Task.CompletedTask;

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
