using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using QuanLyHangHoan.Data;

namespace QuanLyHangHoan.App.ViewModels;

/// <summary>Phân loại Shopee chưa nhận ra mã phụ: người dùng gắn tay một lần, app nhớ.</summary>
public sealed partial class WarehouseViewModel
{
    public bool IsUnknownTab => Tab == "unknown";
    [ObservableProperty] private IReadOnlyList<UnknownVariant> _unknownRows = [];
    [ObservableProperty] private UnknownVariant? _selectedUnknown;
    [ObservableProperty] private IReadOnlyList<string> _subCodes = [];
    [ObservableProperty] private string _chosenSub = "";

    [ObservableProperty] private Core.Stock.UnmatchedReturn? _selectedUnmatched;
    [ObservableProperty] private IReadOnlyList<string> _returnChoices = [];
    [ObservableProperty] private IReadOnlyList<string> _unknownChoices = [];

    partial void OnSelectedUnmatchedChanged(Core.Stock.UnmatchedReturn? value) => ReturnChoices = Choices(value?.ItemText);
    partial void OnSelectedUnknownChanged(UnknownVariant? value) => UnknownChoices = Choices(value is null ? null : value.Product + " " + value.Label);

    /// <summary>Chỉ đưa ra mã của mẫu có tên trong dòng đang chọn; không đoán được mẫu thì đưa hết.</summary>
    private IReadOnlyList<string> Choices(string? text)
    {
        var words = " " + string.Join(' ', (text ?? "").Split([' ', '/', ',', '-', '_', '(', ')', '|'], StringSplitOptions.RemoveEmptyEntries).Select(Core.Import.LegacyText.Key)) + " ";
        var mine = _snapshot?.Cells.Where(c => c.Sku.Length > 0 && words.Contains(" " + Core.Import.LegacyText.Key(c.ModelSku) + " ", StringComparison.Ordinal))
            .Select(c => c.Sku).Order(StringComparer.OrdinalIgnoreCase).ToList() ?? [];
        return mine.Count > 0 ? mine : SubCodes;
    }
    [ObservableProperty] private string _returnSub = "";

    [RelayCommand]
    private void AssignReturnSub()
    {
        if (SelectedUnmatched is not { ItemKey.Length: > 0 } item) { Error = "Bấm chọn một đơn trong danh sách vàng trước."; return; }
        var sub = SubCodes.FirstOrDefault(s => s.Equals(ReturnSub.Trim(), StringComparison.OrdinalIgnoreCase));
        if (sub is null) { Error = "Chọn hoặc gõ đúng một mã phụ."; return; }
        Error = "";
        if (!Try(() => _store.SetItemAlias(item.ItemKey, sub))) return;
        ReturnSub = "";
        Refresh();
        _notify($"Đã gắn {sub}, đơn chuyển lên danh sách chờ xác nhận.");
    }

    private void RefreshUnknown(StockSnapshot snap)
    {
        if (!SubCodes.SequenceEqual(snap.SubCodes)) SubCodes = snap.SubCodes;
        var keep = SelectedUnknown?.VariantId;
        UnknownRows = snap.Unknown;
        SelectedUnknown = UnknownRows.FirstOrDefault(r => r.VariantId == keep);
        UnknownChoices = Choices(SelectedUnknown is { } u ? u.Product + " " + u.Label : null);
        ReturnChoices = Choices(SelectedUnmatched?.ItemText);
        TabOf("unknown").CountText = UnknownRows.Count > 0 ? UnknownRows.Count.ToString("N0", Vi) : "";
        var waiting = UnknownRows.Sum(r => r.ToPick);
        if (waiting > 0) PickText += string.Format(Vi, ". Còn {0:N0} cái chưa nhận ra mã, xem tab Chưa nhận ra mã", waiting);
    }

    [RelayCommand]
    private void AssignSub()
    {
        if (SelectedUnknown is not { } row) { Error = "Chọn một dòng trước."; return; }
        var sub = SubCodes.FirstOrDefault(s => s.Equals(ChosenSub.Trim(), StringComparison.OrdinalIgnoreCase));
        if (sub is null) { Error = "Chọn hoặc gõ đúng một mã phụ."; return; }
        Error = "";
        if (!Try(() => _store.SetVariantSku(row.VariantId, sub))) return;
        ChosenSub = "";
        Refresh();
        _notify($"Đã gắn {sub}.");
    }
}
