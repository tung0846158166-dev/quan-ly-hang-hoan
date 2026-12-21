using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace QuanLyHangHoan.App.ViewModels;

/// <summary>Một dòng của bảng kệ: dòng mã chính (bấm để mở / đóng) hoặc một kệ của mã phụ.</summary>
public sealed record ShelfLine(string Group, ShelfRow? Row, string Code, string Name, int Qty, int Bagged, string Status, string StatusKey)
{
    public bool IsHeader => Row is null;
    /// <summary>Chữ trên nút xóa cả mã chính (chỉ dòng mã chính).</summary>
    public string DeleteText { get; init; } = "";
}

/// <summary>Kệ gom theo mã chính như Salework.</summary>
public sealed partial class WarehouseViewModel
{
    private readonly HashSet<string> _openShelfGroups = new(StringComparer.Ordinal);
    private bool _buildingLines;
    private string? _armedGroup;   // mã chính đang chờ bấm lần hai để xóa

    [ObservableProperty] private IReadOnlyList<ShelfLine> _shelfLines = [];
    [ObservableProperty] private ShelfLine? _selectedShelfLine;

    partial void OnSelectedShelfLineChanged(ShelfLine? value)
    {
        if (!_buildingLines && value?.Row is { } row) SelectedShelf = row;
    }

    partial void OnSelectedShelfChanged(ShelfRow? oldValue, ShelfRow? newValue)
    {
        if (!_buildingLines && newValue is not null && newValue.Code != oldValue?.Code) RevealShelf(newValue);
    }

    private (string Key, string Title) GroupOf(ShelfRow r)
    {
        var c = _cells[r.Shelf.VariantId];
        return c.ModelSku.Length > 0 ? (c.ModelSku, c.ModelSku) : (c.Variant.ItemId, ModelName(c.Variant.Product, 28));
    }

    public void ToggleShelfGroup(string key)
    {
        _armedGroup = null;
        if (!_openShelfGroups.Remove(key)) _openShelfGroups.Add(key);
        BuildShelfLines();
    }

    /// <summary>Xóa mọi kệ của một mã chính (kể cả kệ đang bị ô tìm kiếm ẩn). Bấm hai lần; hàng trên kệ về "chưa xếp".</summary>
    [RelayCommand]
    private void DeleteShelfGroup(ShelfLine? line)
    {
        if (line is not { IsHeader: true }) return;
        if (_armedGroup != line.Group) { _armedGroup = line.Group; BuildShelfLines(); return; }
        _armedGroup = null;
        var shelves = _shelves.Where(r => GroupOf(r).Key == line.Group).ToList();
        if (shelves.Count == 0) return;
        var title = GroupOf(shelves[0]).Title;
        var moved = 0;
        var ok = Try(() => { foreach (var r in shelves) moved += _store.RemoveShelf(r.Shelf.VariantId, _now()); });
        Refresh();
        if (ok) _notify($"Đã xóa {shelves.Count} kệ của {title}" + (moved > 0 ? $", {moved} cái về chưa xếp." : "."));
    }

    /// <summary>Chọn kệ (quét, bấm) thì mã chính của nó tự mở.</summary>
    private void RevealShelf(ShelfRow? row)
    {
        if (row is not null && _cells.ContainsKey(row.Shelf.VariantId)) _openShelfGroups.Add(GroupOf(row).Key);
        BuildShelfLines();
    }

    private void BuildShelfLines()
    {
        var searching = SearchText.Trim().Length > 0;
        var lines = new List<ShelfLine>();
        foreach (var g in ShelfRows.GroupBy(GroupOf).OrderBy(g => g.Key.Title, StringComparer.CurrentCultureIgnoreCase))
        {
            var open = searching || _openShelfGroups.Contains(g.Key.Key);
            var need = g.Count(r => r.StatusKey == "out");
            var low = g.Count(r => r.StatusKey == "low");
            var all = _shelves.Where(r => GroupOf(r).Key == g.Key.Key).ToList();
            var armed = _armedGroup == g.Key.Key;
            var status = armed ? (all.Sum(r => r.Qty) is > 0 and var on ? $"{on} cái sẽ về chưa xếp" : "Kệ đang trống")
                : need > 0 ? $"{need} kệ cần lấy thêm" : low > 0 ? $"{low} kệ sắp hết" : "Đủ";
            lines.Add(new ShelfLine(g.Key.Key, null, open ? "▾" : "▸", $"{g.Key.Title}  ({g.Count()} kệ)", g.Sum(r => r.Qty), g.Sum(r => r.Bagged),
                status, armed || need > 0 ? "out" : low > 0 ? "low" : "ok") { DeleteText = armed ? $"Xóa {all.Count} kệ?" : "Xóa" });
            if (!open) continue;
            lines.AddRange(g.OrderBy(r => r.Code.Length).ThenBy(r => r.Code, StringComparer.Ordinal).Select(r =>
            {
                var c = _cells[r.Shelf.VariantId];
                return new ShelfLine(g.Key.Key, r, r.Code, (c.Sku.Length > 0 ? c.Sku + "  ·  " : "") + c.Variant.Label, r.Qty, r.Bagged, r.Status, r.StatusKey);
            }));
        }
        _buildingLines = true;
        ShelfLines = lines;
        SelectedShelfLine = lines.FirstOrDefault(l => l.Row is not null && l.Row.Code == SelectedShelf?.Code);
        _buildingLines = false;
    }
}
