using System.Globalization;
using System.IO;
using System.Text;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using QuanLyHangHoan.Core.Import;
using QuanLyHangHoan.Core.Models;
using QuanLyHangHoan.Core.Stats;
using QuanLyHangHoan.Core.Stock;
using QuanLyHangHoan.Data;
using QuanLyHangHoan.Data.Import;
using SpreadsheetError = QuanLyHangHoan.Data.Import.SpreadsheetFormatException;

namespace QuanLyHangHoan.App.ViewModels;

/// <summary>Tab hoặc nút lọc của màn Kho hàng.</summary>
public sealed partial class WarehouseChoice(string key, string title) : ObservableObject
{
    public string Key { get; } = key;
    public string Title { get; } = title;
    [ObservableProperty] private bool _isSelected;
    [ObservableProperty] private string _countText = "";
    [ObservableProperty] private bool _isUrgent;
    [ObservableProperty] private bool _isHidden;
}

/// <summary>Một mẫu trong danh sách bên trái.</summary>
public sealed class WarehouseModelRow
{
    public WarehouseModelRow(string itemId, IReadOnlyList<StockCell> cells)
    {
        ItemId = itemId; Cells = cells;
        FullName = cells[0].Variant.Product;
        Sku = cells[0].ModelSku;
        var code = Sku.Length > 0 ? Sku : ProductNames.ModelCode(FullName);
        Name = code.Length > 0 ? code : WarehouseViewModel.ModelName(FullName, 28);
        SubName = code.Length > 0 ? FullName.Split('/')[0].Trim() : FullName;
        OnHand = cells.Sum(c => c.OnHand); Pending = cells.Sum(c => c.Pending); Damaged = cells.Sum(c => c.Damaged);
        Sold7 = cells.Sum(c => c.Sold7); Sold30 = cells.Sum(c => c.Sold30);
        OutCount = cells.Count(c => c.IsOut); LowCount = cells.Count(c => c.IsLow); DiffCount = cells.Count(c => c.ShopeeDiff != 0);
        SearchKey = LegacyText.Key(FullName) + "|" + string.Join("|", cells.Select(c => LegacyText.Key(c.Variant.Label)).Distinct())
            + "|" + string.Join("|", cells.SelectMany(c => new[] { LegacyText.Key(c.ModelSku), LegacyText.Key(c.Sku), LegacyText.Key(c.Variant.Product) }).Distinct());
    }

    /// <summary>Khóa của dòng: mã SKU chính, hoặc mã bài đăng Shopee nếu chưa ghép mã.</summary>
    public string ItemId { get; }
    public string Sku { get; }
    public IReadOnlyList<StockCell> Cells { get; }
    public string FullName { get; }
    public string Name { get; }
    public string SubName { get; }
    public int OnHand { get; }
    public int Pending { get; }
    public int Damaged { get; }
    public int Sold7 { get; }
    public int Sold30 { get; }
    public int OutCount { get; }
    public int LowCount { get; }
    public int DiffCount { get; }
    public string SearchKey { get; }
    public bool NeedsStock => OutCount + LowCount > 0;
    public bool IsIdle => OnHand > 0 && Sold30 == 0;
    public bool IsActive => OnHand != 0 || Sold30 > 0 || Pending > 0;
    public string StatusKey => OutCount > 0 ? "out" : LowCount > 0 ? "low" : IsIdle ? "idle" : "ok";
    public string StatusText => OutCount > 0 ? $"Hết {OutCount} loại" : LowCount > 0 ? $"Sắp hết {LowCount} loại" : IsIdle ? "30 ngày chưa bán" : OnHand <= 0 ? "Không có hàng" : "Đủ hàng";
}

/// <summary>Một ô màu × size. Ô trống (mẫu không có phân loại này) có Cell = null.</summary>
public sealed partial class WarehouseCellViewModel(StockCell? cell, string entry, Action<WarehouseCellViewModel> changed) : ObservableObject
{
    public StockCell? Cell { get; } = cell;
    public bool Exists => Cell is not null;
    public string OnHandText => Cell?.OnHand.ToString("N0", Vi) ?? "";
    public string PendingText => Cell is { Pending: > 0 } c ? $"chờ gửi {c.Pending}" : "";
    public string Level => Cell is null ? "none" : Cell.IsOut ? "out" : Cell.IsLow ? "low" : Cell.OnHand <= 0 ? "zero" : "ok";
    public string AccessName => Cell?.Variant.Label ?? "Không có";
    public string Tip => Cell is not { } c ? "" : string.Join(Environment.NewLine, new[]
    {
        c.Variant.Label,
        c.Sku.Length > 0 ? "Mã " + c.Sku : "",
        $"Trong kho {c.OnHand:N0}, chờ gửi {c.Pending:N0}, còn bán được {c.Available:N0}",
        $"Trên kệ {c.Shelf:N0}, trong bao {c.Bagged:N0}, chưa xếp {c.Loose:N0}",
        $"Shopee đang để {c.Variant.ShopeeQty:N0}" + (c.ShopeeDiff == 0 ? "" : $" (lệch {c.ShopeeDiff:+#,0;-#,0})"),
        $"Bán 7 ngày {c.Sold7:N0}, 30 ngày {c.Sold30:N0}" + (c.DaysLeft is { } d ? $", đủ bán {d} ngày" : ""),
        c.Damaged > 0 ? $"Hàng hỏng {c.Damaged:N0}" : "",
        c.SuggestIn > 0 ? $"Gợi ý nhập thêm {c.SuggestIn:N0}" : "",
    }.Where(x => x.Length > 0));

    [ObservableProperty] private string _entry = entry;
    /// <summary>Số đã gõ; null = chưa gõ. Gõ sai (chữ, số âm) thì IsInvalid.</summary>
    public int? Value => int.TryParse(Entry.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var n) && n <= 99999 ? n : null;
    public bool IsInvalid => Entry.Trim().Length > 0 && Value is null;

    partial void OnEntryChanged(string value) { OnPropertyChanged(nameof(IsInvalid)); changed(this); }

    private static readonly CultureInfo Vi = CultureInfo.GetCultureInfo("vi-VN");
}

public sealed record WarehouseMatrixRow(string Label, bool Premium, IReadOnlyList<WarehouseCellViewModel> Cells)
{
    public string TotalText => Cells.Sum(c => c.Cell?.OnHand ?? 0).ToString("N0", CultureInfo.GetCultureInfo("vi-VN"));
}

/// <summary>
/// KHO HÀNG (19/12/2026): tồn kho theo mẫu × màu × size, nhập hàng, kiểm kê, báo hỏng, lịch sử. Số liệu từ sổ kho riêng (<see cref="StockStore"/>);
/// đơn bán và tồn Shopee lấy từ hai tab "Sản phẩm &amp; tồn", "Đơn hàng" của Google Sheet; hàng hoàn đã nhận được cộng lại tự động.
/// </summary>
public sealed partial class WarehouseViewModel : ObservableObject
{
    public const string ProductTab = "Sản phẩm & tồn", OrderTab = "Đơn hàng";
    private static readonly CultureInfo Vi = CultureInfo.GetCultureInfo("vi-VN");

    private readonly StockStore _store;
    private readonly Func<string, Task<string>>? _fetchTab;
    private readonly Func<IReadOnlyList<string>> _pickFiles;
    private readonly Func<DateTime> _now;
    private readonly Action<string> _notify;
    private readonly Dictionary<string, Dictionary<string, string>> _drafts = new()   // loại phiếu -> ô -> chữ đã gõ
        { [StockMoveKind.In] = new(), [StockMoveKind.Count] = new(), [StockMoveKind.Damaged] = new(), [StockMoveKind.Out] = new() };
    private IReadOnlyList<Order> _orders = [];
    private IReadOnlyList<WarehouseModelRow> _all = [];
    private Dictionary<string, StockCell> _cells = new();
    private bool _building;

    public WarehouseViewModel(StockStore store, Func<string, Task<string>>? fetchTab, Func<IReadOnlyList<string>> pickFiles, Func<DateTime> now, Action<string> notify, bool isDemo)
    {
        _store = store; _fetchTab = fetchTab; _pickFiles = pickFiles; _now = now; _notify = notify; IsDemoMode = isDemo;
        Tabs = [new("stock", "Tồn kho"), new(StockMoveKind.In, "Nhập kho"), new("bags", "Bao hàng"), new("shelves", "Kệ hàng"), new("returns", "Hàng hoàn chờ xác nhận"), new("pick", "Nhặt hàng"), new("low", "Sắp hết"), new("unknown", "Chưa nhận ra mã"), new(StockMoveKind.Count, "Kiểm kê"), new(StockMoveKind.Out, "Xuất kho"), new(StockMoveKind.Damaged, "Báo hỏng"), new("history", "Lịch sử")];
        Filters = [new("active", "Đang có hàng"), new("need", "Cần nhập"), new("idle", "Tồn lâu"), new("diff", "Lệch Shopee"), new("all", "Tất cả")];
        Tabs[0].IsSelected = true; Filters[0].IsSelected = true;
    }

    public bool IsDemoMode { get; }

    /// <summary>
    /// Chủ dự án 21/12/2026: trước mắt chỉ dùng hàng hoàn vào kệ; phần còn lại (tồn, nhập, bao, trừ kho...) vẫn chạy nhưng ẩn,
    /// bật lại bằng ô trong Cài đặt.
    /// </summary>
    [ObservableProperty] private bool _showAll = true;
    private static readonly string[] BasicTabs = ["returns", "shelves", "history"];

    partial void OnShowAllChanged(bool value)
    {
        foreach (var t in Tabs) t.IsHidden = !value && !BasicTabs.Contains(t.Key);
        Tab = value ? "stock" : "returns";
        if (!value) CountTodayOnly = false;
        OnPropertyChanged(nameof(ShowFetch));
        OnPropertyChanged(nameof(PlaceText));
        Refresh();
    }
    public IReadOnlyList<WarehouseChoice> Tabs { get; }
    public IReadOnlyList<WarehouseChoice> Filters { get; }

    [ObservableProperty] private string _tab = "stock";
    [ObservableProperty] private string _filter = "active";
    [ObservableProperty] private string _searchText = "";
    [ObservableProperty] private IReadOnlyList<WarehouseModelRow> _models = [];
    [ObservableProperty] private WarehouseModelRow? _selectedModel;
    [ObservableProperty] private IReadOnlyList<string> _sizes = [];
    [ObservableProperty] private IReadOnlyList<WarehouseMatrixRow> _matrix = [];
    [ObservableProperty] private IReadOnlyList<StockDoc> _docs = [];
    [ObservableProperty] private IReadOnlyList<UnmatchedReturn> _unmatched = [];
    [ObservableProperty] private string _note = "";
    [ObservableProperty] private string _summaryText = "";
    [ObservableProperty] private string _draftText = "";
    [ObservableProperty] private string _error = "";
    [ObservableProperty] private bool _isEmpty;
    [ObservableProperty] [NotifyCanExecuteChangedFor(nameof(UpdateFromSheetCommand), nameof(UpdateFromFileCommand))] private bool _isBusy;

    public bool IsHistory => Tab == "history";
    public bool IsBags => Tab == "bags";
    public bool IsShelves => Tab == "shelves";
    public bool IsReturns => Tab == "returns";
    /// <summary>Các tab dùng danh sách mẫu + bảng màu × size.</summary>
    public bool IsMatrix => Tab == "stock" || IsEntry && !IsPick;
    public bool IsEntry => _drafts.ContainsKey(Tab);
    public bool HasUnmatched => Unmatched.Count > 0;
    public string UnmatchedText => $"{Unmatched.Count:N0} món hàng hoàn đã nhận nhưng chưa rõ thuộc mẫu nào, chưa cộng vào kho";
    public bool CanFetch => _fetchTab is not null;
    public bool ShowFetch => ShowAll && CanFetch;
    public bool HasDraft => IsEntry && (Tab == StockMoveKind.In ? DraftBags.Any(b => b.Entries.Count > 0) : _drafts[Tab].Count > 0);
    /// <summary>Ô đã gõ của tab đang mở; tab Nhập kho là của bao đang chọn.</summary>
    private Dictionary<string, string>? Draft => Tab == StockMoveKind.In ? Bag().Entries : _drafts.GetValueOrDefault(Tab);
    public string SaveText => Tab switch { StockMoveKind.In => "Lưu phiếu nhập", StockMoveKind.Count => "Lưu kiểm kê", StockMoveKind.Out => "Lưu phiếu xuất", _ => "Lưu báo hỏng" };
    public string EntryHint => Tab switch
    {
        StockMoveKind.In => "Chọn bao ở trên, chọn mẫu bên trái rồi gõ số vào ô màu / size. Một bao có thể có nhiều mẫu.",
        StockMoveKind.Count => "Gõ TỔNG số đếm được (trên kệ, trong bao và chỗ khác), gồm cả hàng của đơn chưa gửi. Ô không đếm thì để trống. Chỉ đếm một kệ thì dùng tab Kệ hàng.",
        StockMoveKind.Out => "Hàng lấy ra KHÔNG theo đơn trên sàn: bán ngoài, làm mẫu, tặng, trả xưởng. Ghi lý do vào ô ghi chú.",
        StockMoveKind.Damaged => "Gõ số cái bị hỏng. Số này được trừ khỏi hàng bán được và ghi riêng vào hàng hỏng.",
        _ => "",
    };

    [RelayCommand] private void OpenTab(string? key) { if (key is not null) Tab = key; }
    [RelayCommand] private void SetFilter(string? key) { if (key is not null) Filter = key; }

    partial void OnTabChanged(string value)
    {
        foreach (var t in Tabs) t.IsSelected = t.Key == value;
        Note = ""; Error = "";
        foreach (var name in new[] { nameof(IsHistory), nameof(IsEntry), nameof(IsBags), nameof(IsShelves), nameof(IsReturns), nameof(IsPick), nameof(IsLowTab), nameof(IsUnknownTab), nameof(IsMatrix), nameof(IsReceiving), nameof(SaveText), nameof(EntryHint) })
            OnPropertyChanged(name);
        LastReturnText = "";
        if (value == StockMoveKind.In) Bag();
        BuildMatrix(); UpdateDraft();
    }

    partial void OnFilterChanged(string value) { foreach (var f in Filters) f.IsSelected = f.Key == value; ApplyFilter(); }
    partial void OnSearchTextChanged(string value) { ApplyFilter(); ApplyPlaceSearch(); FilterPick(); FilterLow(); }

    [RelayCommand] private void ClearSearch() => SearchText = "";
    partial void OnSelectedModelChanged(WarehouseModelRow? value) => BuildMatrix();

    // ---- bảng mã SKU
    [RelayCommand]
    private void ImportSkus()
    {
        var files = _pickFiles();
        if (files.Count == 0) return;
        var codes = 0;
        if (!Try(() =>
            {
                var list = files.Select(f => StockStore.ReadSkuFile(Path.GetFileName(f), File.ReadAllBytes(f))).FirstOrDefault(x => x is not null)
                    ?? throw new InvalidOperationException("Tệp không đúng bảng mã: cần các cột \"Mã SKU chính\", \"Mã phụ\", \"Tên sản phẩm\".");
                _store.SaveSkus(startAt: _now(), codes: list);
                codes = list.Count;
            })) return;
        Refresh();
        _notify(string.Format(Vi, "Đã nhập {0:N0} mã. Kho giờ theo danh sách này.", codes));
    }
    partial void OnUnmatchedChanged(IReadOnlyList<UnmatchedReturn> value) { OnPropertyChanged(nameof(HasUnmatched)); OnPropertyChanged(nameof(UnmatchedText)); }

    /// <summary>Dữ liệu hàng hoàn đổi (quét nhận, hoàn tác, đồng bộ): tính lại phần hàng hoàn quay về kho.</summary>
    public void LoadOrders(IReadOnlyList<Order> active, IReadOnlyList<Order> archived)
    {
        _orders = active.Concat(archived).Concat(_extraOrders).ToList();
        if (_shown) Refresh(); else _dirty = true;
        _ = SyncCloudAsync();
    }

    private bool _shown, _dirty = true;

    /// <summary>Màn hiện ra / ẩn đi (view gọi): ẩn thì không tính lại sổ kho, hiện mới tính.</summary>
    public void SetShown(bool shown)
    {
        _shown = shown;
        if (shown) _ = SyncCloudAsync();
        if (!shown || !_dirty) return;
        _dirty = false;
        Refresh();
    }

    public void Refresh()
    {
        var snap = _store.Load(_orders, _now());
        _cells = snap.Cells.ToDictionary(c => c.Variant.Id, StringComparer.Ordinal);
        _all = snap.Cells.GroupBy(c => c.ModelSku.Length > 0 ? c.ModelSku : c.Variant.ItemId).Select(g => new WarehouseModelRow(g.Key, g.ToList()))
            .OrderByDescending(m => m.OutCount > 0).ThenByDescending(m => m.Sold30).ThenBy(m => m.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        IsEmpty = snap.Baseline is null && snap.SubCodes.Count == 0;
        Unmatched = snap.Unmatched;
        Docs = ShowAll ? _store.Docs() : _store.Docs().Select(d => d with { Who = "" }).ToList();
        SummaryText = !ShowAll ? "Quét hàng hoàn như cũ, rồi bấm cho hàng vào kệ ở đây" : IsEmpty ? "Sổ kho chưa có số liệu" : string.Format(Vi, "{0:N0} mẫu, {1:N0} cái trong kho, {2:N0} cái chờ gửi, {3:N0} cái hỏng. Cập nhật {4:HH:mm dd/MM}",
            _all.Count, _all.Sum(m => m.OnHand), _all.Sum(m => m.Pending), _all.Sum(m => m.Damaged), snap.LastImport);
        if (Filter == "active" && _all.Count > 0 && !_all.Any(m => m.IsActive)) Filter = "all";   // chưa nhập / đếm gì thì vẫn thấy danh sách
        foreach (var f in Filters) { f.CountText = _all.Count(m => Matches(m, f.Key)).ToString("N0", Vi); f.IsUrgent = f.Key == "need" && _all.Any(m => m.NeedsStock); }
        ApplyFilter();
        RefreshPlaces(snap);
        RefreshPick(snap);
        RefreshLow(snap);
        RefreshUnknown(snap);
        UpdateDraft();
    }

    private static bool Matches(WarehouseModelRow m, string key) => key switch
    {
        "active" => m.IsActive, "need" => m.NeedsStock, "idle" => m.IsIdle, "diff" => m.DiffCount > 0, _ => true,
    };

    private void ApplyFilter()
    {
        var terms = ProductLookup.Terms(SearchText);
        var keep = SelectedModel?.ItemId;
        Models = _all.Where(m => Matches(m, Filter) && terms.All(m.SearchKey.Contains)).ToList();
        var next = Models.FirstOrDefault(m => m.ItemId == keep) ?? Models.FirstOrDefault();
        if (ReferenceEquals(next, SelectedModel)) BuildMatrix(); else SelectedModel = next;
    }

    private void BuildMatrix()
    {
        _building = true;
        var draft = Draft;
        var cells = SelectedModel?.Cells ?? [];
        var sizes = cells.Select(c => c.Variant.Size).DistinctBy(LegacyText.Key).OrderBy(StockRules.SizeRank).ThenBy(s => s, StringComparer.CurrentCultureIgnoreCase).ToList();
        Sizes = sizes.Select(s => s.Length == 0 ? "Số lượng" : s).ToList();
        // một mã SKU có thể gồm nhiều bài đăng: trùng màu + size thì tách thành dòng riêng, không che mất số nào
        var listings = cells.Select(c => c.Variant.ItemId).Distinct().ToList();
        var rows = cells.GroupBy(c => (Color: LegacyText.Key(c.Variant.Color), c.Variant.Premium))
            .OrderBy(g => g.First().Variant.Color, StringComparer.CurrentCultureIgnoreCase).ThenBy(g => g.Key.Premium)
            .SelectMany(g => g.GroupBy(c => LegacyText.Key(c.Variant.Size)).All(x => x.Count() == 1)
                ? [(Cells: g.ToList(), g.Key.Premium, Label: g.First().Variant.ColorLabel)]
                : g.GroupBy(c => c.Variant.ItemId).Select(x => (Cells: x.ToList(), g.Key.Premium, Label: $"{g.First().Variant.ColorLabel} · bài {listings.IndexOf(x.Key) + 1}")));
        Matrix = rows.Select(g => new WarehouseMatrixRow(g.Label, g.Premium, sizes.Select(s =>
            {
                var cell = g.Cells.FirstOrDefault(c => LegacyText.Key(c.Variant.Size) == LegacyText.Key(s));
                return new WarehouseCellViewModel(cell, cell is null ? "" : draft?.GetValueOrDefault(cell.Variant.Id) ?? "", OnEntry);
            }).ToList())).ToList();
        _building = false;
    }

    private void OnEntry(WarehouseCellViewModel cell)
    {
        if (_building || cell.Cell is null || Draft is not { } draft) return;
        if (cell.Entry.Trim().Length == 0) draft.Remove(cell.Cell.Variant.Id); else draft[cell.Cell.Variant.Id] = cell.Entry.Trim();
        Error = "";
        UpdateDraft();
    }

    /// <summary>Các dòng của phiếu đang gõ; null nếu còn ô gõ sai.</summary>
    private List<StockLine>? DraftLines()
    {
        var lines = new List<StockLine>();
        foreach (var (id, text) in Draft!)
        {
            if (!_cells.TryGetValue(id, out var cell) || !int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var n) || n > 99999) return null;
            if (n > 0 || Tab == StockMoveKind.Count) lines.Add(new StockLine(id, n, cell.OnHand));
        }
        return lines;
    }

    private void UpdateDraft()
    {
        OnPropertyChanged(nameof(HasDraft));
        if (!IsEntry) { DraftText = ""; return; }
        if (Tab == StockMoveKind.In)
        {
            UpdateBagTexts();
            var bags = DraftNewBags();
            DraftText = bags is null ? "Có ô gõ chưa đúng, chỉ gõ số nguyên" : bags.Count == 0 ? "Phiếu chưa có số nào"
                : string.Format(Vi, "Phiếu có {0:N0} bao, {1:N0} cái", bags.Count, bags.Sum(b => b.Lines.Sum(l => l.Qty)));
            return;
        }
        var lines = DraftLines();
        DraftText = lines is null ? "Có ô gõ chưa đúng, chỉ gõ số nguyên" : lines.Count == 0 ? "Phiếu chưa có số nào" : Tab == StockMoveKind.Count
            ? string.Format(Vi, "Đã đếm {0:N0} ô, chênh {1:+#,0;-#,0;0} cái so với sổ", lines.Count, lines.Sum(l => l.Qty - l.OnHand))
            : string.Format(Vi, "Phiếu có {0:N0} mẫu, {1:N0} cái", lines.Select(l => _cells[l.VariantId].Variant.ItemId).Distinct().Count(), lines.Sum(l => l.Qty));
    }

    [RelayCommand]
    private void SaveDraft()
    {
        if (!IsEntry) return;
        if (Tab == StockMoveKind.In) { SaveBags(); return; }
        var lines = DraftLines();
        if (lines is null) { Error = "Có ô gõ chưa đúng, chỉ gõ số nguyên."; return; }
        if (lines.Count == 0) { Error = "Phiếu chưa có số nào."; return; }
        if (Tab == StockMoveKind.Out && Note.Trim().Length == 0) { Error = "Ghi lý do xuất vào ô ghi chú."; return; }
        if (Tab is StockMoveKind.Damaged or StockMoveKind.Out && lines.FirstOrDefault(l => l.Qty > l.OnHand) is { } over)
        {
            Error = $"{_cells[over.VariantId].Variant.Label}: {(Tab == StockMoveKind.Out ? "xuất" : "báo hỏng")} {over.Qty} nhưng trong kho chỉ có {over.OnHand}.";
            return;
        }
        if (!Try(() => _store.Post(Tab, lines, Note, _now()))) return;
        var done = DraftText;
        _drafts[Tab].Clear(); Note = "";
        Refresh();
        _ = SyncCloudAsync();
        _notify($"Đã lưu. {done}. Nhầm thì vào Lịch sử bấm Hoàn tác.");
    }

    [RelayCommand]
    private void ClearDraft()
    {
        if (!IsEntry) return;
        Note = ""; Error = "";
        if (Tab == StockMoveKind.In) ResetBags(); else _drafts[Tab].Clear();
        BuildMatrix(); UpdateDraft();
    }

    /// <summary>Điền sẵn số gợi ý (đủ bán 30 ngày) cho mẫu đang chọn; người dùng xem lại rồi mới lưu.</summary>
    [RelayCommand]
    private void FillSuggestion()
    {
        if (Tab != StockMoveKind.In) Tab = StockMoveKind.In;
        var n = 0;
        foreach (var c in Matrix.SelectMany(r => r.Cells)) if (c.Cell is { SuggestIn: > 0 } s) { c.Entry = s.SuggestIn.ToString(CultureInfo.InvariantCulture); n++; }
        if (n == 0) _notify("Mẫu này chưa cần nhập thêm.");
    }

    [RelayCommand]
    private void UndoDoc(StockDoc? doc)
    {
        var done = false;
        if (doc is null || !doc.CanUndo || !Try(() => done = _store.Undo(doc.Id, _now())) || !done) return;
        Refresh();
        _notify($"Đã hoàn tác phiếu {doc.KindText.ToLowerInvariant()} lúc {doc.At:HH:mm dd/MM}.");
    }

    private bool NotBusy => !IsBusy;

    [RelayCommand(CanExecute = nameof(NotBusy))]
    private async Task UpdateFromSheetAsync()
    {
        if (_fetchTab is null) return;
        await RunImportAsync(async () =>
        {
            var products = await _fetchTab(ProductTab);
            var orders = await _fetchTab(OrderTab);
            return [("sp.csv", Encoding.UTF8.GetBytes(products)), ("don.csv", Encoding.UTF8.GetBytes(orders))];
        });
    }

    [RelayCommand(CanExecute = nameof(NotBusy))]
    private async Task UpdateFromFileAsync()
    {
        var files = _pickFiles();
        if (files.Count == 0) return;
        await RunImportAsync(() => Task.Run(() => files.Select(f => (Path.GetFileName(f), File.ReadAllBytes(f))).ToList()));
    }

    /// <summary>Tệp đơn bán của TikTok Shop / Salework (nhiều kiểu tên cột); null = không phải.</summary>
    private static List<Dictionary<string, string>>? OtherSales(string name, byte[] bytes) =>
        new[] { new[] { "Order ID", "Order Status" }, ["Mã đơn hàng", "Tên sản phẩm"], ["Mã đơn hàng", "Tên sản phẩm trên sàn"], ["ID đơn hàng", "Tên sản phẩm"] }
            .Select(h => SpreadsheetReader.ReadTableWith(name, bytes, h)).FirstOrDefault(t => t is { Count: > 0 } && StockRules.IsOtherSales(t[0].Keys));

    /// <summary>Tên người đang làm, ghi vào từng phiếu.</summary>
    public string Who
    {
        get => _store.Who;
        set { if (value.Trim() == _store.Who) return; Try(() => _store.Who = value); OnPropertyChanged(); }
    }

    private async Task RunImportAsync(Func<Task<List<(string Name, byte[] Bytes)>>> load)
    {
        IsBusy = true; Error = "";
        try
        {
            var files = await load();
            var r = await Task.Run(() =>
            {
                List<Dictionary<string, string>>? Find(string[] headers) => files.Select(f => SpreadsheetReader.ReadTableWith(f.Name, f.Bytes, headers)).FirstOrDefault(t => t is not null);
                var other = files.Select(f => OtherSales(f.Name, f.Bytes)).FirstOrDefault(t => t is not null);
                if (other is not null)
                {
                    var (variants, lines, _) = StockRules.ReadOtherSales(other, _store.SubCodes());
                    return _store.ImportSales(variants, lines, _now());
                }
                var products = Find(StockRules.ProductHeaders) ?? throw new InvalidOperationException($"Không thấy tab \"{ProductTab}\".");
                var orders = Find(StockRules.SaleHeaders) ?? throw new InvalidOperationException($"Không thấy tab \"{OrderTab}\".");
                return _store.Import(StockRules.ReadProducts(products).Variants, StockRules.ReadSales(orders).Lines, _now());
            });
            Refresh();
            _notify(r.First ? $"Đã mở sổ kho với {r.Variants:N0} loại hàng." : $"Đã cập nhật kho: {r.SoldOrders:N0} đơn vừa rời kho, trừ {r.SoldUnits:N0} cái.");
            if (r.UnknownStatuses.Count > 0) Error = "Có trạng thái đơn lạ, chưa trừ kho: " + string.Join(", ", r.UnknownStatuses);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException) { Error = "Chưa cập nhật được, số liệu cũ giữ nguyên. " + ex.Message; }
        finally { IsBusy = false; }
    }
}
