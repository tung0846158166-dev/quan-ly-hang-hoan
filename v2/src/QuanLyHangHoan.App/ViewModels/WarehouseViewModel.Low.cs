using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using QuanLyHangHoan.Core.Import;
using QuanLyHangHoan.Core.Stock;
using QuanLyHangHoan.Data;

namespace QuanLyHangHoan.App.ViewModels;

public sealed record LowRow(string Code, string Name, int Available, int Sold30, int DaysLeft, int Suggest)
{
    public string DaysText => Available <= 0 ? "Hết hàng" : DaysLeft == 0 ? "Chưa đủ 1 ngày" : $"{DaysLeft} ngày";
}

/// <summary>Cảnh báo loại không đủ bán 7 ngày.</summary>
public sealed partial class WarehouseViewModel
{
    private Action<string, string>? _lowAlert;

    [ObservableProperty] private IReadOnlyList<LowRow> _lowRows = [];
    private List<LowRow> _low = [];
    public bool IsLowTab => Tab == "low";

    private static string StockKey(StockCell c) => c.Sku.Length > 0 ? c.Sku : c.Variant.Id;

    public void UseLowAlert(Action<string, string> alert)
    {
        _lowAlert = alert;
        Try(() => CheckLow(_store.Load(_orders, _now())));
    }

    private void CheckLow(StockSnapshot snap)
    {
        if (_lowAlert is null || snap.Baseline is null || !ShowAll) return;
        var low = snap.Cells.Where(c => c.IsOut || c.IsLow).OrderBy(c => c.DaysLeft ?? 0).ThenByDescending(c => c.Sold30).ToList();
        var fresh = _store.NewLowStock(low.Select(StockKey).ToList()).ToHashSet(StringComparer.Ordinal);
        if (fresh.Count == 0) return;
        var first = low.Where(c => fresh.Contains(StockKey(c))).Take(4).Select(c =>
            $"{(c.ModelSku.Length > 0 ? c.ModelSku : ModelName(c.Variant.Product, 22))} {c.Variant.Label} (còn {Math.Max(0, c.Available)})");
        _lowAlert(string.Format(Vi, "Kho: {0:N0} loại mới không đủ bán 7 ngày", fresh.Count),
            string.Join("; ", first) + (fresh.Count > 4 ? "…" : "") + ". Xem ở Kho hàng, mục Sắp hết.");
    }

    private void RefreshLow(StockSnapshot snap)
    {
        _low = snap.Cells.Where(c => c.IsOut || c.IsLow).OrderBy(c => c.DaysLeft ?? 0).ThenByDescending(c => c.Sold30)
            .Select(c => new LowRow(c.Sku.Length > 0 ? c.Sku : "Chưa có mã", NameOf(c.Variant.Id), Math.Max(0, c.Available), c.Sold30, c.DaysLeft ?? 0, c.SuggestIn)).ToList();
        TabOf("low").CountText = _low.Count > 0 ? _low.Count.ToString("N0", Vi) : "";
        TabOf("low").IsUrgent = _low.Count > 0;
        FilterLow();
        CheckLow(snap);
    }

    private void FilterLow()
    {
        var words = SearchText.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(LegacyText.Key).Where(w => w.Length > 0).ToList();
        LowRows = _low.Where(r => { var t = LegacyText.Key($"{r.Code} {r.Name}"); return words.All(t.Contains); }).ToList();
    }
}
