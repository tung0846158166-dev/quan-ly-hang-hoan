using QuanLyHangHoan.Core.Import;
using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using QuanLyHangHoan.App.Services;
using QuanLyHangHoan.Core.Models;
using QuanLyHangHoan.Core.Stats;
using QuanLyHangHoan.Core.Stock;
using QuanLyHangHoan.Data;
using SpreadsheetError = QuanLyHangHoan.Data.Import.SpreadsheetFormatException;

namespace QuanLyHangHoan.App.ViewModels;

/// <summary>Một bao đang gõ trong phiếu nhập (chưa có số, app đánh số khi lưu).</summary>
public sealed partial class BagDraft : ObservableObject
{
    [ObservableProperty] private string _title = "";
    [ObservableProperty] private string _location = "";
    [ObservableProperty] private string _detail = "Chưa có số";
    [ObservableProperty] private bool _isSelected;
    public Dictionary<string, string> Entries { get; } = new();
}

public sealed partial class BagLineRow(string variantId, string name, int qty) : ObservableObject
{
    public string VariantId { get; } = variantId;
    public string Name { get; } = name;
    public int Qty { get; } = qty;
    [ObservableProperty] private string _take = "";
}

public sealed record BagRow(StockBag Bag, string Contents)
{
    public int No => Bag.No;
    public string Location => Bag.Location;
    public int Units => Bag.Units;
    public DateTime At => Bag.At;
}

public sealed record ShelfRow(StockShelf Shelf, string Name, int Bagged, string Status, string StatusKey)
{
    public string Code => Shelf.Code;
    public int Qty => Shelf.Qty;
}

/// <summary>Bao có loại hàng của kệ đang chọn.</summary>
public sealed partial class ShelfSource(int no, string location, int qty, DateTime at, bool oldest) : ObservableObject
{
    public int No { get; } = no;
    public string Info => $"Bao {No}, vị trí {location}, còn {qty}, nhập {at:dd/MM}" + (oldest ? " (cũ nhất, nên lấy trước)" : "");
    public int Qty { get; } = qty;
    [ObservableProperty] private string _take = "";
}

public sealed partial class ReturnRow(PendingReturn item, string name) : ObservableObject
{
    public PendingReturn Item { get; } = item;
    public string Name { get; } = name;
    /// <summary>Được tick để vào kệ cả loạt.</summary>
    [ObservableProperty] private bool _isChosen;
    public string Tracking => Item.Order.ReturnTrack.Length > 0 ? Item.Order.ReturnTrack : Item.Order.Track;
    public string Detail => $"{Name}, {Item.Qty} cái, đơn {Item.Order.OrderId}" + (Item.LooksDamaged ? ". Đã đánh dấu bẩn / rách khi nhận" : "");
}

public sealed record HeldRow(DecidedReturn Item, string Name)
{
    public bool IsDirty => Item.Outcome == ReturnOutcome.Dirty;
    public string Kind => IsDirty ? "Rách, bẩn" : "Sai, thiếu, lỗi";
    public string Detail => $"{Item.Tracking}  {Name}, {Item.Qty} cái, đơn {Item.OrderId}, ghi lúc {Item.At:HH:mm dd/MM}";
}

/// <summary>Bao, kệ và hàng hoàn chờ xác nhận.</summary>
public sealed partial class WarehouseViewModel
{
    private Action<IReadOnlyList<StockLabel>> _print = labels => LabelRenderer.Print(labels);
    private Func<string, string?> _pickTemplatePath = name => new WindowsFileSaveService().PickSavePath("Lưu file Excel mẫu nhập kho", name, "Excel (*.xlsx)|*.xlsx");
    private Func<Order, string, Task<string?>>? _complain;
    private IReadOnlyList<Order> _extraOrders = [];
    private StockSnapshot? _snapshot;

    /// <summary>Gắn các việc cần tới phần còn lại của app (in, lưu tệp, chuyển khiếu nại) và hàng hoàn mẫu của --demo.</summary>
    public void Attach(Func<Order, string, Task<string?>>? complain = null, IReadOnlyList<Order>? extraOrders = null,
        Action<IReadOnlyList<StockLabel>>? print = null, Func<string, string?>? pickTemplatePath = null)
    {
        _complain = complain ?? _complain;
        if (extraOrders is not null) { _extraOrders = extraOrders; _orders = _orders.Concat(extraOrders).ToList(); _dirty = true; }
        _print = print ?? _print;
        _pickTemplatePath = pickTemplatePath ?? _pickTemplatePath;
    }

    /// <summary>Tên ngắn mà vẫn phân biệt được: mã mẫu; không có thì loại hàng + phần sau dấu "/" ("Áo Hoodie · Shark").</summary>
    internal static string ModelName(string product, int max)
    {
        var code = ProductNames.ModelCode(product);
        if (code.Length > 0) return code;
        if (product.Length <= max) return product;
        var slash = product.LastIndexOf('/');
        var tail = slash < 0 ? "" : product[(slash + 1)..].Trim();
        if (tail.Length == 0) return product[..max].TrimEnd() + "…";
        return string.Join(' ', product.Split(' ', StringSplitOptions.RemoveEmptyEntries).Take(2)) + " · " + (tail.Length <= max ? tail : tail[..max].TrimEnd() + "…");
    }

    private string NameOf(string variantId) =>
        _cells.TryGetValue(variantId, out var c) ? $"{(c.ModelSku.Length > 0 ? c.ModelSku : ModelName(c.Variant.Product, 22))} {c.Variant.Label}" : variantId;

    private void RefreshPlaces(StockSnapshot snap)
    {
        _snapshot = snap;
        _bags = snap.Bags.Select(b => new BagRow(b, string.Join(", ", b.Lines.Select(l => $"{NameOf(l.VariantId)}: {l.Qty}")))).ToList();
        _shelves = snap.Shelves.Where(s => _cells.ContainsKey(s.VariantId)).Select(s =>
        {
            var c = _cells[s.VariantId];
            var (status, key) = !c.ShelfLow ? ("Đủ", "ok") : c.Bagged > 0 ? ("Cần lấy thêm", "out")
                : c.Loose > 0 ? ("Ít, còn hàng chưa xếp", "low") : ("Hết bao, cần nhập xưởng", "low");
            return new ShelfRow(s, NameOf(s.VariantId), c.Bagged, status, key);
        }).OrderBy(r => r.StatusKey switch { "out" => 0, "low" => 1, _ => 2 }).ThenBy(r => r.Code.Length).ThenBy(r => r.Code, StringComparer.Ordinal).ToList();
        var chosen = _returns.Where(r => r.IsChosen).Select(r => r.Item.Key).ToHashSet(StringComparer.Ordinal);
        _returns = snap.ReturnQueue.Select(r => new ReturnRow(r, NameOf(r.VariantId)) { IsChosen = chosen.Contains(r.Key) }).ToList();
        foreach (var row in _returns) row.PropertyChanged += (_, _) => RefreshChosen();
        var sold = _cells.ToDictionary(x => x.Key, x => x.Value.Sold30, StringComparer.Ordinal);
        _toCount = StockRules.ToCount(_shelves.Select(s => s.Shelf.VariantId), snap.Counted, sold, _now(), CountPerDay).ToHashSet(StringComparer.Ordinal);
        _countedRecently = _shelves.Count(s => snap.Counted.TryGetValue(s.Shelf.VariantId, out var at) && at > _now().AddDays(-StockRules.CountEveryDays));
        OnPropertyChanged(nameof(CountProgress));
        OnPropertyChanged(nameof(CountTodayText));
        ApplyPlaceSearch();
        HeldRows = snap.Held.Select(h => new HeldRow(h, NameOf(h.VariantId))).ToList();

        TabOf("bags").CountText = _bags.Count > 0 ? _bags.Count.ToString("N0", Vi) : "";
        var low = _shelves.Count(r => r.StatusKey == "out");
        TabOf("shelves").CountText = low > 0 ? low.ToString("N0", Vi) : "";
        TabOf("shelves").IsUrgent = low > 0;
        TabOf("returns").CountText = _returns.Count > 0 ? _returns.Count.ToString("N0", Vi) : "";
        TabOf("returns").IsUrgent = _returns.Count > 0;
        OnPropertyChanged(nameof(PlaceText));
    }

    private List<BagRow> _bags = [];
    private List<ShelfRow> _shelves = [];
    private List<ReturnRow> _returns = [];

    /// <summary>Ô tìm trên cùng cũng lọc bao, kệ và hàng chờ xác nhận (không phân biệt dấu).</summary>
    private void ApplyPlaceSearch()
    {
        var terms = ProductLookup.Terms(SearchText);
        bool Hit(string text) { var key = LegacyText.Key(text); return terms.All(key.Contains); }
        var keepBag = SelectedBagRow?.No;
        var keepShelf = SelectedShelf?.Code;
        BagRows = _bags.Where(b => Hit($"bao {b.No} {b.Bag.Location} {b.Contents} {string.Join(" ", b.Bag.Lines.Select(l => FullName(l.VariantId)))}")).ToList();
        SelectedBagRow = BagRows.FirstOrDefault(b => b.No == keepBag) ?? BagRows.FirstOrDefault();
        ShelfRows = _shelves.Where(r => (!CountTodayOnly || _toCount.Contains(r.Shelf.VariantId)) && Hit($"{r.Code} {r.Name} {FullName(r.Shelf.VariantId)}")).ToList();
        SelectedShelf = ShelfRows.FirstOrDefault(r => r.Code == keepShelf);
        BuildShelfLines();
        ReturnRows = _returns.Where(r => Hit($"{r.Tracking} {r.Name} {r.Item.Order.OrderId} {FullName(r.Item.VariantId)}")).ToList();
        RefreshChosen();
    }

    private string FullName(string variantId) => _cells.TryGetValue(variantId, out var c) ? c.Variant.Product : "";

    private WarehouseChoice TabOf(string key) => Tabs.First(t => t.Key == key);

    public string PlaceText => _snapshot is null || IsEmpty || !ShowAll ? "" : string.Format(Vi, "{0:N0} cái trong {1:N0} bao, {2:N0} cái trên kệ, {3:N0} cái chưa xếp",
        _all.Sum(m => m.Cells.Sum(c => c.Bagged)), _bags.Count, _all.Sum(m => m.Cells.Sum(c => c.Shelf)), _all.Sum(m => m.Cells.Sum(c => c.Loose)));

    /// <summary>Chạy một thao tác ghi sổ hoặc tệp; lỗi thì hiện ra, không đổi gì.</summary>
    private bool Try(Action work)
    {
        Error = "";
        try { work(); return true; }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or UnauthorizedAccessException or InvalidDataException
                                       or SpreadsheetError or Microsoft.Data.Sqlite.SqliteException)
        {
            Error = ex.Message;
            return false;
        }
    }

    private static int? Qty(string text) => int.TryParse(text.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var n) && n <= 99999 ? n : null;

    // ---- phiếu nhập nhiều bao

    public ObservableCollection<BagDraft> DraftBags { get; } = [];
    [ObservableProperty] private BagDraft? _currentBag;
    /// <summary>Hàng đang có sẵn trong kho (lần đầu xếp vào bao): không cộng thêm vào tổng.</summary>
    [ObservableProperty] private bool _existingGoods;
    [ObservableProperty] [NotifyCanExecuteChangedFor(nameof(PrintSavedBagsCommand))] private IReadOnlyList<int> _savedBags = [];

    public bool IsReceiving => Tab == StockMoveKind.In;

    private BagDraft Bag()
    {
        if (CurrentBag is { } b) return b;
        if (DraftBags.Count == 0) DraftBags.Add(new BagDraft { Title = "Bao mới 1" });
        return CurrentBag = DraftBags[0];
    }

    partial void OnCurrentBagChanged(BagDraft? value)
    {
        foreach (var b in DraftBags) b.IsSelected = b == value;
        if (value is null) return;
        BuildMatrix();
        UpdateDraft();
    }

    [RelayCommand]
    private void AddBag()
    {
        var bag = new BagDraft { Location = DraftBags.LastOrDefault()?.Location ?? "" };
        DraftBags.Add(bag);
        Renumber();
        CurrentBag = bag;
    }

    [RelayCommand] private void SelectBag(BagDraft? bag) { if (bag is not null) CurrentBag = bag; }

    [RelayCommand]
    private void RemoveBag()
    {
        if (CurrentBag is not { } bag) return;
        var i = DraftBags.IndexOf(bag);
        DraftBags.Remove(bag);
        Renumber();
        CurrentBag = null;
        CurrentBag = DraftBags.Count > 0 ? DraftBags[Math.Max(0, i - 1)] : Bag();
    }

    private void Renumber() { for (var i = 0; i < DraftBags.Count; i++) DraftBags[i].Title = $"Bao mới {i + 1}"; }

    private void ResetBags()
    {
        DraftBags.Clear();
        CurrentBag = null;
        Bag();
    }

    private void UpdateBagTexts()
    {
        foreach (var b in DraftBags)
        {
            var n = b.Entries.Values.Sum(v => Qty(v) ?? 0);
            b.Detail = n == 0 ? "Chưa có số" : $"{n:N0} cái, {b.Entries.Count} loại";
        }
    }

    /// <summary>Các bao có số; null nếu còn ô gõ sai.</summary>
    private List<NewBag>? DraftNewBags()
    {
        var list = new List<NewBag>();
        foreach (var b in DraftBags)
        {
            var lines = new List<BagLine>();
            foreach (var (id, text) in b.Entries)
            {
                if (!_cells.ContainsKey(id) || Qty(text) is not { } n) return null;
                if (n > 0) lines.Add(new BagLine(id, n));
            }
            if (lines.Count > 0) list.Add(new NewBag(b.Location, lines));
        }
        return list;
    }

    private void SaveBags()
    {
        if (DraftNewBags() is not { } bags) { Error = "Có ô gõ chưa đúng, chỉ gõ số nguyên."; return; }
        if (bags.Count == 0) { Error = "Phiếu chưa có số nào."; return; }
        IReadOnlyList<int> numbers = [];
        if (!Try(() => numbers = _store.ReceiveBags(bags, ExistingGoods, Note, _now()))) return;
        ResetBags();
        Note = "";
        ExistingGoods = false;
        SavedBags = numbers;
        Refresh();
        BuildMatrix();
        _notify($"Đã lưu {numbers.Count} bao (bao {string.Join(", ", numbers)}). Bấm In tem bao vừa lưu để dán lên bao.");
    }

    [RelayCommand]
    private void ExportTemplate()
    {
        if (_cells.Count == 0) { Error = "Sổ kho chưa có hàng, chưa tạo được file mẫu."; return; }
        if (_pickTemplatePath($"NhapKho-mau-{_now():yyyyMMdd}.xlsx") is not { } path) return;
        if (Try(() => File.WriteAllBytes(path, BagSheet.Template(_cells.Values.Select(c => c.Variant)))))
            _notify("Đã lưu file mẫu. Điền cột Bao, Vị trí, Số lượng rồi bấm Nhập từ Excel.");
    }

    /// <summary>Đọc file đã điền vào phiếu để xem lại; chưa ghi sổ cho tới khi bấm Lưu.</summary>
    [RelayCommand]
    private void ImportBags()
    {
        var files = _pickFiles();
        if (files.Count == 0) return;
        List<NewBag> bags = [];
        List<string> errors = [];
        if (!Try(() => (bags, errors) = BagSheet.Read(Path.GetFileName(files[0]), File.ReadAllBytes(files[0]), _cells.Keys.ToHashSet(StringComparer.Ordinal)))) return;
        if (errors.Count > 0) { Error = string.Join(Environment.NewLine, errors.Take(8)); return; }
        DraftBags.Clear();
        CurrentBag = null;
        foreach (var b in bags)
        {
            var draft = new BagDraft { Location = b.Location };
            foreach (var l in b.Lines) draft.Entries[l.VariantId] = l.Qty.ToString(CultureInfo.InvariantCulture);
            DraftBags.Add(draft);
        }
        Renumber();
        CurrentBag = DraftBags[0];
        _notify($"Đã đọc {bags.Count} bao từ file. Xem lại rồi bấm Lưu phiếu nhập.");
    }

    [RelayCommand(CanExecute = nameof(HasSavedBags))] private void PrintSavedBags() => PrintBags(SavedBags);
    private bool HasSavedBags => SavedBags.Count > 0;

    private void PrintBags(IReadOnlyList<int> numbers)
    {
        var labels = BagRows.Where(b => numbers.Contains(b.No))
            .Select(b => (StockLabel)new BagLabel(b.No, b.Location, b.At, b.Bag.Lines.Select(l => (NameOf(l.VariantId), l.Qty)).ToList())).ToList();
        if (labels.Count > 0) Print(labels);
    }

    private void Print(IReadOnlyList<StockLabel> labels)
    {
        Error = "";
        try { _print(labels); }
        catch (Exception ex) when (ex is not OutOfMemoryException) { Error = "Chưa in được: " + ex.Message; }
    }

    // ---- bao hàng

    [ObservableProperty] private IReadOnlyList<BagRow> _bagRows = [];
    [ObservableProperty] private BagRow? _selectedBagRow;
    [ObservableProperty] private IReadOnlyList<BagLineRow> _bagLines = [];
    [ObservableProperty] private string _bagLocation = "";

    partial void OnSelectedBagRowChanged(BagRow? value)
    {
        BagLocation = value?.Location ?? "";
        BagLines = value?.Bag.Lines.Select(l => new BagLineRow(l.VariantId, NameOf(l.VariantId), l.Qty)).ToList() ?? [];
    }

    [RelayCommand]
    private void SaveLocation()
    {
        if (SelectedBagRow is not { } bag || !Try(() => _store.SetBagLocation(bag.No, BagLocation))) return;
        Refresh();
        _notify($"Đã đổi vị trí bao {bag.No}.");
    }

    [RelayCommand] private void PrintBag() { if (SelectedBagRow is { } b) PrintBags([b.No]); }

    [RelayCommand]
    private void TakeFromBag(BagLineRow? line)
    {
        if (line is not null && SelectedBagRow is { } bag) Take(bag.No, line.VariantId, line.Take.Trim().Length == 0 ? line.Qty : Qty(line.Take));
    }

    private void Take(int bagNo, string variantId, int? qty)
    {
        if (qty is not { } n) { Error = "Chỉ gõ số nguyên."; return; }
        var code = "";
        if (!Try(() => { _store.MoveToShelf(bagNo, variantId, n, _now()); code = _store.AddShelf(variantId); })) return;
        Refresh();
        _notify($"Đã chuyển {n} cái từ bao {bagNo} ra kệ {code}.");
    }

    // ---- kệ hàng

    [ObservableProperty] private IReadOnlyList<ShelfRow> _shelfRows = [];
    [ObservableProperty] private ShelfRow? _selectedShelf;
    [ObservableProperty] private IReadOnlyList<ShelfSource> _shelfSources = [];
    [ObservableProperty] private string _shelfCount = "";

    partial void OnSelectedShelfChanged(ShelfRow? value)
    {
        ShelfCount = "";
        OnPropertyChanged(nameof(LastCountText));
        DeleteArmed = false;
        var found = value is null || _snapshot is null ? []
            : _snapshot.Bags.SelectMany(b => b.Lines.Where(l => l.VariantId == value.Shelf.VariantId).Select(l => (Bag: b, l.Qty))).ToList();
        ShelfSources = found.Select((x, i) => new ShelfSource(x.Bag.No, x.Bag.Location, x.Qty, x.Bag.At, i == 0)).ToList();
    }

    [RelayCommand]
    private void TakeToShelf(ShelfSource? source)
    {
        if (source is not null && SelectedShelf is { } shelf) Take(source.No, shelf.Shelf.VariantId, source.Take.Trim().Length == 0 ? source.Qty : Qty(source.Take));
    }

    [RelayCommand]
    private void SaveShelfCount()
    {
        if (SelectedShelf is not { } shelf) return;
        if (Qty(ShelfCount) is not { } n) { Error = "Gõ số đếm được trên kệ."; return; }
        if (!Try(() => _store.CountShelf(shelf.Shelf.VariantId, n, _now()))) return;
        Refresh();
        _ = SyncCloudAsync();
        _notify($"Kệ {shelf.Code} đã ghi {n} cái.");
    }

    /// <summary>Tạo kệ cho mọi phân loại của mẫu đang chọn còn hàng hoặc còn bán.</summary>
    [RelayCommand]
    private void AddShelvesForModel()
    {
        if (SelectedModel is not { } model) return;
        var wanted = model.Cells.Where(c => c.OnHand > 0 || c.Sold30 > 0).OrderBy(c => c.Variant.ColorLabel, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(c => StockRules.SizeRank(c.Variant.Size)).ToList();
        if (wanted.Count == 0) { _notify("Mẫu này không có loại nào đang có hàng hoặc đang bán."); return; }
        var had = _shelves.Where(r => wanted.Any(c => c.Variant.Id == r.Shelf.VariantId)).Select(r => r.Code).ToList();
        var name = model.Name;
        if (had.Count == wanted.Count) { _notify($"Mẫu {name} đã có kệ rồi ({string.Join(", ", had)}), không tạo thêm."); return; }
        if (!Try(() => { foreach (var c in wanted) _store.AddShelf(c.Variant.Id); })) return;
        Refresh();
        _notify($"Đã tạo {wanted.Count - had.Count} kệ mới cho {name}." + (had.Count > 0 ? $" {had.Count} loại đã có kệ từ trước." : "") + " Vào tab Kệ hàng để in tem.");
    }

    // ---- kiểm kê dần từng kệ: mỗi ngày vài kệ, hết một vòng trong 30 ngày
    public const int CountPerDay = 10;
    private HashSet<string> _toCount = [];
    private int _countedRecently;

    /// <summary>Chỉ hiện các kệ nên đếm hôm nay.</summary>
    [ObservableProperty] private bool _countTodayOnly;
    partial void OnCountTodayOnlyChanged(bool value) => ApplyPlaceSearch();

    public string CountProgress => _shelves.Count == 0 ? "" : string.Format(Vi, "Đã đếm {0:N0}/{1:N0} kệ trong {2} ngày qua", _countedRecently, _shelves.Count, StockRules.CountEveryDays);
    public string CountTodayText => _toCount.Count == 0 ? "Không có kệ nào cần đếm" : $"Kệ nên đếm hôm nay ({_toCount.Count})";
    public string LastCountText => SelectedShelf is not { } s || _snapshot is null ? "" : _snapshot.Counted.TryGetValue(s.Shelf.VariantId, out var at) ? $"Đếm lần cuối {at:HH:mm dd/MM/yyyy}" : "Kệ này chưa đếm lần nào";

    // ---- quét mã kệ rồi gõ số
    [ObservableProperty] private string _shelfScan = "";
    [ObservableProperty] private string _shelfAdd = "";

    /// <summary>Nhận tem kệ (QR "QLK:K:K-07" hoặc mã vạch "900007") hay gõ tay "K-07", "7". true = đã chọn được kệ.</summary>
    public bool OpenScannedShelf()
    {
        var text = ShelfScan.Trim().ToUpperInvariant();
        ShelfScan = ""; Error = "";
        if (text.Length == 0) return false;
        var digits = new string((text.Length == 6 && text[0] == '9' && text.All(char.IsAsciiDigit) ? text[1..] : text.Split(':')[^1]).Where(char.IsAsciiDigit).ToArray());
        var row = int.TryParse(digits, out var no) ? _shelves.FirstOrDefault(r => int.Parse(r.Code[2..]) == no) : null;
        if (row is null) { Error = $"Không có kệ nào mang mã {text}."; return false; }
        if (!ShelfRows.Contains(row)) { CountTodayOnly = false; SearchText = ""; }
        SelectedShelf = ShelfRows.FirstOrDefault(r => r.Code == row.Code);
        ShelfAdd = "";
        return true;
    }

    [RelayCommand]
    private void FillShelf()
    {
        if (SelectedShelf is not { } shelf) return;
        if (Qty(ShelfAdd) is not (> 0 and var n)) { Error = "Gõ số cái bỏ vào kệ."; return; }
        if (!Try(() => _store.FillShelf(shelf.Shelf.VariantId, n, _now()))) return;
        ShelfAdd = "";
        Refresh();
        _notify($"Đã bỏ {n} cái vào kệ {shelf.Code}.");
    }

    // ---- xóa kệ: bấm hai lần
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(DeleteShelfText))] private bool _deleteArmed;
    public string DeleteShelfText => !DeleteArmed || SelectedShelf is not { } s ? "Xóa kệ"
        : s.Qty > 0 ? $"Bấm lần nữa: xóa {s.Code}, {s.Qty} cái về chưa xếp" : $"Bấm lần nữa để xóa {s.Code}";

    [RelayCommand]
    private void DeleteShelf()
    {
        if (SelectedShelf is not { } shelf) return;
        if (!DeleteArmed) { DeleteArmed = true; return; }
        DeleteArmed = false;
        if (!Try(() => _store.RemoveShelf(shelf.Shelf.VariantId, _now()))) return;
        Refresh();
        _notify($"Đã xóa kệ {shelf.Code}.");
    }

    private ShelfLabel LabelOf(ShelfRow r)
    {
        var v = _cells[r.Shelf.VariantId].Variant;
        return new ShelfLabel(r.Code, ModelName(v.Product, 40), v.ColorLabel, v.Size);
    }

    [RelayCommand] private void PrintShelf() { if (SelectedShelf is { } s) Print([LabelOf(s)]); }

    [RelayCommand]
    private void PrintAllShelves()
    {
        if (ShelfRows.Count > 0) Print(ShelfRows.OrderBy(r => r.Code.Length).ThenBy(r => r.Code, StringComparer.Ordinal).Select(r => (StockLabel)LabelOf(r)).ToList());
    }

    // ---- hàng hoàn chờ xác nhận

    [ObservableProperty] private IReadOnlyList<ReturnRow> _returnRows = [];
    [ObservableProperty] private IReadOnlyList<HeldRow> _heldRows = [];
    [ObservableProperty] private string _lastReturnText = "";

    public string CleanChosenText
    {
        get
        {
            var n = ReturnRows.Where(r => r.IsChosen).Sum(r => r.Item.Qty);
            return n == 0 ? "Vào kệ các kiện đã tick" : $"Sạch đẹp, vào kệ {n} cái đã tick";
        }
    }

    private void RefreshChosen()
    {
        OnPropertyChanged(nameof(CleanChosenText));
        ReturnCleanChosenCommand.NotifyCanExecuteChanged();
    }

    /// <summary>Tick hết, trừ kiện đã đánh dấu bẩn / rách lúc nhận; bấm lần nữa thì bỏ tick.</summary>
    [RelayCommand]
    private void ChooseAllReturns()
    {
        var good = ReturnRows.Where(r => !r.Item.LooksDamaged).ToList();
        var on = good.Any(r => !r.IsChosen);
        foreach (var r in good) r.IsChosen = on;
    }

    private bool HasChosen => ReturnRows.Any(r => r.IsChosen);

    [RelayCommand(CanExecute = nameof(HasChosen))]
    private void ReturnCleanChosen()
    {
        var done = 0;
        var shelves = new SortedSet<string>(StringComparer.Ordinal);
        var ok = Try(() =>
        {
            foreach (var row in ReturnRows.Where(r => r.IsChosen).ToList())
            {
                if (_store.DecideReturn(row.Item, ReturnOutcome.Clean, _now()) is null) continue;
                done += row.Item.Qty;
                shelves.Add(_store.AddShelf(row.Item.VariantId));
            }
        });
        var failure = Error;
        Refresh();
        if (!ok) Error = failure;
        if (done > 0) LastReturnText = $"Đã cất {done} cái vào kệ {string.Join(", ", shelves)}";
    }

    [RelayCommand] private void ReturnClean(ReturnRow? row) => Decide(row, ReturnOutcome.Clean);
    [RelayCommand] private void ReturnDirty(ReturnRow? row) => Decide(row, ReturnOutcome.Dirty);

    [RelayCommand]
    private async Task ReturnClaimAsync(ReturnRow? row)
    {
        if (row is null) return;
        // chuyển khiếu nại trước; không chuyển được thì không ghi sổ, kiện vẫn ở hàng chờ
        if (_complain is not null && row.Item.Order.ComplaintStatus.Length == 0)
        {
            string? error;
            try { error = await _complain(row.Item.Order, "Hàng hoàn sai, thiếu hoặc lỗi"); }
            catch (Exception ex) when (ex is not OutOfMemoryException) { error = ex.Message; }
            if (error is not null) { Error = "Chưa chuyển khiếu nại được: " + error; return; }
        }
        Decide(row, ReturnOutcome.Claim);
    }

    private void Decide(ReturnRow? row, ReturnOutcome outcome)
    {
        if (row is null) return;
        var code = "";
        if (!Try(() =>
            {
                if (_store.DecideReturn(row.Item, outcome, _now()) is not null && outcome == ReturnOutcome.Clean) code = _store.AddShelf(row.Item.VariantId);
            })) return;
        Refresh();
        LastReturnText = outcome switch
        {
            ReturnOutcome.Clean => $"Cất {row.Item.Qty} cái {row.Name} vào kệ {code}",
            ReturnOutcome.Dirty => $"{row.Name}: để riêng chờ xử lý, chưa cộng vào kho",
            _ => $"{row.Name}: đã chuyển khiếu nại, giữ riêng",
        };
        _ = SyncCloudAsync();
    }

    [RelayCommand]
    private void RepairReturn(HeldRow? row)
    {
        if (row is null || !row.IsDirty) return;
        var code = "";
        if (!Try(() => { if (_store.Repair(row.Item.Key, _now()) is not null) code = _store.AddShelf(row.Item.VariantId); })) return;
        Refresh();
        LastReturnText = $"Cất {row.Item.Qty} cái {row.Name} vào kệ {code}";
    }
}
