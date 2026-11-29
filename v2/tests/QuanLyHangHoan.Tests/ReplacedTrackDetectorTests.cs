using QuanLyHangHoan.Core.Import;
using QuanLyHangHoan.Core.Models;

namespace QuanLyHangHoan.Tests;

public sealed class ReplacedTrackDetectorTests
{
    private static Order O(string id, string track, string status, string rd = "25/11/2026 22:42", string order = "DEMO0001", string color = "Nâu")
        => new() { Id = id, OrderId = order, Track = track, Status = status, Platform = "Shopee", ReturnDate = rd,
                   Items = [new OrderItem { Product = "Áo demo", Color = color, Size = "M", Qty = 1 }] };

    [Fact]
    public void Pending_parcel_with_same_request_and_items_but_new_track_is_flagged_never_merged()
    {
        var r = ReplacedTrackDetector.Find([O("a", "SPXOLD1", "Chưa trả"), O("b", "SPXNEW1", "Hàng đã trả")]);
        Assert.Equal(["a"], r.Keys);                // chỉ cảnh báo kiện chưa nhận
        Assert.Equal(["SPXNEW1"], r["a"]);
    }

    [Fact]
    public void Different_request_time_or_items_or_same_track_is_not_flagged()
    {
        Assert.Empty(ReplacedTrackDetector.Find([O("a", "T1", "Chưa trả"), O("b", "T2", "Hàng đã trả", rd: "20/11/2026 10:00")]));
        Assert.Empty(ReplacedTrackDetector.Find([O("a", "T1", "Chưa trả"), O("b", "T2", "Hàng đã trả", color: "Đen")]));
        Assert.Empty(ReplacedTrackDetector.Find([O("a", "T1", "Chưa trả"), O("b", "T1", "Chưa trả")]));
        Assert.Empty(ReplacedTrackDetector.Find([O("a", "T1", "Chưa trả"), O("b", "T2", "Hàng đã trả", order: "DEMO0002")]));
    }
}
