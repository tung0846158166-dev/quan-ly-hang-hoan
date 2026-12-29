using System.Text.Json.Nodes;
using QuanLyHangHoan.App.Services;
using QuanLyHangHoan.App.ViewModels;
using QuanLyHangHoan.Core.Models;
using QuanLyHangHoan.Data;
using QuanLyHangHoan.Data.Cloud;

namespace QuanLyHangHoan.Tests;

/// <summary>Hàng bẩn / rách (chủ dự án 08/12/2026): đánh dấu cả đơn, bảng riêng, xuất Excel gộp theo mẫu cho kế toán. Dữ liệu GIẢ.</summary>
public sealed class DefectsTests
{
    private static Order O(string id, string defect, string at, params OrderItem[] items)
    {
        var o = new Order { Id = id, OrderId = "O-" + id, Track = "T-" + id, Platform = "Shopee", Status = "Hàng đã trả" };
        if (defect.Length > 0) o.ExtraJson = new JsonObject { ["defect"] = defect, ["defectAt"] = at }.ToJsonString();
        foreach (var i in items) o.Items.Add(i);
        return o;
    }
    private static OrderItem I(string p, string c, string s, int qty, int ret = 0) => new() { Product = p, Color = c, Size = s, Qty = qty, ReturnedQty = ret };

    [Fact]
    public void Packer_from_cloud_is_kept_shown_and_changes_the_row()
    {
        var json = ParcelMapper.ExtraFrom(new JsonObject { ["packedBy"] = "hoa", ["packedAt"] = "29/12/2026 10:30" }, "");
        var o = new Order { Id = "p1", OrderId = "O1", ExtraJson = json };
        Assert.Equal("hoa · 29/12/2026 10:30", o.PackedText);
        Assert.Contains(new QuanLyHangHoan.App.ViewModels.OrderDetailViewModel(o, new DateTime(2026, 12, 30)).InfoRows, r => r.Value == o.PackedText);
        Assert.NotEqual(QuanLyHangHoan.App.ViewModels.ReturnOrderRowViewModel.FingerprintOf(new Order { Id = "p1", OrderId = "O1" }), QuanLyHangHoan.App.ViewModels.ReturnOrderRowViewModel.FingerprintOf(o));
        Assert.Equal("", new Order { ExtraJson = ParcelMapper.ExtraFrom(new JsonObject(), json) }.PackedText);
    }

    [Fact]
    public void Order_reads_defect_from_extra_and_cloud_mapping_keeps_it_in_sync()
    {
        Assert.Equal("Rách", O("a", "Rách", "05/12/2026 10:00:00").Defect);
        Assert.Equal("", O("b", "", "").Defect);
        var json = ParcelMapper.ExtraFrom(new JsonObject { ["defect"] = "Bẩn", ["defectAt"] = "01/12/2026 09:00:00" }, """{"rawDetails":{"x":"1"}}""");
        var o = new Order { ExtraJson = json };
        Assert.Equal(("Bẩn", "01/12/2026 09:00:00"), (o.Defect, o.DefectAt));
        Assert.Equal("", new Order { ExtraJson = ParcelMapper.ExtraFrom(new JsonObject(), json) }.Defect);   // cloud bỏ đánh dấu -> máy cũng bỏ
    }

    [Fact]
    public void Export_groups_by_name_color_size_and_defect_counting_only_returned_lines()
    {
        var rows = OrderExporter.DefectSummaryRows(new[]
        {
            O("1", "Bẩn", "01/12/2026", I("Áo thun", "Đen", "M", 2)),
            O("2", "Bẩn", "02/12/2026", I("Áo  thun", "đen", "M", 1)),
            O("3", "Rách", "02/12/2026", I("Áo thun", "Đen", "M", 1)),
            O("4", "Rách", "03/12/2026", I("Quần", "Xám", "L", 3, ret: 1), I("Váy", "Đỏ", "S", 1, ret: 0)),   // hoàn 1 phần: chỉ tính Quần ×1
            O("5", "", "", I("Áo thun", "Đen", "M", 5)),                                                         // không đánh dấu: bỏ
        });
        Assert.Equal(OrderExporter.DefectSummaryHeaders, rows[0].Select(x => x?.ToString()));
        Assert.Equal(new object?[] { 1, "Áo thun", "Đen", "M", "Bẩn", 3, 2, "O-1, O-2" }, rows[1]);
        Assert.Equal(new object?[] { 2, "Áo thun", "Đen", "M", "Rách", 1, 1, "O-3" }, rows[2]);
        Assert.Equal(new object?[] { 3, "Quần", "Xám", "L", "Rách", 1, 1, "O-4" }, rows[3]);
        Assert.Equal(5, rows[^1][5]);
        Assert.Equal(5, rows.Count);
    }

    [Fact]
    public void Table_filters_by_month_and_lists_newest_first()
    {
        var vm = new DefectsViewModel();
        var now = new DateTime(2026, 12, 8, 10, 0, 0);
        vm.LoadOrders(new[] { O("a", "Bẩn", "02/12/2026 08:00:00"), O("b", "Rách", "07/12/2026 08:00:00"), O("c", "Bẩn", "20/11/2026 08:00:00"), O("d", "", "") },
            Array.Empty<Order>(), now);
        Assert.Equal(3, vm.TotalCount);
        Assert.Equal(new[] { "b", "a" }, vm.Rows.Select(r => r.Source.Id));
        vm.RangeKey = "lastmonth";
        Assert.Equal("c", Assert.Single(vm.Rows).Source.Id);
        vm.RangeKey = "all";
        vm.SearchText = "o-a";
        Assert.Equal("a", Assert.Single(vm.Rows).Source.Id);
    }
}
