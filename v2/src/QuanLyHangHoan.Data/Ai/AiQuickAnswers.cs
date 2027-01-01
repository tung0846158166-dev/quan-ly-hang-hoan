using System.Text;
using System.Text.Json.Nodes;

namespace QuanLyHangHoan.Data.Ai;

/// <summary>
/// Trả lời THẲNG bằng mã các câu hỏi ngắn, thường gặp (kho hết/sắp hết/cần lấy/hỏng, đơn chờ, quá hạn, nhận hôm nay):
/// không qua mô hình miễn phí nên nhanh, luôn đúng số liệu và không tốn hạn mức. Câu mở/phân tích/không khớp -> null (để mô hình xử lý).
/// </summary>
public static class AiQuickAnswers
{
    private const int MaxQuestionChars = 90;
    private const int ListMax = 12;
    private static readonly HashSet<string> Plain = new("co con dang hien tai bay gio hom nay da duoc bao nhieu may so don kien hang hoan chua nhan cho ve kho qua han canh bao mau do vang bi toi minh shop hien la thi roi vay tong cong tat ca o nao a nhi the khong ko k cai ?".Split(' '));

    public static string? TryAnswer(string question, AiOrderTools tools)
    {
        if (string.IsNullOrWhiteSpace(question) || question.Length > MaxQuestionChars) return null;
        var q = AiOrderTools.Fold(question).Trim().TrimEnd('?', '.', '!', ' ');
        bool Has(params string[] k) => k.Any(q.Contains);
        // câu mở / so sánh / phân tích: để mô hình lo
        if (Has("vi sao", "tai sao", "phan tich", "so voi", "so sanh", "nguyen nhan", "du doan", "goi y")) return null;
        // câu có thêm điều kiện (tiền, sản phẩm, sàn, ngày, xếp hạng...) thì mã không đoán được ý: để mô hình + công cụ xử lý
        if (Has("tien", "gia tri", "san pham", "nhieu nhat", "it nhat", "shopee", "tiktok", "lazada", "ngay", "tuan", "thang", "nam ", "cua ", "hom qua", "theo ", " va ", "hang nao", "ai ", "liet ke", "the nao")) return null;

        if (Has("sap het")) return Stock(tools, "low", "Mã sắp hết (đủ bán dưới 7 ngày)");
        if (Has("het hang")) return Stock(tools, "out", "Mã hết hàng (30 ngày qua có bán)");
        if (Has("can lay", "can nhat", "phieu nhat", "nhat hang")) return Stock(tools, "to_pick", "Mã cần lấy cho đơn đã chốt");
        if (Has("hang hong")) return Stock(tools, "damaged", "Mã có hàng hỏng");
        if (Has("hang e", "ton lau")) return Stock(tools, "idle", "Hàng ế (còn hàng nhưng 30 ngày không bán)");

        // 01/01/2027: chỉ trả lời thẳng khi MỌI từ trong câu đều quen; "Viettel Post còn bao nhiêu kiện chưa về" có điều kiện riêng nên phải để mô hình tra
        if (!q.Split(new[] { ' ', ',', '?' }, StringSplitOptions.RemoveEmptyEntries).All(Plain.Contains)) return null;
        if (Has("qua han", "canh bao", "mau do", "mau vang", "don do", "don vang")) return Alerts(tools);
        if (Has("nhan") && Has("hom nay") && Has("bao nhieu", "may don", "so don")) return Today(tools);
        if (Has("bao nhieu", "may don", "so don") && Has("dang cho", "chua nhan", "cho nhan", "con cho", "chua ve")) return Waiting(tools);
        return null;
    }

    private static JsonObject? Run(AiOrderTools tools, string name, string args)
    {
        try
        {
            var r = tools.Execute(name, args);
            return JsonNode.Parse(r.Json) as JsonObject is { } o && o["error"] is null ? o : null;
        }
        catch { return null; }
    }

    private static string? Stock(AiOrderTools tools, string mode, string title)
    {
        var o = Run(tools, "stock_status", $"{{\"mode\":\"{mode}\",\"limit\":{ListMax}}}");
        if (o is null) return null;
        var count = o["count"]?.GetValue<int>() ?? 0;
        if (count == 0) return $"**{title}:** không có mã nào.";
        var sb = new StringBuilder($"**{title}:** {count} mã\n");
        foreach (var i in (o["items"] as JsonArray) ?? new JsonArray())
        {
            var it = i!.AsObject();
            sb.Append($"- {it["sku"]} · {it["name"]} {it["variant"]}");
            var shelf = (string?)it["shelfCode"];
            if (!string.IsNullOrEmpty(shelf)) sb.Append($" · kệ {shelf}");
            sb.Append(mode switch
            {
                "out" => $" · bán 30 ngày: {it["sold30"]}, gợi ý nhập {it["suggestIn"]}",
                "low" => $" · còn {it["onHand"]}, đủ ~{it["daysLeft"]} ngày, gợi ý nhập {it["suggestIn"]}",
                "to_pick" => $" · cần {it["toPick"]}, trên kệ {it["shelf"]}" + ((it["missing"]?.GetValue<int>() ?? 0) > 0 ? $", THIẾU {it["missing"]}" : ""),
                "damaged" => $" · hỏng {it["damaged"]}",
                _ => $" · còn {it["onHand"]}",
            });
            sb.Append('\n');
        }
        if (o["note"] is JsonNode n) sb.Append("_" + n + "_\n");
        return sb.ToString().TrimEnd();
    }

    private static string? Alerts(AiOrderTools tools)
    {
        var o = Run(tools, "overview", "{}");
        var a = o?["alerts"] as JsonObject;
        if (a is null) return null;
        var red = a["redOver24h"]?["count"]?.GetValue<int>() ?? 0;
        var yellow = a["yellowOver12h"]?["count"]?.GetValue<int>() ?? 0;
        return $"**Cảnh báo:** {red} đơn **đỏ** (quá 24 giờ chưa nhận), {yellow} đơn **vàng** (quá 12 giờ chưa nhận).";
    }

    private static string? Today(AiOrderTools tools)
    {
        var o = Run(tools, "overview", "{}");
        var r = o?["receivedToday"] as JsonObject;
        if (r is null) return null;
        var y = o!["receivedYesterday"]?["count"]?.GetValue<int>() ?? 0;
        return $"**Hôm nay đã nhận:** {r["count"]} đơn (hôm qua {y} đơn).";
    }

    private static string? Waiting(AiOrderTools tools)
    {
        var o = Run(tools, "overview", "{}");
        var w = o?["waiting"] as JsonObject;
        if (w is null) return null;
        var sb = new StringBuilder($"**Đang chờ nhận:** {w["count"]} đơn");
        if (w["byPlatform"] is JsonNode by && by.ToJsonString().Length > 2) sb.Append(" · theo sàn: " + by.ToJsonString(AiOrderTools.Json).Trim('{', '}').Replace("\"", ""));
        return sb.ToString();
    }
}
