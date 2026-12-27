using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using QuanLyHangHoan.App.Services;
using QuanLyHangHoan.Core.Models;
using QuanLyHangHoan.Data;

namespace QuanLyHangHoan.App.ViewModels;

/// <summary>Một đơn đã đánh dấu bẩn / rách.</summary>
public sealed class DefectRowViewModel
{
    public DefectRowViewModel(Order o, DateTime? at)
    {
        Source = o; At = at;
        Items = string.Join("; ", o.Items.Where(i => !o.Items.Any(x => x.ReturnedQty > 0) || i.ReturnedQty > 0)
            .Select(i => $"{i.Product}{(i.Color.Length + i.Size.Length > 0 ? $" · {string.Join(", ", new[] { i.Color, i.Size }.Where(s => s.Length > 0))}" : "")} × {(i.ReturnedQty > 0 ? i.ReturnedQty : Math.Max(1, i.Qty))}"));
        SearchBlob = Norm(string.Join(" ", o.OrderId, o.Track, o.ReturnTrack, o.Platform, o.Defect, Items));
    }

    public Order Source { get; }
    public DateTime? At { get; }
    public string Defect => Source.Defect;
    public bool IsTorn => Source.Defect != ProblemKinds.Dirty;   // tô đỏ: mọi loại trừ Bẩn
    public string MarkedAt => At?.ToString("dd/MM/yyyy HH:mm", CultureInfo.InvariantCulture) ?? Source.DefectAt;
    public string OrderId => Source.OrderId;
    public string Tracking => !string.IsNullOrWhiteSpace(Source.ReturnTrack) ? Source.ReturnTrack : Source.Track;
    public string Platform => Source.Platform;
    public string Items { get; }
    public string SearchBlob { get; }

    internal static string Norm(string s) => AlertThresholds.NormalizeForSearch(s);
}

/// <summary>
/// HÀNG BẨN / RÁCH (chủ dự án 08/12/2026): đơn có hàng hoàn về bị bẩn hoặc rách (đánh dấu cả đơn ở menu chuột phải của bảng đơn).
/// Lọc theo ngày đánh dấu, xuất Excel GỘP THEO MẪU (tên + màu + size + loại lỗi) để kế toán trừ kho.
/// </summary>
public sealed partial class DefectsViewModel : ObservableObject
{
    private readonly IOrderEditService? _editService;
    private readonly IFileSaveService? _fileSave;
    private readonly Func<Task>? _onDataChangedAsync;
    private readonly Action<string, bool>? _onNotify;
    private readonly Action<Order>? _onOpenDetail;
    private IReadOnlyList<Order> _orders = Array.Empty<Order>();
    private DateTime _now = DateTime.Now;

    public DefectsViewModel(IOrderEditService? editService = null, IFileSaveService? fileSave = null, Func<Task>? onDataChangedAsync = null,
        Action<string, bool>? onNotify = null, Action<Order>? onOpenDetail = null)
    {
        _editService = editService; _fileSave = fileSave; _onDataChangedAsync = onDataChangedAsync; _onNotify = onNotify; _onOpenDetail = onOpenDetail;
    }

    [ObservableProperty] private string _searchText = "";
    [ObservableProperty] private string _rangeKey = "month";   // month | lastmonth | 30d | all
    [ObservableProperty] private IReadOnlyList<DefectRowViewModel> _rows = Array.Empty<DefectRowViewModel>();
    [ObservableProperty] private DefectRowViewModel? _selectedRow;
    [ObservableProperty] private string _summaryText = "";

    public int TotalCount { get; private set; }
    public bool IsThisMonth => RangeKey == "month";
    public bool IsLastMonth => RangeKey == "lastmonth";
    public bool Is30Days => RangeKey == "30d";
    public bool IsAll => RangeKey == "all";
    public bool IsEmpty => Rows.Count == 0;
    public event Action? CountsUpdated;

    partial void OnSearchTextChanged(string value) => Recompute();
    partial void OnRowsChanged(IReadOnlyList<DefectRowViewModel> value) => OnPropertyChanged(nameof(IsEmpty));
    partial void OnRangeKeyChanged(string value)
    {
        OnPropertyChanged(nameof(IsThisMonth)); OnPropertyChanged(nameof(IsLastMonth)); OnPropertyChanged(nameof(Is30Days)); OnPropertyChanged(nameof(IsAll));
        Recompute();
    }

    [RelayCommand] private void SetRange(string? key) => RangeKey = key is "month" or "lastmonth" or "30d" or "all" ? key : "month";
    [RelayCommand] private void ClearSearch() => SearchText = "";

    [RelayCommand]
    private void OpenDetail(DefectRowViewModel? row)
    {
        var r = row ?? SelectedRow;
        if (r is not null) _onOpenDetail?.Invoke(r.Source);
    }

    /// <summary>Đơn bảng chính + kho lưu trữ (không gồm đơn đã xóa).</summary>
    public void LoadOrders(IReadOnlyList<Order> active, IReadOnlyList<Order> archived, DateTime now)
    {
        _orders = active.Concat(archived).Where(o => o.Defect.Length > 0).ToList();
        _now = now;
        TotalCount = _orders.Count;
        Recompute();
        CountsUpdated?.Invoke();
    }

    /// <summary>Khoảng ngày (theo ngày đánh dấu): [From, To).</summary>
    public (DateTime? From, DateTime? To) Range => RangeKey switch
    {
        "lastmonth" => (new DateTime(_now.Year, _now.Month, 1).AddMonths(-1), new DateTime(_now.Year, _now.Month, 1)),
        "30d" => (_now.Date.AddDays(-29), null),
        "all" => (null, null),
        _ => (new DateTime(_now.Year, _now.Month, 1), null),
    };

    public string RangeLabel => RangeKey switch
    {
        "lastmonth" => $"tháng {_now.AddMonths(-1):MM/yyyy}",
        "30d" => "30 ngày qua",
        "all" => "tất cả",
        _ => $"tháng {_now:MM/yyyy}",
    };

    private static DateTime? ParseAt(string s) =>
        DateTime.TryParseExact(s, new[] { "dd/MM/yyyy HH:mm:ss", "dd/MM/yyyy HH:mm", "dd/MM/yyyy" }, CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d : null;

    private void Recompute()
    {
        var (from, to) = Range;
        var kw = DefectRowViewModel.Norm(SearchText.Trim());
        var rows = _orders.Select(o => new DefectRowViewModel(o, ParseAt(o.DefectAt)))
            .Where(r => (from is null || (r.At is { } a && a >= from)) && (to is null || (r.At is { } b && b < to)))
            .Where(r => kw.Length == 0 || r.SearchBlob.Contains(kw, StringComparison.Ordinal))
            .OrderByDescending(r => r.At ?? DateTime.MinValue).ToList();
        Rows = rows;
        SummaryText = rows.Count == 0
            ? $"Chưa có đơn có vấn đề nào ({RangeLabel}). Đánh dấu ở bảng đơn: chuột phải > Hàng có vấn đề, hoặc trên iPhone sau khi quét."
            : $"{rows.Count:N0} đơn ({RangeLabel}) • {string.Join(" • ", rows.GroupBy(r => r.Defect).OrderByDescending(g => g.Count()).Select(g => $"{g.Key} {g.Count():N0}"))} • Tổng đã đánh dấu {TotalCount:N0}";
    }

    /// <summary>Xuất Excel gộp theo mẫu (tên + màu + size + loại lỗi) của các đơn ĐANG HIỆN cho kế toán trừ kho.</summary>
    [RelayCommand]
    public async Task ExportAsync()
    {
        if (Rows.Count == 0) { _onNotify?.Invoke("Không có đơn nào để xuất.", true); return; }
        if (_fileSave is null) return;
        var name = $"hang-co-van-de-{RangeLabel.Replace("tháng ", "").Replace("/", "-").Replace(" ", "-")}.xlsx";
        var path = _fileSave.PickSavePath("Xuất hàng có vấn đề cho kế toán", name, "Excel (*.xlsx)|*.xlsx");
        if (path is null) return;
        var bytes = OrderExporter.RowsToXlsx(OrderExporter.DefectSummaryRows(Rows.Select(r => r.Source)), "Có vấn đề");
        await _fileSave.WriteBytesAsync(path, bytes);
        _onNotify?.Invoke($"Đã xuất {Rows.Count:N0} đơn có vấn đề ({RangeLabel}) ra {System.IO.Path.GetFileName(path)}.", false);
    }

    [RelayCommand]
    private Task MarkDirtyAsync(DefectRowViewModel? row) => SetAsync(row, "Bẩn");
    [RelayCommand]
    private Task MarkTornAsync(DefectRowViewModel? row) => SetAsync(row, "Rách");
    [RelayCommand]
    private Task UnmarkAsync(DefectRowViewModel? row) => SetAsync(row, "");

    private async Task SetAsync(DefectRowViewModel? row, string value)
    {
        var r = row ?? SelectedRow;
        if (r is null || _editService is null || r.Defect == value) return;
        var res = await _editService.SetDefectAsync(r.Source.Id, value);
        await OrderEditHelper.HandleResultAsync(res, _onDataChangedAsync, _onNotify);
    }
}
