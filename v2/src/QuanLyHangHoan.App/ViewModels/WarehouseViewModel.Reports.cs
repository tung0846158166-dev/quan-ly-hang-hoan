using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using QuanLyHangHoan.App.Services;
using QuanLyHangHoan.Core.Import;
using QuanLyHangHoan.Data;

namespace QuanLyHangHoan.App.ViewModels;

public sealed record PickRow(PickLine Line, string Name)
{
    public string Code => Line.Cell.Sku.Length == 0 ? "Chưa có mã" : Line.Cell.Sku;
    public int Need => Line.Need;
    public string Where => Line.Where.Length == 0 ? "Hết trong sổ" : Line.Where;
    public string Missing => Line.Missing > 0 ? $"Thiếu {Line.Missing}" : "";
}

/// <summary>Phiếu nhặt hàng và các tệp xuất.</summary>
public sealed partial class WarehouseViewModel
{
    private Func<string, string?> _pickCsvPath = name => new WindowsFileSaveService().PickSavePath("Lưu tệp", name, "CSV (*.csv)|*.csv");
    private List<PickRow> _pick = [];

    public bool IsPick => Tab == "pick";
    [ObservableProperty] private IReadOnlyList<PickRow> _pickRows = [];
    [ObservableProperty] private string _pickText = "";

    public void UseCsvPicker(Func<string, string?> picker) => _pickCsvPath = picker;

    private void RefreshPick(StockSnapshot snap)
    {
        _pick = StockReports.PickList(snap).Select(p => new PickRow(p, NameOf(p.Cell.Variant.Id))).ToList();
        var units = _pick.Sum(p => p.Need);
        PickText = units == 0 ? "Không có đơn nào đang chờ gửi." : string.Format(Vi, "{0:N0} cái của {1:N0} loại đang chờ gửi", units, _pick.Count);
        TabOf("pick").CountText = units > 0 ? units.ToString("N0", Vi) : "";
        FilterPick();
    }

    private void FilterPick()
    {
        var words = SearchText.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(LegacyText.Key).Where(w => w.Length > 0).ToList();
        PickRows = _pick.Where(r => { var text = LegacyText.Key($"{r.Code} {r.Name} {r.Where}"); return words.All(text.Contains); }).ToList();
    }

    private void Export(string name, byte[] bytes)
    {
        if (_pickCsvPath($"{name}-{_now():yyyyMMdd-HHmm}.csv") is not { } path) return;
        if (Try(() => File.WriteAllBytes(path, bytes))) _notify($"Đã lưu {Path.GetFileName(path)}.");
    }

    [RelayCommand] private void ExportPick() => Export("phieu-nhat-hang", StockReports.PickCsv(_pick.Select(p => p.Line).ToList()));
    [RelayCommand] private void ExportReorder()
    {
        if (!_cells.Values.Any(c => c.SuggestIn > 0)) { _notify("Chưa có loại nào cần nhập thêm."); return; }
        Export("de-xuat-nhap-xuong", StockReports.ReorderCsv(_cells.Values));
    }
    [RelayCommand] private void ExportStock() => Export("ton-kho", StockReports.StockCsv(_cells.Values));
}
