using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using QuanLyHangHoan.App.Services;
using QuanLyHangHoan.Core.Models;
using QuanLyHangHoan.Core.Stats;
using QuanLyHangHoan.Data;

namespace QuanLyHangHoan.App.ViewModels;

/// <summary>Một món đang sửa: chọn sản phẩm đã có hoặc gõ tên mới; màu / size gợi ý theo sản phẩm.</summary>
public sealed partial class ItemEditRow : ObservableObject
{
    private readonly ProductCatalog _catalog;
    private readonly string _shown;   // tên lúc mở: chưa đổi thì không bày gợi ý

    public ItemEditRow(ProductCatalog catalog, int index, int qty, ItemText was, string header)
    {
        _catalog = catalog;
        Index = index;
        Was = was;
        Header = $"{header} · {Math.Max(1, qty)} cái";
        _shown = ItemText.IsPlaceholder(was.Product) ? "" : was.Product;
        _color = was.Color;
        _size = was.Size;
        Product = _shown;
        Refresh();
    }

    /// <summary>Vị trí món trên đơn; -1 = đơn chưa có món nào.</summary>
    public int Index { get; }
    public string Header { get; }
    public ItemText Was { get; internal set; }

    [ObservableProperty] private string _product = "";
    [ObservableProperty] private string _color = "";
    [ObservableProperty] private string _size = "";
    [ObservableProperty] private IReadOnlyList<CatalogProduct> _suggestions = [];
    [ObservableProperty] private IReadOnlyList<string> _colorOptions = [];
    [ObservableProperty] private IReadOnlyList<string> _sizeOptions = [];

    public bool HasSuggestions => Suggestions.Count > 0;
    public ItemText Now => new ItemText(Product, Color, Size).Cleaned();
    public bool Changed => Now != Was.Cleaned() && !(Now.Product.Length == 0 && _shown.Length == 0 && Now.Color == Was.Cleaned().Color && Now.Size == Was.Cleaned().Size);

    partial void OnProductChanged(string value) => Refresh();
    partial void OnSuggestionsChanged(IReadOnlyList<CatalogProduct> value) => OnPropertyChanged(nameof(HasSuggestions));

    private void Refresh()
    {
        var text = (Product ?? "").Trim();
        var known = _catalog.Find(text);
        var (color, size) = (Color, Size);   // ô chọn của Windows tự xóa chữ khi đổi danh sách gợi ý: giữ lại chữ đã ghi
        ColorOptions = known?.Colors ?? [];
        SizeOptions = known?.Sizes ?? [];
        (Color, Size) = (color, size);
        Suggestions = text.Length > 0 && (text == _shown || text == known?.Name) ? [] : _catalog.Search(text, 8);
    }

    /// <summary>Chọn sản phẩm: chỉ có một màu / một size thì điền sẵn; màu, size đã ghi thì giữ nguyên.</summary>
    [RelayCommand]
    public void Pick(CatalogProduct? p)
    {
        if (p is null) return;
        Product = p.Name;
        if (string.IsNullOrWhiteSpace(Color) && p.Colors.Count == 1) Color = p.Colors[0];
        if (string.IsNullOrWhiteSpace(Size) && p.Sizes.Count == 1) Size = p.Sizes[0];
    }
}

/// <summary>Chọn / sửa sản phẩm của một đơn trong chi tiết đơn (chủ dự án 30/12/2026: máy tính cũng phải làm được như điện thoại).</summary>
public sealed partial class ItemEditViewModel : ObservableObject
{
    private readonly Order _order;
    private readonly IOrderEditService _edit;

    public ItemEditViewModel(Order order, ProductCatalog catalog, IOrderEditService edit)
    {
        _order = order;
        _edit = edit;
        var many = order.Items.Count > 1;
        Rows = order.Items.Count == 0
            ? [new ItemEditRow(catalog, -1, 1, new ItemText("", "", ""), "Sản phẩm")]
            : order.Items.Select((x, i) => new ItemEditRow(catalog, i, x.Qty, new ItemText(x.Product ?? "", x.Color ?? "", x.Size ?? ""), many ? $"Món {i + 1}" : "Sản phẩm")).ToList();
        Subtitle = "Đơn " + (order.OrderId.Length > 0 ? order.OrderId : order.Track);
    }

    public string Subtitle { get; }
    public IReadOnlyList<ItemEditRow> Rows { get; }
    [ObservableProperty] private string _error = "";
    [ObservableProperty] private bool _isBusy;
    public bool HasError => Error.Length > 0;
    partial void OnErrorChanged(string value) => OnPropertyChanged(nameof(HasError));

    /// <summary>true = đã lưu hết (đóng cửa sổ). Món đã lưu thì không gửi lại khi món sau bị lỗi.</summary>
    public async Task<bool> SaveAsync()
    {
        if (IsBusy) return false;
        Error = "";
        var changed = Rows.Where(r => r.Changed).ToList();
        if (changed.Count == 0) { Error = "Chưa có gì thay đổi."; return false; }
        if (changed.Any(r => r.Now.Product.Length == 0)) { Error = "Chọn hoặc gõ tên sản phẩm."; return false; }
        IsBusy = true;
        try
        {
            foreach (var row in changed)
            {
                var r = await _edit.SetItemTextAsync(_order.Id, row.Index, row.Was, row.Now);
                if (!r.Ok) { Error = r.Message; return false; }
                row.Was = row.Now;
                AnySaved = true;
                ApplyToOrder(row);
            }
            return true;
        }
        finally { IsBusy = false; }
    }

    /// <summary>Đã lưu ít nhất một món (kể cả khi món sau lỗi): cửa sổ chi tiết cần vẽ lại.</summary>
    public bool AnySaved { get; private set; }

    private void ApplyToOrder(ItemEditRow row)
    {
        var items = _order.Items.ToList();
        var i = row.Index;
        var old = i >= 0 && i < items.Count ? items[i] : null;
        var now = new OrderItem { Product = row.Now.Product, Color = row.Now.Color, Size = row.Now.Size, Qty = old?.Qty ?? 1, ReturnedQty = old?.ReturnedQty ?? 0, ImportPrices = old?.ImportPrices };
        if (old is null) items.Add(now); else items[i] = now;
        _order.Items = items;
    }
}
