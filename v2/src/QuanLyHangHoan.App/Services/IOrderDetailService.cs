using System.Windows;
using QuanLyHangHoan.App.ViewModels;
using QuanLyHangHoan.App.Views;
using QuanLyHangHoan.Core.Models;

namespace QuanLyHangHoan.App.Services;

public interface IOrderDetailService
{
    void ShowOrderDetail(Order order, DateTime? now = null);
}

public sealed class WindowsOrderDetailService : IOrderDetailService
{
    private readonly IPhotoProvider? _photoProvider;
    private readonly IPhotoViewerService? _photoViewerService;
    private readonly IOrderEditService? _orderEditService;
    private readonly IClipboardService? _clipboardService;
    private readonly Func<DateTime> _clock;
    private readonly Func<Core.Stats.ProductCatalog>? _productCatalog;
    private readonly Func<Task>? _onItemsSaved;

    public WindowsOrderDetailService(
        IPhotoProvider? photoProvider = null,
        IPhotoViewerService? photoViewerService = null,
        IOrderEditService? orderEditService = null,
        IClipboardService? clipboardService = null,
        Func<DateTime>? clock = null,
        Func<Core.Stats.ProductCatalog>? productCatalog = null,
        Func<Task>? onItemsSaved = null,
        Func<Order, IReadOnlyList<Order>>? siblings = null)
    {
        _photoProvider = photoProvider;
        _photoViewerService = photoViewerService;
        _orderEditService = orderEditService;
        _clipboardService = clipboardService ?? new WindowsClipboardService();
        _clock = clock ?? (() => DateTime.Now);
        _productCatalog = productCatalog;
        _onItemsSaved = onItemsSaved;
        _siblings = siblings;
    }

    public void ShowOrderDetail(Order order, DateTime? now = null)
    {
        ArgumentNullException.ThrowIfNull(order);

        var vm = new OrderDetailViewModel(
            order,
            now ?? _clock(),
            _photoProvider,
            _photoViewerService,
            _orderEditService,
            _clipboardService,
            SiblingsOf(order))
        {
            OpenParcel = o => ShowOrderDetail(o, now),
            EditItems = _productCatalog is null || _orderEditService is null ? null : () => EditItemsAsync(order, now),
        };

        var owner = Application.Current?.Windows
                        .OfType<Window>()
                        .FirstOrDefault(w => w.IsActive && w is not OrderDetailWindow)
                    ?? (Application.Current?.MainWindow is not OrderDetailWindow ? Application.Current?.MainWindow : null);

        // Chỉ MỘT cửa sổ chi tiết: bấm đơn khác thì đóng cửa sổ cũ rồi mở cửa sổ mới (không chồng nhiều bảng lên nhau).
        CloseCurrent();

        var window = new OrderDetailWindow
        {
            DataContext = vm,
            Owner = owner
        };
        window.Closed += (_, _) => { if (ReferenceEquals(_current, window)) _current = null; };
        _current = window;
        window.Show();
        _ = vm.LoadAsync();
    }

    private OrderDetailWindow? _current;

    /// <summary>Mở cửa sổ chọn sản phẩm; lưu xong thì mở lại chi tiết đơn với tên mới.</summary>
    private readonly Func<Order, IReadOnlyList<Order>>? _siblings;
    private IReadOnlyList<Order> SiblingsOf(Order order)
    {
        try { return _siblings?.Invoke(order) ?? []; }
        catch (InvalidOperationException) { return []; }   // danh sách đơn đang nạp lại
    }

    private async Task EditItemsAsync(Order order, DateTime? now)
    {
        if (_current is not { } detail) return;
        Core.Stats.ProductCatalog catalog;
        try { catalog = _productCatalog!(); } catch (InvalidOperationException) { catalog = Core.Stats.ProductCatalog.Empty; }   // danh sách đơn đang nạp lại
        var vm = new ItemEditViewModel(order, catalog, _orderEditService!);
        new ItemEditWindow(vm) { Owner = detail }.ShowDialog();
        if (!vm.AnySaved) return;
        ShowOrderDetail(order, now);
        if (_onItemsSaved is not null) await _onItemsSaved();
    }

    private void CloseCurrent()
    {
        var old = _current;
        _current = null;
        if (old is null) return;
        try { old.Close(); } catch (InvalidOperationException) { /* đang đóng sẵn */ }
    }
}
