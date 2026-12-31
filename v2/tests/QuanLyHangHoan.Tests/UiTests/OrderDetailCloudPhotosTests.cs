using QuanLyHangHoan.App.Services;
using QuanLyHangHoan.App.ViewModels;
using QuanLyHangHoan.Core.Models;
using QuanLyHangHoan.Data;

namespace QuanLyHangHoan.Tests.UiTests;

/// <summary>Chủ dự án 26/11/2026: bấm vào chi tiết đơn trên máy tính phải thấy ảnh, kể cả ảnh điện thoại chụp (trên cloud). Dữ liệu GIẢ.</summary>
public sealed class OrderDetailCloudPhotosTests
{
    private static readonly DateTime Now = new(2026, 11, 26, 12, 0, 0);

    // ảnh PNG 1x1 hợp lệ
    private static readonly byte[] Png = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg==");

    private sealed class Photos(Dictionary<string, string[]> perParcel) : IPhotoProvider
    {
        public List<string> Fetched { get; } = new();
        public Task<PhotoData?> GetPhotoAsync(string photoId, CancellationToken cancellationToken = default)
        {
            lock (Fetched) Fetched.Add(photoId);
            return Task.FromResult<PhotoData?>(new PhotoData(photoId, "image/png", Png, "test", false));
        }
        public Task<IReadOnlyList<string>> GetMissingPhotoIdsAsync(CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<string>>(Array.Empty<string>());
        public Task<IReadOnlyList<string>> ListPhotoIdsAsync(string parcelId, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<string>>(perParcel.TryGetValue(parcelId, out var v) ? v : Array.Empty<string>());
    }

    private static Order O(string id, string photoId = "") => new() { Id = id, OrderId = "OD" + id, Track = "T" + id, Platform = "Shopee", PhotoId = photoId };

    [Fact]
    public void Order_without_its_own_photo_shows_the_newest_cloud_photo_and_lists_the_rest()
    {
        var p = new Photos(new() { ["p1"] = new[] { "cloud_new", "cloud_old" } });
        var vm = new OrderDetailViewModel(O("p1"), Now, p);
        WpfTestHost.Run(() => WpfTestHost.RunTask(() => vm.LoadAsync()));
        Assert.True(vm.HasPhotoId);
        Assert.True(vm.HasPhotoLoaded);
        Assert.Equal("cloud_new", vm.MainPhotoId);
        Assert.Equal(new[] { "cloud_old" }, vm.ExtraPhotos.Select(x => x.PhotoId));
        Assert.Contains("2 ảnh", vm.PhotoCountText);
    }

    [Fact]
    public void Own_photo_stays_main_and_cloud_duplicates_are_not_repeated()
    {
        var p = new Photos(new() { ["p2"] = new[] { "mine", "phone_shot" } });
        var vm = new OrderDetailViewModel(O("p2", "mine"), Now, p);
        WpfTestHost.Run(() => WpfTestHost.RunTask(() => vm.LoadAsync()));
        Assert.Equal("mine", vm.MainPhotoId);
        Assert.Equal(new[] { "phone_shot" }, vm.ExtraPhotos.Select(x => x.PhotoId));
    }

    [Theory]
    [InlineData("Đang xử lý", true)]
    [InlineData("", false)]
    public void Claim_text_card_is_on_screen_only_when_there_is_something_to_claim(string complaint, bool shown)
    {
        var o = O("p9"); o.ComplaintStatus = complaint; o.OrderType = "Trả hàng/Hoàn tiền"; o.Status = "Hàng đã trả";
        o.ReturnedAt = "24/11/2026 08:00"; o.RecvDate = "24/11/2026"; o.ComplaintAt = complaint.Length > 0 ? "25/11/2026 09:00" : "";
        o.Items.Add(new OrderItem { Product = "Áo thử", Color = "Đen", Size = "M", Qty = 1 });
        WpfTestHost.Run(() =>
        {
            var win = new QuanLyHangHoan.App.Views.OrderDetailWindow { DataContext = new OrderDetailViewModel(o, Now, new Photos(new())) };
            win.Show();
            WpfTestHost.PumpDispatcher(win);
            var box = (System.Windows.Controls.TextBox)win.FindName("ClaimTextBox");
            Assert.Equal(shown, box.IsVisible);
            if (shown) Assert.StartsWith("Đơn ODp9", box.Text);
            if (shown && Environment.GetEnvironmentVariable("QLHH_SHOT") is { Length: > 0 } dir)
                foreach (var (theme, name) in new[] { (ThemeService.DarkTheme, "toi"), (ThemeService.LightTheme, "sang") })
                { ThemeService.ApplyTheme(theme); WpfTestHost.PumpDispatcher(win); WpfTestHost.SaveWindowPng(win, System.IO.Path.Combine(dir, name + ".png")); }
            win.Close();
        });
    }

    private static Order Half(string id, string track, int back, string status, string recv = "") => new()
    {
        Id = id, OrderId = "580000000000000001", Track = "GIAO1", ReturnTrack = track, Platform = "TikTok", Status = status, RecvDate = recv,
        Items = { new OrderItem { Product = "Áo thử", Color = "Đen", Size = "L", Qty = 1, ReturnedQty = back == 0 ? 1 : 0 }, new OrderItem { Product = "Áo thử", Color = "Xám", Size = "L", Qty = 1, ReturnedQty = back == 1 ? 1 : 0 } },
    };

    [Fact]
    public void Every_table_says_where_the_other_item_is_and_updates_when_the_other_parcel_arrives()
    {
        var a = Half("a", "HOAN1", 1, "Hàng đã trả", "31/12/2026 15:06:44"); var b = Half("b", "HOAN2", 0, "Chưa về"); a.IsPartialReturn = true;
        SiblingParcels.Link(new[] { a, b });
        var row = new ReturnOrderRowViewModel(a, 1, Now);
        Assert.Equal("Khách gửi 2 kiện, đã nhận 1/2", row.PartialChip);
        Assert.Equal(new[] { "Hoàn 1", "Về ở kiện HOAN2 · chưa nhận" }, row.ItemLines.Select(l => l.Tag));   // món của kiện này đứng trước
        Assert.Equal("Áo thử (Xám/L x1)", row.ItemsSummary);
        Assert.DoesNotContain("Không hoàn", row.ItemsTooltip);
        a.ComplaintStatus = "Đang xử lý";
        Assert.Equal("Áo thử (Xám, L) × 1", new ComplaintRowViewModel(a, 1, false).ItemsSummary);
        Assert.Equal(row.PartialChip, new ArchivedOrderRowViewModel(a, 1).PartialChip);

        // kiện kia vừa nhận: dấu nội dung đổi nên dòng được dựng lại
        var before = ReturnOrderRowViewModel.FingerprintOf(a);
        b.Status = "Hàng đã trả"; b.RecvDate = "31/12/2026 15:09:58";
        Assert.NotEqual(before, ReturnOrderRowViewModel.FingerprintOf(a));

        // bảng Hàng hoàn về đọc bản riêng của đơn: gán theo danh sách chung
        var copy = Half("a", "HOAN1", 1, "Hàng đã trả");
        SiblingParcels.Link(new[] { a, b }, new[] { copy });
        Assert.Same(b, Assert.Single(copy.Siblings));
        SiblingParcels.Link(new[] { a });   // kiện kia bị xóa
        Assert.Empty(a.Siblings);
        Assert.Contains("Không hoàn", new ReturnOrderRowViewModel(a, 1, Now).ItemsTooltip);

        SiblingParcels.Link(new[] { a, b });
        WpfTestHost.Run(() =>
        {
            var tb = new QuanLyHangHoan.App.Controls.ItemLinesTextBlock { Lines = ItemDisplay.Build(a), Chip = ItemDisplay.Chip(a) };
            var text = string.Concat(tb.Inlines.OfType<System.Windows.Documents.Run>().Select(r => r.Text));
            Assert.Contains("Khách gửi 2 kiện, đã nhận 2/2", text);
            Assert.Contains("[Về ở kiện HOAN2 · đã nhận 31/12]", text);
        });
    }

    [Fact]
    public void Order_sent_back_in_two_parcels_says_where_the_other_item_is()
    {
        var a = Half("a", "HOAN1", 1, "Hàng đã trả", "31/12/2026 15:06:44"); var b = Half("b", "HOAN2", 0, "Hàng đã trả", "31/12/2026 15:09:58");
        var waiting = Half("b", "HOAN2", 0, "Chưa về");
        var other = Half("c", "HOAN3", 0, "Chưa về"); other.OrderId = "580000000000000002";
        var noCode = Half("d", "", 0, "Chưa về"); var same = Half("e", "HOAN1", 0, "Chưa về");
        Assert.Equal(new[] { "b" }, SiblingParcels.Of(a, new[] { a, b, other, noCode, same }).Select(o => o.Id));
        Assert.Equal("Khách gửi 2 kiện, đã nhận 1/2", SiblingParcels.Summary(a, new[] { waiting }));
        Assert.Equal("HOAN2 · chưa nhận", SiblingParcels.Label(waiting));

        Order? opened = null;
        var vm = new OrderDetailViewModel(a, Now, siblings: new[] { b }) { OpenParcel = o => opened = o };
        Assert.Equal("Khách gửi 2 kiện, đã nhận 2/2", vm.SiblingSummary);
        Assert.Equal(new[] { "Về ở kiện HOAN2 · đã nhận 31/12", "Hoàn 1" }, vm.Items.Select(i => i.ReturnTag));
        Assert.Equal("Kiện này có: Áo thử Xám L x1", vm.ReturnSummary);
        vm.OpenSiblingCommand.Execute(vm.SiblingLinks[0]);
        Assert.Same(b, opened);

        // đơn một kiện: giữ nguyên cách ghi cũ
        var alone = new OrderDetailViewModel(a, Now);
        Assert.False(alone.HasSiblings);
        Assert.Equal(new[] { "Không hoàn", "Hoàn 1" }, alone.Items.Select(i => i.ReturnTag));
        Assert.StartsWith("Hoàn 1/2", alone.ReturnSummary);

        WpfTestHost.Run(() =>
        {
            var svc = new WindowsOrderDetailService(clock: () => Now, siblings: o => SiblingParcels.Of(o, new[] { a, b }));
            svc.ShowOrderDetail(a);
            WpfTestHost.PumpDispatcher();
            QuanLyHangHoan.App.Views.OrderDetailWindow Open() => System.Windows.Application.Current!.Windows.OfType<QuanLyHangHoan.App.Views.OrderDetailWindow>().Single();
            Assert.True(((System.Windows.FrameworkElement)Open().FindName("SiblingBox")).IsVisible);
            if (Environment.GetEnvironmentVariable("QLHH_SHOT") is { Length: > 0 } dir) WpfTestHost.SaveWindowPng(Open(), System.IO.Path.Combine(dir, "haikien.png"));
            var shown = (OrderDetailViewModel)Open().DataContext;
            shown.OpenSiblingCommand.Execute(shown.SiblingLinks[0]);
            WpfTestHost.PumpDispatcher();
            Assert.Equal("HOAN2", ((OrderDetailViewModel)Open().DataContext).HeaderTracking);
            Open().Close();
        });
    }

    [Fact]
    public void No_photo_anywhere_says_so()
    {
        var vm = new OrderDetailViewModel(O("p3"), Now, new Photos(new()));
        WpfTestHost.Run(() => WpfTestHost.RunTask(() => vm.LoadAsync()));
        Assert.False(vm.HasPhotoId);
        Assert.Equal("Chưa có ảnh", vm.PhotoStatusText);
        Assert.Empty(vm.ExtraPhotos);
    }
}
