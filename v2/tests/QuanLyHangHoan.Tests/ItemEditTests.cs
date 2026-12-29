using System.IO;
using QuanLyHangHoan.App.Services;
using QuanLyHangHoan.App.ViewModels;
using QuanLyHangHoan.Core.Models;
using QuanLyHangHoan.Core.Stats;
using QuanLyHangHoan.Data;

namespace QuanLyHangHoan.Tests;

/// <summary>Chọn / sửa sản phẩm trong chi tiết đơn trên máy tính (chủ dự án 30/12/2026). Dữ liệu GIẢ.</summary>
public sealed class ItemEditTests
{
    private static OrderItem I(string p, string c = "", string s = "", int q = 1, int back = 0) => new() { Product = p, Color = c, Size = s, Qty = q, ReturnedQty = back, Sku = "CU" };
    private static readonly ProductCatalog Catalog = ProductCatalog.Build(new[]
    {
        new Order { Id = "k1", Items = { I("Áo Khoác Giả Mẫu Một", "Đen", "M"), I("Áo Khoác Giả Mẫu Một", "Nâu", "L") } },
        new Order { Id = "k2", Items = { I("Tất Vớ Giả Cổ Cao", "Xám") } },
    });

    private sealed class Edit(params EditResult[] replies) : FakeEditBase
    {
        public readonly List<(string Id, int Index, ItemText Was, ItemText Now)> Sent = new();
        public override Task<EditResult> SetItemTextAsync(string id, int index, ItemText was, ItemText now, CancellationToken ct = default)
        {
            Sent.Add((id, index, was, now));
            return Task.FromResult(Sent.Count <= replies.Length ? replies[Sent.Count - 1] : new EditResult(EditKind.Saved, "Đã lưu."));
        }
    }

    [Fact]
    public async Task Order_without_products_gets_one_by_typing_a_few_letters_and_picking()
    {
        var order = new Order { Id = "o1", OrderId = "NS-1" };
        var edit = new Edit();
        var vm = new ItemEditViewModel(order, Catalog, edit);
        var row = Assert.Single(vm.Rows);
        Assert.True(row.HasSuggestions);           // chưa gõ gì đã bày sản phẩm hay dùng
        row.Product = "tat vo";
        row.PickCommand.Execute(Assert.Single(row.Suggestions));
        Assert.False(row.HasSuggestions);
        Assert.Equal(("Tất Vớ Giả Cổ Cao", "Xám", ""), (row.Product, row.Color, row.Size));   // chỉ có một màu: điền sẵn
        Assert.True(await vm.SaveAsync());
        Assert.Equal(-1, Assert.Single(edit.Sent).Index);
        Assert.Equal("Tất Vớ Giả Cổ Cao", Assert.Single(order.Items).Product);
        Assert.True(vm.AnySaved);
    }

    [Fact]
    public async Task Placeholder_name_is_not_a_real_name_and_must_be_replaced()
    {
        var vm = new ItemEditViewModel(new Order { Id = "o2", Items = { I("Chưa rõ sản phẩm") } }, Catalog, new Edit());
        Assert.Equal("", vm.Rows[0].Product);
        Assert.False(await vm.SaveAsync());
        Assert.Contains("Chưa có gì", vm.Error);
        vm.Rows[0].Color = "Đen";
        Assert.False(await vm.SaveAsync());
        Assert.Contains("tên sản phẩm", vm.Error);
    }

    [Fact]
    public async Task Only_changed_lines_are_sent_and_a_saved_line_is_not_sent_again_after_a_failure()
    {
        var order = new Order { Id = "o3", Items = { I("Áo Khoác Giả Mẫu Một", "Đen", "M", 2, 1), I("Hàng lạ"), I("Giữ nguyên") } };
        var edit = new Edit(new EditResult(EditKind.Saved, ""), new EditResult(EditKind.Conflict, "Món này vừa được sửa ở máy khác."));
        var vm = new ItemEditViewModel(order, Catalog, edit);
        Assert.False(vm.Rows[0].HasSuggestions);   // tên chưa đổi thì không bày gợi ý
        vm.Rows[0].Color = "Nâu";
        vm.Rows[1].Product = "Hàng tự gõ";
        Assert.False(await vm.SaveAsync());
        Assert.Contains("máy khác", vm.Error);
        Assert.Equal(("Nâu", 2, 1, null), (order.Items[0].Color, order.Items[0].Qty, order.Items[0].ReturnedQty, order.Items[0].Sku));
        Assert.Equal("Hàng lạ", order.Items[1].Product);
        Assert.True(await vm.SaveAsync());
        Assert.Equal(new[] { 0, 1, 1 }, edit.Sent.Select(x => x.Index));
        Assert.Equal("Hàng lạ", edit.Sent[2].Was.Product);
    }

    [Fact]
    public void Cloud_message_carries_what_was_seen_so_another_device_is_never_overwritten()
    {
        var op = CloudOrderEditService.ItemTextOp("p1", 1, new("Tên cũ", "", "M"), new("  Tên   mới ", " Đen", ""));
        Assert.Equal("""{"type":"setItemInfo","id":"p1","product":"T","color":"D","size":"","index":1,"edit":true,"was":{"product":"C","color":"","size":"M"}}""",
            op.ToJsonString(new() { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }).Replace("Tên mới", "T").Replace("Đen", "D").Replace("Tên cũ", "C"));
        var first = CloudOrderEditService.ItemTextOp("p1", -1, new("", "", ""), new("Áo", "", ""));
        Assert.False(first.ContainsKey("edit"));
        Assert.False(first.ContainsKey("index"));
    }

    private sealed class NoPhotos : IPhotoProvider
    {
        public Task<IReadOnlyList<string>> GetMissingPhotoIdsAsync(CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<string>>([]);
        public Task<PhotoData?> GetPhotoAsync(string photoId, CancellationToken cancellationToken = default) => Task.FromResult<PhotoData?>(null);
    }

    [Fact]
    public async Task Detail_offers_the_editor_and_download_for_any_order()
    {
        var opened = 0;
        var root = Path.Combine(Path.GetTempPath(), "qlhh-ie-" + Guid.NewGuid().ToString("N"));
        var vm = new OrderDetailViewModel(new Order { Id = "o4" }, new DateTime(2026, 12, 30), new NoPhotos()) { EditItems = () => { opened++; return Task.CompletedTask; }, PackageRoot = root };
        Assert.True(vm.ShowItemsGroup);
        Assert.Equal("Chọn sản phẩm", vm.EditItemsText);
        await vm.EditItemsCommand.ExecuteAsync(null);
        Assert.Equal(1, opened);
        await vm.DownloadPhotosCommand.ExecuteAsync(null);
        Assert.Contains("chưa có ảnh", vm.DownloadText);
        Assert.False(Directory.Exists(root));
        Assert.False(new OrderDetailViewModel(new Order { Id = "o5" }, new DateTime(2026, 12, 30)).ShowItemsGroup);
    }
}

public class FakeEditBase : IOrderEditService
{
    public virtual Task<EditResult> SetItemTextAsync(string orderId, int index, ItemText was, ItemText now, CancellationToken cancellationToken = default) => Task.FromResult(new EditResult(EditKind.Saved, ""));
    private static Task<EditResult> No() => Task.FromResult(new EditResult(EditKind.Invalid, "không dùng"));
    public Task<EditResult> SetFieldAsync(string orderId, EditField field, string newValue, string? expectedOld = null, CancellationToken cancellationToken = default) => No();
    public Task<EditResult> DeleteAsync(string orderId, string origin, CancellationToken cancellationToken = default) => No();
    public Task<EditResult> RestoreAsync(string orderId, CancellationToken cancellationToken = default) => No();
    public Task<EditResult> ArchiveAsync(string orderId, CancellationToken cancellationToken = default) => No();
    public Task<EditResult> UnarchiveAsync(string orderId, CancellationToken cancellationToken = default) => No();
    public Task<IReadOnlyList<HistoryEntry>> GetHistoryAsync(string orderId, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<HistoryEntry>>([]);
}
