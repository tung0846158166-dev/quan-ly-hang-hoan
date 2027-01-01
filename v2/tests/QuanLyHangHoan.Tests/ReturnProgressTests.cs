using System.Text.Json.Nodes;
using QuanLyHangHoan.App.Services;
using QuanLyHangHoan.App.ViewModels;
using QuanLyHangHoan.Core.Alerts;
using QuanLyHangHoan.Core.Models;
using QuanLyHangHoan.Data;
using QuanLyHangHoan.Data.Cloud;

namespace QuanLyHangHoan.Tests;

/// <summary>01/01/2027: đường đi + hạn khiếu nại của kiện TikTok khách trả. Dữ liệu GIẢ, cùng ca với iPhone.</summary>
public sealed class ReturnProgressTests
{
    private static readonly DateTime Now = new(2027, 1, 1, 10, 0, 0);
    private static readonly string[] Late = { "rtAccepted", "17/12/2026 09:00", "rtShipped", "18/12/2026 09:00", "claimFrom", "01/01/2027 09:00", "claimTo", "08/01/2027 09:00", "claimWhy", "late" };
    private static readonly string[] Delivered = { "rtAccepted", "20/12/2026 08:00", "rtShipped", "22/12/2026 08:00", "claimFrom", "27/12/2026 18:00", "claimTo", "01/01/2027 18:00", "claimWhy", "delivered" };
    private static readonly string[] Coming = { "rtAccepted", "28/12/2026 08:00", "rtShipped", "29/12/2026 08:00", "rtRefunded", "29/12/2026 08:00", "claimFrom", "03/01/2027 08:00", "claimTo", "10/01/2027 08:00", "claimWhy", "late" };

    private static Order O(string id, string[] extra, string status = "Chưa trả", string complaint = "", string returnedAt = "", string recv = "")
    {
        var x = new JsonObject();
        for (var i = 0; i < extra.Length; i += 2) x[extra[i]] = extra[i + 1];
        return new Order { Id = id, OrderId = "DON" + id, Track = "VD" + id, Platform = "TikTok", OrderType = "Trả hàng/Hoàn tiền", Status = status, ComplaintStatus = complaint,
            ReturnedAt = returnedAt, RecvDate = recv, ExtraJson = x.ToJsonString(), Items = { new OrderItem { Product = "Áo thử", Color = "Đen", Size = "M", Qty = 1 } } };
    }

    private static string Say(Order o, DateTime? now = null)
    {
        var vm = new OrderDetailViewModel(o, now ?? Now);
        return vm.ProgressText;
    }

    [Fact]
    public void Words_for_each_step()
    {
        Assert.Equal("Sàn chấp nhận trả hàng 30/12, khách chưa gửi (ngày 2/10).", Say(O("1", new[] { "rtAccepted", "30/12/2026 20:00" })));
        Assert.Equal("Sàn chấp nhận trả hàng 20/12, khách chưa gửi sau 12 ngày. Quá 10 ngày thì sàn đóng yêu cầu, khách không được hoàn tiền.", Say(O("2", new[] { "rtAccepted", "20/12/2026 08:00" })));
        Assert.Equal("Khách gửi 29/12, đang về (ngày 4). Tới 03/01 chưa về thì khiếu nại được.", Say(O("3", Coming)));
        Assert.Equal("Khách gửi 23/12, 9 ngày chưa về, lâu hơn bình thường. Từ 06/01 thì khiếu nại được.",
            Say(O("4", new[] { "rtShipped", "23/12/2026 08:00", "claimFrom", "06/01/2027 08:00", "claimTo", "13/01/2027 08:00", "claimWhy", "late" })));
        Assert.Equal("Khách gửi 18/12, quá 14 ngày chưa giao tới shop. Khiếu nại \"không nhận được hàng trả\" trước 09:00 08/01 (còn 6 ngày 23 giờ).", Say(O("5", Late)));
        Assert.Equal("Sàn báo đã giao 27/12 mà kho chưa quét nhận. Tìm trong kho trước, không thấy thì khiếu nại \"không nhận được hàng trả\" trước 18:00 01/01 (còn 8 giờ).", Say(O("6", Delivered)));
        Assert.Equal("Sàn báo đã giao 27/12 mà kho chưa quét nhận. Đã hết hạn khiếu nại từ 01/01.", Say(O("7", Delivered), Now.AddDays(1)));
        Assert.Equal("Hàng đã về: mở kiện kiểm tra, còn 1 ngày 1 giờ để từ chối.", Say(O("8", Delivered, status: "Hàng đã trả", recv: "31/12/2026 11:00:00")));
        Assert.Equal("Hàng đã về: mở kiện kiểm tra, còn 6 ngày 1 giờ để khiếu nại.", Say(O("9", Coming, status: "Hàng đã trả", recv: "31/12/2026 11:00:00")));
        Assert.Equal("", Say(O("10", Array.Empty<string>())));
    }

    [Fact]
    public void Detail_shows_the_platform_deadline_and_a_true_claim_text()
    {
        var late = new OrderDetailViewModel(O("a", Late), Now);
        Assert.True(late.ProgressUrgent);
        Assert.Equal("08/01/2027 09:00", late.Deadline);
        Assert.Equal("Hạn khiếu nại: Còn 6 ngày 23 giờ", late.ClaimLeftText);
        Assert.Contains("khách đã gửi trả hàng lúc 18/12/2026 09:00 nhưng tới nay shop chưa nhận được kiện này", late.ClaimText);
        Assert.Contains("TikTok báo kiện hoàn đã về shop lúc 27/12/2026 18:00 nhưng shop chưa nhận được", new OrderDetailViewModel(O("b", Delivered), Now).ClaimText);
        Assert.False(new OrderDetailViewModel(O("c", Coming), Now).HasClaimText);
    }

    [Fact]
    public void Claim_list_uses_the_tiktok_window_not_the_arrival_time()
    {
        var vm = new ReturnOrdersViewModel(new FakeDataService(() => Now), ReturnTableScope.Returns, loadInitialData: false);
        vm.LoadOrders(new[] { O("late", Late), O("giao", Delivered, returnedAt: "27/12/2026 18:00"), O("dang-ve", Coming, returnedAt: "31/12/2026 08:00"),
            O("kn", Late, complaint: "Đang xử lý"), O("da-nhan", Late, status: "Hàng đã trả", recv: "31/12/2026 11:00:00") }, Now);
        Assert.Equal((2, 2), (vm.NeedClaimCount, vm.ClaimTikTokTotal));
        vm.StatusFilter = ReturnOrdersViewModel.NeedClaimFilter;   // không chọn chặng: kiện chưa có giờ về vẫn phải có mặt
        Assert.Equal(new[] { "giao", "late" }, vm.FilteredOrders.Select(r => r.Source.Id));
        Assert.Equal("Còn 8 giờ", vm.FilteredOrders[0].ClaimText);
    }

    [Theory]
    [InlineData(ReturnOrdersViewModel.StageWaiting)]
    public void Claim_list_opened_from_home_contains_parcels_without_arrival(string stage)
    {
        var vm = new ReturnOrdersViewModel(new FakeDataService(() => Now), ReturnTableScope.Returns, loadInitialData: false);
        vm.LoadOrders(new[] { O("late", Late), O("giao", Delivered) }, Now);
        vm.Stage = stage;
        vm.StatusFilter = ReturnOrdersViewModel.NeedClaimFilter;
        Assert.Equal(new[] { "giao", "late" }, vm.FilteredOrders.Select(r => r.Source.Id));
    }

    private sealed class Keys : IAlertNotifyStateStore
    {
        private readonly HashSet<string> _keys = new();
        public int Count => _keys.Count;
        public bool HasNotified(string key) => _keys.Contains(key);
        public void MarkNotified(IEnumerable<string> keys) { foreach (var k in keys) _keys.Add(k); }
    }

    [Fact]
    public void Home_and_the_filter_button_count_the_same_parcels()
    {
        var vm = new ReturnOrdersViewModel(new FakeDataService(() => Now), ReturnTableScope.Returns, loadInitialData: false);
        vm.LoadOrders(new[] { O("late", Late), O("giao", Delivered), O("ve", Coming) }, Now);
        vm.Stage = ReturnOrdersViewModel.StageWaiting;
        Assert.Equal((2, 2), (vm.NeedClaimCount, vm.SuspectLostCount));
        Assert.Empty(vm.FilteredOrders);                       // chưa chọn lọc: tab Chờ nhận vẫn chỉ gồm kiện sàn báo đã về
        vm.StatusFilter = ReturnOrdersViewModel.SuspectLostFilter;
        Assert.Equal(2, vm.FilteredOrders.Count);
        vm.StatusFilter = ReturnOrdersViewModel.NeedClaimFilter;
        Assert.Equal((2, 0), (vm.NeedClaimCount, vm.PendingCount));
        var home = new HomeViewModel(new FakeDataService(() => Now));
        home.SetFlow(0, 0, 0, 0, 0, 0, 0, vm.ClaimSoonTotal, vm.ClaimTikTokTotal);
        Assert.Contains(home.Tasks, t => t.Count == 2 && t.NavKey == "returns_claim" && t.Text.Contains("TikTok"));
    }

    [Fact]
    public void One_grouped_notice_each_morning_from_8()
    {
        var clock = new DateTime(2027, 1, 1, 7, 30, 0);
        var notif = new FakeNotificationService(() => clock);
        using var monitor = new AlertNotificationMonitor(new FakeDataService(() => clock), new Keys(), notif, new FakeTrayService(), () => true, () => clock);
        var orders = new[] { O("a", Late), O("b", Delivered), O("c", Coming), O("d", Late, complaint: "Đang xử lý") };
        List<string> Sent() => notif.Notifications.Where(n => n.Title == "Khiếu nại TikTok").Select(n => n.Message).ToList();
        monitor.EvaluateAndNotify(orders, clock);
        Assert.Empty(Sent());
        monitor.EvaluateAndNotify(orders, Now);
        monitor.EvaluateAndNotify(orders, Now.AddHours(3));
        Assert.Equal(new[] { "2 đơn chưa về, đang khiếu nại được, 1 đơn hết hạn HÔM NAY" }, Sent());
        monitor.EvaluateAndNotify(orders, Now.AddDays(1));
        Assert.Equal("1 đơn chưa về, đang khiếu nại được", Sent().Last());
    }

    /// <summary>Thêm khóa mà quên tăng phiên bản: máy đã đồng bộ không bao giờ thấy dữ liệu mới. Đổi danh sách khóa thì sửa CẢ HAI số.</summary>
    [Fact]
    public void Adding_a_cloud_key_must_force_a_full_reload() => Assert.Equal((11, 10), (ParcelMapper.CloudOwnedKeys.Length, CloudReplica.FieldsVersion));

    [Fact]
    public void Cloud_milestones_reach_this_pc_and_redraw_the_row()
    {
        var back = O("a", Array.Empty<string>());
        back.ExtraJson = ParcelMapper.ExtraFrom(JsonNode.Parse(O("x", Late).ExtraJson) as JsonObject, back.ExtraJson);
        Assert.Equal(new DateTime(2026, 12, 18, 9, 0, 0), back.Progress.Shipped);
        Assert.Equal(new DateTime(2027, 1, 8, 9, 0, 0), back.Progress.ClaimTo);
        Assert.NotEqual(ReturnOrderRowViewModel.FingerprintOf(O("a", Late)), ReturnOrderRowViewModel.FingerprintOf(O("a", Coming)));
    }
}
