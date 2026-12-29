using QuanLyHangHoan.Core.Import;
using QuanLyHangHoan.Core.Models;
using Xunit;

namespace QuanLyHangHoan.Tests;

/// <summary>File "Danh sách vận đơn" Viettel Post = đơn ĐỔI HÀNG đi cho khách; khách nhận xong mới gửi hàng cũ về (cùng mã vận đơn). Toàn dữ liệu giả.</summary>
public class ViettelPostMapperTests
{
    private static Dictionary<string, string> Row(string track, string orderId, string status, string flag = "", string product = "1 x Áo thun FAKE", string created = "05/12/2026 09:10:11",
        string changed = "08/12/2026 14:00:00") => new()
    {
        ["STT"] = "1", ["Mã Vận Đơn"] = track, ["Mã đơn hàng"] = orderId, ["Ngày tạo"] = created, ["Người gửi"] = "SHOP GIA",
        ["Người nhận"] = "NGUOI NHAN GIA", ["Địa chỉ nhận"] = "SO 1 DUONG GIA", ["ĐT Nhận"] = "0900000000", ["Tên Hàng"] = product, ["Giá trị"] = "250000.0",
        ["Dịch vụ"] = "VSL7", ["Tiền thu hộ (4)"] = "23099.0", ["Trạng Thái"] = status, ["Lý do"] = "Ly do gia", ["Đơn chuyển hoàn"] = flag,
        ["BC Nhận"] = "Buu cuc gia", ["Ngày chuyển trạng thái"] = changed,
    };

    private static ImportedParcel One(Dictionary<string, string> r) => Assert.Single(ViettelPostMapper.Map(new[] { r }).Parcels);

    [Fact]
    public void Detects_ViettelPost_File_ButNotOtherFiles()
    {
        Assert.True(ViettelPostMapper.IsViettelPostExport(new[] { Row("111111111111", "ORD0000001", "Giao thành công") }));
        Assert.False(ViettelPostMapper.IsViettelPostExport(new[] { new Dictionary<string, string> { ["Mã đơn hàng"] = "A", ["Mã vận đơn"] = "B", ["Tên sản phẩm"] = "C" } }));
    }

    [Fact]
    public void Delivered_ExchangeOrder_WaitsForTheCustomerToSendGoodsBack()
    {
        var p = One(Row("111111111111", "ORD0000001", "Giao thành công"));
        Assert.Equal(OffPlatform.Name, p.Platform);
        Assert.Equal("Đổi hàng", p.OrderType);
        Assert.Equal(ReceiveStatus.NotYetArrived, p.Status);
        Assert.Equal("111111111111", p.Track);
        Assert.Equal("ORD0000001", p.OrderId);
        Assert.Equal("Viettel Post", p.Carrier);
        Assert.Equal(OffPlatform.ChannelStatus("Viettel Post"), p.PlatformStatus);
        Assert.Equal("05/12/2026 09:10:11", p.ShipDate);
        Assert.Equal(250000, p.Price);
        var item = Assert.Single(p.Items);
        Assert.Equal("Áo thun FAKE", item.Product);
        Assert.Equal(1, item.Qty);
        Assert.Equal("", p.ReturnedAt);
    }

    [Theory]
    [InlineData("Đang vận chuyển")]
    [InlineData("Đã lấy hàng")]
    [InlineData("Đã tiếp nhận")]
    [InlineData("Đang lấy hàng")]
    [InlineData("Đang giao hàng")]
    [InlineData("Chờ phát lại")]
    [InlineData("Phát tiếp")]
    [InlineData("Chờ xử lý")]
    [InlineData("02B8B1")]
    [InlineData("Shop hủy lấy")]
    [InlineData("VTP hủy lấy")]
    public void NotYetDeliveredOrCancelled_IsSkipped_AndImportedLaterOnceDelivered(string status)
    {
        var r = ViettelPostMapper.Map(new[] { Row("111111111111", "ORD0000001", status) });
        Assert.Empty(r.Parcels);
        Assert.Equal(1, r.NotYetDelivered);
    }

    [Fact]
    public void ExcludeExisting_DropsParcelsWhoseTrackIsAlreadyInTheApp_SoOldOrdersAreNeverTouched()
    {
        var parcels = ViettelPostMapper.Map(new[] { Row("111111111111", "O1", "Giao thành công"), Row("222222222222", "O2", "Giao thành công") }).Parcels;
        var kept = ViettelPostMapper.ExcludeExisting(parcels, new[] { "111111111111", "OTHER" }, out var existing);
        Assert.Equal("222222222222", Assert.Single(kept).Track);
        Assert.Equal(1, existing);
    }

    [Fact]
    public void ReturningToShop_FailedDelivery_ExpectGoodsBack()
    {
        var back = One(Row("111111111111", "ORD0000001", "Đang chuyển hoàn"));
        Assert.Equal("Giao không thành công", back.OrderType);
        Assert.Equal(ReceiveStatus.NotYetArrived, back.Status);

        var flagged = One(Row("222222222222", "ORD0000002", "Chờ xử lý", flag: "x"));
        Assert.Equal("Giao không thành công", flagged.OrderType);
        Assert.Equal(ReceiveStatus.NotYetArrived, flagged.Status);

        var returned = One(Row("333333333333", "ORD0000003", "Đã trả"));
        Assert.Equal("Giao không thành công", returned.OrderType);
        Assert.Equal(ReceiveStatus.NotReturned, returned.Status);
    }

    [Fact]
    public void QuantityPrefixIsParsed_FreeTextKeptWhole()
    {
        var a = One(Row("111111111111", "O1", "Giao thành công", product: "2 x Quần jean FAKE"));
        Assert.Equal(2, a.Items[0].Qty);
        Assert.Equal("Quần jean FAKE", a.Items[0].Product);
        var b = One(Row("222222222222", "O2", "Giao thành công", product: "Hàng đôi"));
        Assert.Equal(1, b.Items[0].Qty);
        Assert.Equal("Hàng đôi", b.Items[0].Product);
    }

    [Fact]
    public void NoPersonalOrMoneyColumnsLeakIntoTheParcel()
    {
        var p = One(Row("111111111111", "ORD0000001", "Đã trả"));
        var all = string.Join("|", new[] { p.Note, p.BuyerNote, p.PlatformStatus, p.OrderId, p.Track, p.AltTrack, p.ForwardTrack, p.ReturnTrack, p.Items[0].Product, p.Carrier })
                  + "|" + (p.RawDetails is null ? "" : string.Join("|", p.RawDetails.Values));
        foreach (var secret in new[] { "NGUOI NHAN GIA", "SO 1 DUONG GIA", "0900000000", "Ly do gia", "23099", "Buu cuc gia", "SHOP GIA" })
            Assert.DoesNotContain(secret, all);
        Assert.Null(p.RawDetails);
    }

    [Fact]
    public void SameTrackTwice_KeepsTheLaterStatusChange_AndRowsWithoutTrackAreSkipped()
    {
        var rows = new[]
        {
            Row("111111111111", "O1", "Đang vận chuyển", changed: "06/12/2026 08:00:00"),
            Row("111111111111", "O1", "Giao thành công", changed: "08/12/2026 08:00:00"),
            Row("", "O3", "Giao thành công"),
        };
        var r = ViettelPostMapper.Map(rows);
        var p = Assert.Single(r.Parcels);
        Assert.Equal(ReceiveStatus.NotYetArrived, p.Status);
        Assert.Equal(1, r.Skipped);
    }

    [Fact]
    public void ReImport_IsStable()
    {
        var rows = new[] { Row("111111111111", "O1", "Giao thành công"), Row("222222222222", "O2", "Đã trả") };
        var a = ViettelPostMapper.Map(rows).Parcels.Select(p => (p.Track, p.OrderId, p.OrderType, p.Status)).ToList();
        var b = ViettelPostMapper.Map(rows).Parcels.Select(p => (p.Track, p.OrderId, p.OrderType, p.Status)).ToList();
        Assert.Equal(a, b);
    }

    /// <summary>Mã đuôi DH (dịch vụ GDH) do Viettel Post tạo lúc đơn gốc giao xong = hàng khách gửi TRẢ VỀ shop (chủ dự án báo 30/12/2026: đơn đang về không nạp được).</summary>
    [Theory]
    [InlineData("Đã lấy hàng")]
    [InlineData("Đang vận chuyển")]
    [InlineData("Đang giao hàng")]
    [InlineData("Chờ phát lại")]
    [InlineData("Giao thành công")]
    public void ReturnLeg_IsImportedWhileStillOnTheWay(string status)
    {
        var p = One(Row("111111111111DH", "111111111111", status));
        Assert.Equal("111111111111DH", p.Track);
        Assert.Equal("Đổi hàng", p.OrderType);
        Assert.Equal(ReceiveStatus.NotYetArrived, p.Status);
        Assert.Equal("", p.ReturnedAt);
    }

    [Theory]
    [InlineData("Shop hủy lấy")]
    [InlineData("VTP hủy lấy")]
    [InlineData("Đang lấy hàng")]
    [InlineData("Chờ xử lý")]
    public void ReturnLeg_NotPickedUpOrCancelled_IsStillSkipped(string status)
    {
        var r = ViettelPostMapper.Map(new[] { Row("111111111111DH", "111111111111", status) });
        Assert.Empty(r.Parcels);
        Assert.Equal(1, r.NotYetDelivered);
    }
}
