using QuanLyHangHoan.App.Services;
using QuanLyHangHoan.App.ViewModels;
using QuanLyHangHoan.Core.Import;
using QuanLyHangHoan.Core.Models;
using QuanLyHangHoan.Core.Stats;
using QuanLyHangHoan.Data;

namespace QuanLyHangHoan.Tests;

/// <summary>Chủ dự án 27/12/2026: đơn Shopee Xử Lý không phải nhận; lọc nghi thất lạc / đơn hủy cũ; đủ lý do hoàn. Dữ liệu GIẢ.</summary>
public sealed class LongWaitAndShopeeFulfilledTests
{
    private static readonly DateTime Now = new(2026, 12, 27, 10, 0, 0);

    private static ImportedParcel Fbs(string carrier = "Nhanh - Shopee Xử Lý-SPX Express", string type = "Đơn hủy") => new()
    {
        Platform = "Shopee", OrderType = type, OrderId = "FAKEFBS1", Track = "SPXVN0FAKE1", ForwardTrack = "SPXVN0FAKE1", PlatformStatus = "Huỷ sau chuẩn bị",
        RawDetails = new Dictionary<string, string> { ["forwardCarrier"] = carrier },
    };

    [Fact]
    public void New_shopee_fulfilled_parcels_do_not_wait_for_receiving()
    {
        Assert.Equal(ReceiveStatus.NotNeeded, ParcelMerge.NewRow(Fbs(), Now, ShopeeMapper.ForNewRow).Status);
        Assert.Equal(ReceiveStatus.NotNeeded, ParcelMerge.NewRow(Fbs(type: "Trả hàng/Hoàn tiền"), Now, ShopeeMapper.ForNewRow).Status);
        Assert.Equal(ReceiveStatus.NotReturned, ParcelMerge.NewRow(Fbs("Nhanh-SPX Express"), Now, ShopeeMapper.ForNewRow).Status);
        Assert.False(ParcelMerge.IsShopeeFulfilled(null));
    }

    [Theory]
    [InlineData("Chưa trả", "Không cần nhận")]
    [InlineData("Chưa về", "Không cần nhận")]
    [InlineData("Hàng đã trả", "Hàng đã trả")]
    [InlineData("Bị mất", "Bị mất")]
    public void Reimport_that_reveals_shopee_fulfilled_closes_only_waiting_parcels(string before, string after)
    {
        var o = new Order { Id = "x", OrderId = "FAKEFBS1", Platform = "Shopee", OrderType = "Đơn hủy", Track = "SPXVN0FAKE1", TrackingCodes = ["SPXVN0FAKE1"], Status = before };
        ParcelMerge.ApplyMatch(o, Fbs(), force: false, ImportProductMode.Supplement, 2026);
        Assert.Equal(after, o.Status);
    }

    [Fact]
    public void Getting_a_tracking_code_does_not_reopen_a_shopee_fulfilled_order()
    {
        var o = new Order { Id = "x", OrderId = "FAKEFBS1", Platform = "Shopee", OrderType = "Đơn hủy", Status = ReceiveStatus.NotNeeded };
        ParcelMerge.FillTrackless(o, Fbs());
        Assert.Equal(ReceiveStatus.NotNeeded, o.Status);
        var normal = new Order { Id = "y", OrderId = "FAKE2", Platform = "Shopee", OrderType = "Đơn hủy", Status = ReceiveStatus.NotNeeded };
        ParcelMerge.FillTrackless(normal, Fbs("Nhanh-SPX Express"));
        Assert.Equal(ReceiveStatus.NotReturned, normal.Status);
    }

    private sealed class Edit : IOrderEditService
    {
        public readonly List<string> Changed = new();
        public Task<EditResult> SetFieldAsync(string orderId, EditField field, string newValue, string? expectedOld = null, CancellationToken ct = default)
        { Changed.Add($"{orderId}:{expectedOld}>{newValue}"); return Task.FromResult(new EditResult(EditKind.Saved, "ok")); }
        public Task<EditResult> DeleteAsync(string orderId, string from, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<EditResult> RestoreAsync(string orderId, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<EditResult> ArchiveAsync(string orderId, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<EditResult> UnarchiveAsync(string orderId, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<HistoryEntry>> GetHistoryAsync(string orderId, CancellationToken ct = default) => throw new NotSupportedException();
    }

    private sealed class Dialogs : IOrderActionDialogService
    {
        public bool Answer = true;
        public int AskedFor;
        public string? PromptStatus(string orderId, string tracking, string currentStatus) => null;
        public string? PromptMultilineText(string title, string subtitle, string label, string initialValue) => null;
        public (bool IsWatchlist, string Reason)? PromptWatchlist(string orderId, string tracking, bool isWatchlist, string currentReason) => null;
        public bool ConfirmDeleteSingle(string tracking, string orderId, string sourceTable) => Answer;
        public bool ConfirmBulkAction(string title, int count, string detail) { AskedFor = count; return Answer; }
        public void ShowHistory(string orderId, string tracking, IReadOnlyList<HistoryEntry> entries) { }
    }

    private static Order O(string id, string type, int daysAgo, string status = "Chưa trả")
    {
        var at = Now.AddDays(-daysAgo).ToString("dd/MM/yyyy HH:mm");
        return new Order
        {
            Id = id, OrderId = "O-" + id, Track = "T-" + id, Platform = "Shopee", OrderType = type, Status = status, ReturnDate = at,
            ReturnedAt = type == "Đơn hủy" ? "" : at, Items = { new OrderItem { Product = "Áo", Qty = 1 } },
        };
    }

    private static (ReturnOrdersViewModel Vm, Edit Edit, Dialogs Dlg) Make()
    {
        var edit = new Edit(); var dlg = new Dialogs();
        var vm = new ReturnOrdersViewModel(new FakeDataService(() => Now), ReturnTableScope.Returns, editService: edit, dialogService: dlg, onDataChangedAsync: () => Task.CompletedTask, loadInitialData: false);
        vm.LoadOrders(new[]
        {
            O("r3", "Trả hàng/Hoàn tiền", 3), O("r8", "Trả hàng/Hoàn tiền", 8), O("r9done", "Trả hàng/Hoàn tiền", 9, "Hàng đã trả"),
            O("c10", "Đơn hủy", 10), O("c17", "Đơn hủy", 17), O("c40", "Đơn hủy", 40), O("c40no", "Đơn hủy", 40, "Không cần nhận"),
        }, Now);
        return (vm, edit, dlg);
    }

    [Fact]
    public void Long_wait_filters_separate_lost_returns_from_old_cancels()
    {
        var (vm, _, _) = Make();
        Assert.Equal((1, 2), (vm.SuspectLostCount, vm.OldCancelCount));
        Assert.False(vm.ShowLongWaitStrip);
        vm.StatusFilter = ReturnOrdersViewModel.SuspectLostFilter;
        Assert.Equal(new[] { "r8" }, vm.FilteredOrders.Select(r => r.Source.Id));
        Assert.True(vm.ShowLongWaitStrip);
        Assert.False(vm.MarkAllOldCancelsNotNeededCommand.CanExecute(null));
        vm.StatusFilter = ReturnOrdersViewModel.OldCancelFilter;
        Assert.Equal(new[] { "c17", "c40" }, vm.FilteredOrders.Select(r => r.Source.Id).Order());
        Assert.True(vm.MarkAllOldCancelsNotNeededCommand.CanExecute(null));
    }

    // Chủ dự án duyệt 31/12/2026: TikTok đã hoàn tiền cho khách mà kho chưa nhận
    [Fact]
    public void Refunded_but_not_received_parcels_are_suspect_even_without_an_arrival_time()
    {
        static Order R(string id, string status, string refunded)
        {
            var json = QuanLyHangHoan.Data.Cloud.ParcelMapper.ExtraFrom(refunded.Length > 0 ? new System.Text.Json.Nodes.JsonObject { ["refundedAt"] = refunded } : new System.Text.Json.Nodes.JsonObject(), "");
            return new Order { Id = id, OrderId = "O-" + id, Track = "T-" + id, Platform = "TikTok", OrderType = "Trả hàng", Status = status, ExtraJson = json, Items = { new OrderItem { Product = "Áo", Qty = 1 } } };
        }
        var vm = new ReturnOrdersViewModel(new FakeDataService(() => Now), ReturnTableScope.Returns, editService: new Edit(), dialogService: new Dialogs(), onDataChangedAsync: () => Task.CompletedTask, loadInitialData: false);
        var paid = R("paid", "Chưa về", "10/12/2026 09:00");
        vm.LoadOrders(new[] { paid, R("wait", "Chưa về", ""), R("done", "Hàng đã trả", "10/12/2026 09:00"), R("no", "Không cần nhận", "10/12/2026 09:00") }, Now);
        Assert.Equal(1, vm.SuspectLostCount);
        vm.StatusFilter = ReturnOrdersViewModel.SuspectLostFilter;
        Assert.Equal(new[] { "paid" }, vm.FilteredOrders.Select(r => r.Source.Id));
        Assert.Contains("1 kiện đã hoàn tiền", vm.LongWaitText);
        Assert.Contains(new OrderDetailViewModel(paid, Now).InfoRows, r => r.Value == "10/12/2026 09:00");
        Assert.Equal("", new Order { ExtraJson = QuanLyHangHoan.Data.Cloud.ParcelMapper.ExtraFrom(new System.Text.Json.Nodes.JsonObject(), paid.ExtraJson) }.RefundedAt);
    }

    // Chủ dự án 01/01/2027: đơn hủy có người đóng gói phải ghi là hủy sau đóng gói
    [Fact]
    public void Cancelled_orders_with_a_packer_read_as_cancelled_after_packing()
    {
        Order C(string id, string platformStatus, string packer)
        {
            var o = O(id, "Đơn hủy", 1);
            o.PlatformStatus = platformStatus;
            if (packer.Length > 0) o.ExtraJson = "{\"packedBy\":\"" + packer + "\",\"packedAt\":\"26/12/2026 10:30\"}";
            return o;
        }
        var packed = C("packed", "Huỷ sau chuẩn bị · Đã huỷ", "goi1");
        Assert.Equal("Huỷ sau đóng gói · Đã huỷ", packed.PlatformStatusText);
        Assert.Equal("Huỷ sau chuẩn bị · Đã huỷ", packed.PlatformStatus);
        Assert.Equal("Huỷ sau chuẩn bị · Đã huỷ", C("x", "Huỷ sau chuẩn bị · Đã huỷ", "").PlatformStatusText);
        Assert.Equal("Đã hủy", C("y", "Đã hủy", "goi1").PlatformStatusText);

        var vm = new ReturnOrdersViewModel(new FakeDataService(() => Now), ReturnTableScope.ShopeeCancelled, editService: new Edit(), dialogService: new Dialogs(), onDataChangedAsync: () => Task.CompletedTask, loadInitialData: false);
        vm.LoadOrders(new[] { packed, C("label", "Huỷ sau chuẩn bị · Đã huỷ", "") }, Now);
        Assert.Contains("Huỷ sau đóng gói · Đã huỷ", vm.PlatformStatusOptions);
        var oldPacked = C("oldpacked", "Huỷ sau chuẩn bị · Đã huỷ", "goi1"); oldPacked.ReturnDate = Now.AddDays(-30).ToString("dd/MM/yyyy HH:mm");
        var donePacked = C("done", "Huỷ sau chuẩn bị · Đã huỷ", "goi1"); donePacked.Status = "Hàng đã trả";
        vm.LoadOrders(new[] { packed, oldPacked, donePacked, C("label", "Huỷ sau chuẩn bị · Đã huỷ", "") }, Now);
        Assert.Equal((2, 0), (vm.PackedCancelCount, vm.OldCancelCount));   // đơn đã đóng gói không nằm trong "Đơn hủy cũ" để bị bỏ hàng loạt
        vm.StatusFilter = ReturnOrdersViewModel.PackedCancelFilter;
        Assert.Equal(new[] { "oldpacked", "packed" }, vm.FilteredOrders.Select(r => r.Source.Id).Order());
        vm.StatusFilter = "all";
        vm.LoadOrders(new[] { packed, C("label", "Huỷ sau chuẩn bị · Đã huỷ", "") }, Now);
        vm.PlatformStatusFilter = "Huỷ sau đóng gói · Đã huỷ";
        Assert.Equal(new[] { "packed" }, vm.FilteredOrders.Select(r => r.Source.Id));
        Assert.Contains(new OrderDetailViewModel(packed, Now).InfoRows, r => r.Value == "Huỷ sau đóng gói · Đã huỷ");
    }

    [Fact]
    public async Task Tidying_old_cancels_asks_first_and_touches_only_the_listed_orders()
    {
        var (vm, edit, dlg) = Make();
        vm.StatusFilter = ReturnOrdersViewModel.OldCancelFilter;
        dlg.Answer = false;
        await vm.MarkAllOldCancelsNotNeededAsync();
        Assert.Equal(2, dlg.AskedFor);
        Assert.Empty(edit.Changed);
        dlg.Answer = true;
        await vm.MarkAllOldCancelsNotNeededAsync();
        Assert.Equal(new[] { "c17:Chưa trả>Không cần nhận", "c40:Chưa trả>Không cần nhận" }, edit.Changed.Order());
        // ngoài danh sách này thì lệnh "tất cả" không làm gì
        vm.StatusFilter = "all"; edit.Changed.Clear();
        await vm.MarkAllOldCancelsNotNeededAsync();
        Assert.Empty(edit.Changed);
    }

    [Fact]
    public async Task Bulk_not_needed_skips_orders_already_received()
    {
        var (vm, edit, _) = Make();
        vm.UpdateSelectedRows(vm.FilteredOrders.Where(r => r.Source.Id is "r8" or "r9done"));
        await vm.BulkNotNeededAsync();
        Assert.Equal(new[] { "r8:Chưa trả>Không cần nhận" }, edit.Changed);
    }

    [Fact]
    public void Product_statistics_list_every_reason_once_per_parcel()
    {
        static Order P(string id, string note, int lines = 1)
        {
            var o = new Order { Id = id, OrderId = id, Platform = "Shopee", Note = note, Status = "Hàng đã trả" };
            for (var i = 0; i < lines; i++) o.Items.Add(new OrderItem { Product = "Áo Polo", Color = "Đen", Size = i == 0 ? "M" : "L", Qty = 1 });
            return o;
        }
        var p = Assert.Single(ProductStatistics.Compute(new[] { P("1", "Đổi ý"), P("2", "đổi ý"), P("3", "Khác mô tả", 2), P("4", "") }).Products);
        Assert.Equal(new[] { ("Đổi ý", 2), ("Khác mô tả", 1) }, p.Reasons.Select(r => (r.Reason, r.Parcels)));
        Assert.Equal("Đổi ý", p.TopReason);
    }
}
