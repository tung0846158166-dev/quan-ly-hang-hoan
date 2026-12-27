using System.Text.Json.Nodes;
using QuanLyHangHoan.App.Services;
using QuanLyHangHoan.App.ViewModels;
using QuanLyHangHoan.Core.Alerts;
using QuanLyHangHoan.Core.Models;
using QuanLyHangHoan.Data;

namespace QuanLyHangHoan.Tests;

/// <summary>27/12/2026: hạn khiếu nại 2 ngày, danh sách Cần khiếu nại, hàng có vấn đề, soạn nội dung khiếu nại. Dữ liệu GIẢ.</summary>
public sealed class ClaimAndProblemTests
{
    private static readonly DateTime Now = new(2026, 12, 27, 10, 0, 0);

    [Fact]
    public void Claim_window_is_two_days_and_words_are_plain()
    {
        Assert.Equal(new DateTime(2026, 12, 27, 9, 0, 0), ClaimWindow.DueAt(new DateTime(2026, 12, 25, 9, 0, 0)));
        Assert.Equal("Còn 9 giờ", ClaimWindow.LeftText(Now.AddHours(-39), Now));
        Assert.Equal("Còn 1 ngày 3 giờ", ClaimWindow.LeftText(Now.AddHours(-21), Now));
        Assert.Equal("Còn 40 phút", ClaimWindow.LeftText(Now.AddHours(-48).AddMinutes(40), Now));
        Assert.Equal("Hết hạn 3 ngày", ClaimWindow.LeftText(Now.AddDays(-5), Now));
    }

    [Fact]
    public void Draft_has_codes_and_skips_blank_lines()
    {
        Assert.Equal("Shop mở kiện hàng hoàn và thấy sai hàng: sản phẩm trong kiện không đúng với đơn.\n- Mã đơn hàng: DH1\n- Mã vận đơn: VD1\n- Sản phẩm trên đơn: Áo thử · Đen, M × 1\n- Sàn báo hàng về lúc: 26/12/2026 08:00\n- Shop nhận kiện lúc: 26/12/2026 15:00\n- Chi tiết: khách trả áo khác\nShop gửi kèm ảnh chụp kiện hàng. Nhờ sàn kiểm tra và bồi thường cho shop.",
            ComplaintDraft.Build("DH1", "VD1", "Áo thử · Đen, M × 1", "Sai hàng", "khách trả áo khác", "26/12/2026 08:00", "26/12/2026 15:00"));
        Assert.Equal("Sàn báo kiện hàng hoàn đã về shop nhưng shop chưa nhận được kiện này.\n- Mã đơn hàng: DH1\nNhờ sàn kiểm tra hành trình kiện hàng và bồi thường cho shop nếu kiện thất lạc.",
            ComplaintDraft.Build("DH1", "", "", "", "", "", "26/12/2026 15:00"));
    }

    private sealed class Edit : IOrderEditService
    {
        public readonly List<string> Log = new();
        public bool RefuseDefect;
        public Task<EditResult> SetDefectAsync(string id, string defect, CancellationToken ct = default)
        { if (RefuseDefect) return Task.FromResult(new EditResult(EditKind.Invalid, "không")); Log.Add($"{id}:lỗi={defect}"); return Task.FromResult(new EditResult(EditKind.Saved, "ok")); }
        public Task<EditResult> SetComplaintAsync(string id, string status, string reason, string? expectedOld = null, CancellationToken ct = default)
        { Log.Add($"{id}:kn={status}/{reason}"); return Task.FromResult(new EditResult(EditKind.Saved, "ok")); }
        public Task<EditResult> SetFieldAsync(string orderId, EditField field, string newValue, string? expectedOld = null, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<EditResult> DeleteAsync(string orderId, string from, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<EditResult> RestoreAsync(string orderId, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<EditResult> ArchiveAsync(string orderId, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<EditResult> UnarchiveAsync(string orderId, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<HistoryEntry>> GetHistoryAsync(string orderId, CancellationToken ct = default) => throw new NotSupportedException();
    }

    private sealed class Clip : IClipboardService { public string Text = ""; public void SetText(string text) => Text = text; }

    private static Order O(string id, double hoursAgo, string type = "Trả hàng/Hoàn tiền", string platform = "Shopee", string status = "Chưa trả", string complaint = "") => new()
    {
        Id = id, OrderId = "O-" + id, Track = "T-" + id, Platform = platform, OrderType = type, Status = status, ComplaintStatus = complaint,
        ReturnedAt = Now.AddHours(-hoursAgo).ToString("dd/MM/yyyy HH:mm"), Deadline = Now.AddHours(24 - hoursAgo).ToString("dd/MM/yyyy HH:mm"),
        Items = { new OrderItem { Product = "Áo thử", Color = "Đen", Size = "M", Qty = 1 } },
    };

    private static (ReturnOrdersViewModel Vm, Edit Edit, Clip Clip) Make(params Order[] orders)
    {
        var edit = new Edit(); var clip = new Clip();
        var vm = new ReturnOrdersViewModel(new FakeDataService(() => Now), ReturnTableScope.Returns, editService: edit, onDataChangedAsync: () => Task.CompletedTask, loadInitialData: false, clipboard: clip);
        vm.LoadOrders(orders, Now);
        return (vm, edit, clip);
    }

    [Fact]
    public void Need_claim_list_puts_the_most_urgent_first_and_expired_last()
    {
        var (vm, _, _) = Make(O("h90", 90), O("h5", 5), O("h40", 40), O("h60", 60), O("kn", 40, complaint: "Đang xử lý"),
            O("done", 40, status: "Hàng đã trả"), O("huy", 40, type: "Đơn hủy"), O("ngoai", 40, platform: "Ngoài sàn"));
        Assert.Equal((4, 1), (vm.NeedClaimCount, vm.ClaimSoonTotal));   // h40 còn 8 giờ = sắp hết hạn
        vm.Stage = ReturnOrdersViewModel.StageWaiting;
        vm.StatusFilter = ReturnOrdersViewModel.NeedClaimFilter;
        Assert.Equal(new[] { "h40", "h5", "h60", "h90" }, vm.FilteredOrders.Select(r => r.Source.Id));
        Assert.Equal("Còn 8 giờ", vm.FilteredOrders[0].ClaimText);
        Assert.True(vm.ShowLongWaitStrip);
        Assert.Contains("2 ngày", vm.LongWaitText);
    }

    [Fact]
    public void Order_detail_shows_the_two_day_deadline_instead_of_the_old_24_hours()
    {
        Assert.Equal(Now.AddHours(8).ToString("dd/MM/yyyy HH:mm"), new OrderDetailViewModel(O("a", 40), Now).Deadline);
        var noArrival = O("b", 40); noArrival.ReturnedAt = ""; noArrival.Deadline = "29/12/2026 23:59";
        Assert.Equal("29/12/2026 23:59", new OrderDetailViewModel(noArrival, Now).Deadline);
    }

    [Fact]
    public async Task Marking_a_problem_also_files_the_complaint_once()
    {
        var (vm, edit, _) = Make(O("a", 5, status: "Hàng đã trả"), O("b", 5, status: "Hàng đã trả", complaint: "Đang xử lý"), O("c", 5, platform: "Ngoài sàn", status: "Hàng đã trả"));
        foreach (var id in new[] { "a", "b", "c" }) await vm.MarkWrongRowAsync(vm.FindRow(id));
        Assert.Equal(new[] { "a:lỗi=Sai hàng", "a:kn=Đang xử lý/Sai hàng", "b:lỗi=Sai hàng", "c:lỗi=Sai hàng" }, edit.Log);
        edit.Log.Clear();
        await vm.MarkDirtyRowAsync(vm.FindRow("a"));   // bẩn / rách: như cũ, chỉ đánh dấu cho kế toán
        Assert.Equal(new[] { "a:lỗi=Bẩn" }, edit.Log);
        edit.Log.Clear(); edit.RefuseDefect = true;
        await vm.MarkEmptyRowAsync(vm.FindRow("a"));
        Assert.Empty(edit.Log);   // không đánh dấu được thì không khiếu nại
    }

    [Fact]
    public void Copy_complaint_text_uses_the_marked_problem()
    {
        var o = O("a", 5, status: "Hàng đã trả"); o.RecvDate = "27/12/2026 09:00:00";
        o.ExtraJson = new JsonObject { ["defect"] = "Túi rỗng", ["defectAt"] = "27/12/2026 09:01:00" }.ToJsonString();
        var (vm, _, clip) = Make(o);
        vm.CopyComplaintText(vm.FindRow("a"));
        Assert.Contains("túi rỗng", clip.Text);
        Assert.Contains("- Mã đơn hàng: O-a", clip.Text);
        Assert.Contains("- Sản phẩm trên đơn: Áo thử · Đen, M × 1", clip.Text);
    }

    [Fact]
    public void Problem_table_counts_every_kind()
    {
        var vm = new DefectsViewModel();
        Order P(string id, string kind) { var o = O(id, 5); o.ExtraJson = new JsonObject { ["defect"] = kind, ["defectAt"] = "26/12/2026 08:00:00" }.ToJsonString(); return o; }
        vm.LoadOrders(new[] { P("1", "Bẩn"), P("2", "Sai hàng"), P("3", "Sai hàng"), P("4", "Túi rỗng") }, Array.Empty<Order>(), Now);
        Assert.Contains("Sai hàng 2", vm.SummaryText); Assert.Contains("Túi rỗng 1", vm.SummaryText); Assert.Contains("Bẩn 1", vm.SummaryText);
        Assert.DoesNotContain("Rách", vm.SummaryText);
    }
}
