using System.Text.Json.Nodes;
using QuanLyHangHoan.Core.Models;
using QuanLyHangHoan.Data;
using QuanLyHangHoan.Data.Ai;

namespace QuanLyHangHoan.Tests;

/// <summary>AI chỉ ĐỀ XUẤT thao tác nhận hàng; không bao giờ tự ghi. Người dùng bấm xác nhận mới chạy (đường quét nhận chuẩn). Dữ liệu GIẢ.</summary>
public sealed class AiProposalTests
{
    private static StoredOrder S(string id, string track, string orderId, string status = "Chưa trả") =>
        new(new Order { Id = id, OrderId = orderId, Track = track, Status = status, Platform = "Shopee", Items = new() { new OrderItem { Product = "Áo FAKE", Qty = 1 } } }, false, "", false, "", "");

    private static AiOrderTools Tools() => new(() => new[]
    {
        S("1", "VN111", "OA"), S("2", "VN222", "OB"), S("3", "VN333", "OB"), S("4", "VN444", "OC", status: "Hàng đã trả"),
    });

    private static JsonObject Run(AiOrderTools t, string args) => (JsonObject)JsonNode.Parse(t.Execute("propose_receive", args).Json)!;

    [Fact]
    public void Single_waiting_parcel_creates_a_pending_proposal_without_executing()
    {
        var t = Tools();
        var r = Run(t, "{\"code\":\"vn111\"}");
        Assert.Null(r["error"]);
        Assert.Contains("Chưa thực hiện", (string?)r["note"]);
        var p = Assert.Single(t.TakeProposals());
        Assert.Equal("VN111", p.Code);
        Assert.Contains("OA", p.Summary);
        Assert.Empty(t.TakeProposals());      // lấy một lần
    }

    [Fact]
    public void Unknown_ambiguous_and_already_received_codes_create_no_proposal()
    {
        var t = Tools();
        Assert.NotNull(Run(t, "{\"code\":\"NOPE\"}")["error"]);
        var amb = Run(t, "{\"code\":\"OB\"}");                 // mã đơn gốc có 2 kiện A/B: không đoán
        Assert.NotNull(amb["error"]);
        Assert.Contains("nhiều kiện", (string?)amb["error"]);
        Assert.NotNull(Run(t, "{\"code\":\"VN444\"}")["error"]);   // đã nhận rồi
        Assert.Empty(t.TakeProposals());
    }

    [Fact]
    public void Tool_is_offered_for_receive_requests()
    {
        Assert.Contains("propose_receive", AiOrderTools.DefinitionsFor("nhận giúp tôi đơn VN111"));
        Assert.DoesNotContain("propose_receive", AiOrderTools.DefinitionsFor("hôm nay hoàn bao nhiêu đơn"));
    }
}
