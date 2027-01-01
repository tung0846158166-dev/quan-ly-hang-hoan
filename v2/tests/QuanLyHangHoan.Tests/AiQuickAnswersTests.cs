using System.Net;
using System.Net.Http;
using QuanLyHangHoan.Core.Models;
using QuanLyHangHoan.Core.Stock;
using QuanLyHangHoan.Data;
using QuanLyHangHoan.Data.Ai;

namespace QuanLyHangHoan.Tests;

/// <summary>Câu hỏi thường gặp được trả lời thẳng bằng mã (không qua mô hình): nhanh, đúng, không tốn hạn mức. Dữ liệu GIẢ.</summary>
public sealed class AiQuickAnswersTests
{
    private static readonly DateTime Now = new(2026, 12, 24, 10, 0, 0);

    private static StoredOrder S(string id, string status, string recv = "", string arrived = "", string platform = "Shopee") =>
        new(new Order { Id = id, OrderId = "O" + id, Track = "T" + id, Status = status, Platform = platform, RecvDate = recv, ReturnedAt = arrived, OrderType = "Trả hàng/Hoàn tiền",
            Items = new() { new OrderItem { Product = "Áo", Qty = 1 } } }, false, "", false, "", "");

    private static StockCell Cell(string id, int onHand, int sold30, int toPick = 0, int damaged = 0) =>
        new(new StockVariant(id, "i" + id, "Áo FAKE", "Đen", id, false, 0, 1, "NORMAL"), onHand, damaged, 0, 0, sold30) { ToPick = toPick, Sku = "SKU-" + id };

    private static AiOrderTools Tools(bool withStock = true) => new(
        () => new[]
        {
            S("1", "Chưa trả", arrived: "23/12/2026 02:00:00"),           // đỏ (>24h)
            S("2", "Chưa trả", arrived: "23/12/2026 20:00:00"),           // vàng (14h)
            S("3", "Chưa trả", arrived: "24/12/2026 08:00:00"),           // an toàn
            S("4", "Hàng đã trả", recv: "24/12/2026 09:00:00", arrived: "24/12/2026 07:00:00"),
        },
        () => Now,
        stock: withStock ? () => new StockSnapshot(new[] { Cell("a", 0, 20), Cell("b", 6, 30, toPick: 3), Cell("c", 50, 3), Cell("d", 9, 0, damaged: 2) }, [], null, null) : null);

    [Fact]
    public void Stock_questions_are_answered_from_the_ledger()
    {
        var t = Tools();
        var out_ = AiQuickAnswers.TryAnswer("Mã nào hết hàng rồi?", t);
        Assert.NotNull(out_);
        Assert.Contains("SKU-a", out_);
        Assert.DoesNotContain("SKU-c", out_);
        Assert.Contains("SKU-b", AiQuickAnswers.TryAnswer("những mã sắp hết hàng", t)!);
        Assert.Contains("SKU-b", AiQuickAnswers.TryAnswer("hôm nay cần lấy những mã nào ở kệ", t)!);
        Assert.Contains("SKU-d", AiQuickAnswers.TryAnswer("có hàng hỏng không", t)!);
    }

    [Fact]
    public void Order_questions_use_counts_from_the_data()
    {
        var t = Tools();
        var waiting = AiQuickAnswers.TryAnswer("còn bao nhiêu đơn đang chờ nhận?", t)!;
        Assert.Contains("3", waiting);
        var alerts = AiQuickAnswers.TryAnswer("có đơn nào quá hạn đỏ không", t)!;
        Assert.Contains("1", alerts);
        Assert.Contains("đỏ", alerts);
        Assert.Contains("Shopee:3", waiting);   // chữ Việt không bị hiện thành mã u00E0
        var today = AiQuickAnswers.TryAnswer("hôm nay nhận được bao nhiêu đơn", t)!;
        Assert.Contains("1", today);
    }

    [Fact]
    public void Open_questions_and_missing_data_fall_through_to_the_model()
    {
        Assert.Null(AiQuickAnswers.TryAnswer("Phân tích vì sao tỷ lệ hoàn của áo thun tăng trong tuần này so với tháng trước", Tools()));
        Assert.Null(AiQuickAnswers.TryAnswer("mã nào hết hàng", Tools(withStock: false)));
        Assert.Null(AiQuickAnswers.TryAnswer("xin chào", Tools()));
        // có thêm điều kiện (tiền / sản phẩm / sàn): mã không đoán, để mô hình + công cụ trả lời
        Assert.Null(AiQuickAnswers.TryAnswer("giá trị chưa về đang là bao nhiêu tiền và sản phẩm nào chưa về nhiều nhất", Tools()));
        Assert.Null(AiQuickAnswers.TryAnswer("còn bao nhiêu đơn Shopee đang chờ nhận", Tools()));
    }

    private sealed class Boom : HttpMessageHandler
    {
        public int Calls;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken ct) { Calls++; throw new HttpRequestException("không được gọi"); }
    }

    [Fact]
    public async Task Chat_answers_quick_questions_without_calling_any_model()
    {
        var boom = new Boom();
        var svc = new AiChatService(new HttpClient(boom), new[] { new AiEndpoint("Test", "https://x.invalid/v1", "k", "m") }, Tools(), () => Now);
        var a = await svc.AskAsync("mã nào hết hàng");
        Assert.Contains("SKU-a", a.Text);
        Assert.Equal(0, boom.Calls);
        Assert.Contains(a.Trace, x => x.Contains("mã"));
    }
}
