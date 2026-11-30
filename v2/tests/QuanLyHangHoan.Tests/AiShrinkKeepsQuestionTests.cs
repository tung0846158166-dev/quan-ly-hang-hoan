using System.Text.Json.Nodes;
using QuanLyHangHoan.Data.Ai;
using Xunit;

namespace QuanLyHangHoan.Tests;

/// <summary>30/11/2026: khi yêu cầu quá dài, chỉ được bỏ LỊCH SỬ cũ — không bao giờ bỏ câu hỏi hiện tại / lượt gọi công cụ (trước đây AI trả lời chào chung chung).</summary>
public class AiShrinkKeepsQuestionTests
{
    [Fact]
    public void Over_budget_drops_history_but_keeps_current_question_and_tool_turn()
    {
        var big = new string('x', 20000);
        var msgs = new JsonArray(
            new JsonObject { ["role"] = "system", ["content"] = "sys" },
            new JsonObject { ["role"] = "user", ["content"] = "câu cũ" },
            new JsonObject { ["role"] = "assistant", ["content"] = "đáp cũ" },
            new JsonObject { ["role"] = "user", ["content"] = "hôm qua nhận bao nhiêu đơn?" },
            new JsonObject { ["role"] = "assistant", ["content"] = "", ["tool_calls"] = new JsonArray() },
            new JsonObject { ["role"] = "tool", ["content"] = big });
        var body = new JsonObject { ["messages"] = msgs, ["tools"] = new JsonArray() };
        AiChatService.ShrinkToBudget(body, currentFrom: 3);
        var left = ((JsonArray)body["messages"]!).Select(m => m!["content"]!.GetValue<string>()).ToList();
        Assert.Equal("sys", left[0]);
        Assert.Contains("hôm qua nhận bao nhiêu đơn?", left);
        Assert.DoesNotContain("câu cũ", left);
        Assert.Equal(4, left.Count);
    }
}
