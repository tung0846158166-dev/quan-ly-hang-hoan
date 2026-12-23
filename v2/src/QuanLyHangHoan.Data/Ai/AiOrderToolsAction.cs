using System.Text.Json.Nodes;
using QuanLyHangHoan.Core.Models;

namespace QuanLyHangHoan.Data.Ai;

/// <summary>Một đề xuất AI chờ người dùng xác nhận. Code = mã sẽ đưa vào đường quét nhận chuẩn khi xác nhận.</summary>
public sealed record AiProposal(string Id, string Action, string Code, string Summary);

/// <summary>
/// Thao tác do AI đề xuất (24/12/2026). AI KHÔNG tự ghi: công cụ chỉ kiểm tra mã rồi tạo đề xuất; người dùng bấm "Xác nhận" thì
/// ứng dụng chạy chính đường quét nhận (cùng luật: mã nhập nhằng phải kiểm tra, A không nhận B/C, ghi bền xong mới báo thành công).
/// </summary>
public sealed partial class AiOrderTools
{
    private readonly List<AiProposal> _proposals = new();

    /// <summary>Lấy (một lần) các đề xuất vừa tạo trong câu hỏi này.</summary>
    public IReadOnlyList<AiProposal> TakeProposals()
    {
        var list = _proposals.ToList();
        _proposals.Clear();
        return list;
    }

    private static IEnumerable<JsonObject> ActionTools()
    {
        yield return Tool("propose_receive",
            "ĐỀ XUẤT nhận hàng hoàn cho một mã (mã vận đơn / mã đơn / mã quét). KHÔNG tự thực hiện: người dùng phải bấm Xác nhận. Dùng khi người dùng yêu cầu 'nhận giúp', 'đánh dấu đã nhận'. Nếu mã nhập nhằng hoặc đã nhận thì báo lỗi, không đề xuất.",
            new JsonObject { ["code"] = Prop("string", "Mã vận đơn, mã đơn hoặc mã quét của kiện cần nhận.") }, "code");
    }

    private AiToolResult ProposeReceive(JsonObject a)
    {
        var code = (Str(a, "code") ?? "").Trim();
        if (code.Length == 0) return Error("Thiếu mã cần nhận (code).");
        var key = code.ToUpperInvariant();
        bool Match(Order o) => new[] { o.Track, o.ReturnTrack, o.AltTrack, o.ForwardTrack, o.OrderId, o.ReturnOrderId }
            .Concat(o.TrackingCodes ?? new List<string>()).Concat(o.ScanAliases ?? new List<string>())
            .Any(c => !string.IsNullOrWhiteSpace(c) && c.Trim().ToUpperInvariant() == key);
        var hits = Load().Where(s => !s.IsDeleted && !s.IsArchived && Match(s.Order)).Select(s => s.Order).ToList();
        if (hits.Count == 0) return Error($"Không thấy kiện nào có mã '{code}' trong danh sách đang xử lý.");
        var waiting = hits.Where(o => AiPending(o)).ToList();
        if (waiting.Count == 0) return Error($"Kiện có mã '{code}' đã nhận hoặc không cần nhận, không cần đề xuất.");
        if (hits.Count > 1) return Error($"Mã '{code}' khớp nhiều kiện ({hits.Count}); không được đoán. Hãy dùng mã vận đơn riêng của từng kiện (A/B/C).");
        var o = waiting[0];
        var summary = $"Nhận kiện {code} · đơn {o.OrderId} · {o.Platform} · " + string.Join(", ", o.Items.Take(2).Select(i => $"{i.Product} x{i.Qty}"));
        var p = new AiProposal(Guid.NewGuid().ToString("N")[..8], "receive", key, summary);
        _proposals.Add(p);
        var res = new JsonObject
        {
            ["proposed"] = true, ["code"] = code, ["summary"] = summary,
            ["note"] = "Chưa thực hiện. Báo người dùng bấm nút Xác nhận bên dưới để nhận kiện này; đừng nói là đã nhận.",
        };
        return new(res.ToJsonString(Json), Array.Empty<AiOrderRef>());
    }

    private static bool AiPending(Order o) =>
        o.Status is ReceiveStatus.NotReturned or ReceiveStatus.NotYetArrived;
}
