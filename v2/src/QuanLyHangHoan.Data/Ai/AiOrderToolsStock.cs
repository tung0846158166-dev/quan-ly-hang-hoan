using System.Text.Json.Nodes;
using QuanLyHangHoan.Core.Stock;

namespace QuanLyHangHoan.Data.Ai;

/// <summary>Công cụ kho (24/12/2026): AI đọc sổ kho thật (mã hết / sắp hết, cần lấy, hàng hỏng, hàng ế, tìm theo chữ hoặc số kệ). Chỉ đọc; mã tính sẵn, mô hình chỉ diễn đạt.</summary>
public sealed partial class AiOrderTools
{
    private static IEnumerable<JsonObject> StockTools()
    {
        yield return Tool("stock_status",
            "Sổ KHO: mã hết hàng, sắp hết (dưới 7 ngày), cần lấy cho đơn, hàng hỏng, hàng ế, tìm mã theo chữ hoặc số kệ. Kèm số trên kệ/lẻ/bao, số ngày còn bán, gợi ý nhập. Dùng khi hỏi về kho, tồn, kệ, hết hàng, cần nhặt.",
            new JsonObject
            {
                ["mode"] = Prop("string", "summary (mặc định) | out hết hàng | low sắp hết | to_pick cần lấy | damaged hàng hỏng | idle hàng ế | shelf_low kệ cần bổ sung | find tìm theo chữ.",
                    "summary", "out", "low", "to_pick", "damaged", "idle", "shelf_low", "find"),
                ["query"] = Prop("string", "Chữ tìm (mode=find): mã, tên, màu, size hoặc số kệ."),
                ["limit"] = Prop("integer", "Số dòng tối đa, mặc định 15, tối đa 40."),
            });
    }

    private AiToolResult StockStatus(JsonObject a)
    {
        if (_stock is null) return Error("Chưa có dữ liệu kho trong phiên này (chưa mở mục Kho hàng hoặc chưa nhập bảng mã).");
        var snap = _stock();
        if (snap is null) return Error("Chưa đọc được sổ kho.");
        var shelfOf = snap.Shelves.ToDictionary(s => s.VariantId, s => s.Code, StringComparer.Ordinal);
        var mode = (Str(a, "mode") ?? "summary").ToLowerInvariant();
        var limit = Math.Clamp(Int(a, "limit") ?? 15, 1, 40);
        var cells = snap.Cells;

        JsonObject Row(StockCell c) => new()
        {
            ["sku"] = c.Sku.Length > 0 ? c.Sku : c.Variant.Id,
            ["name"] = c.Variant.Product, ["variant"] = c.Variant.Label,
            ["shelfCode"] = shelfOf.GetValueOrDefault(c.Variant.Id, ""),
            ["onHand"] = c.OnHand, ["shelf"] = c.Shelf, ["loose"] = c.Loose, ["bagged"] = c.Bagged, ["damaged"] = c.Damaged,
            ["toPick"] = c.ToPick, ["missing"] = Math.Max(0, c.ToPick - Math.Max(0, c.OnHand)),
            ["sold7"] = c.Sold7, ["sold30"] = c.Sold30, ["daysLeft"] = c.DaysLeft is { } d ? d : null, ["suggestIn"] = c.SuggestIn,
        };
        AiToolResult List(IEnumerable<StockCell> src, string title)
        {
            var all = src.ToList();
            var res = new JsonObject { ["mode"] = mode, ["title"] = title, ["count"] = all.Count, ["items"] = new JsonArray(all.Take(limit).Select(c => (JsonNode)Row(c)).ToArray()) };
            if (all.Count > limit) res["note"] = $"Chỉ hiện {limit}/{all.Count} dòng đầu.";
            return new(res.ToJsonString(Json), Array.Empty<AiOrderRef>());
        }

        switch (mode)
        {
            case "out": return List(cells.Where(c => c.IsOut).OrderByDescending(c => c.Sold30), "Mã hết hàng đang còn bán (30 ngày qua có bán)");
            case "low": return List(cells.Where(c => c.IsLow).OrderBy(c => c.DaysLeft), "Mã sắp hết (đủ bán dưới 7 ngày)");
            case "to_pick": return List(cells.Where(c => c.ToPick > 0).OrderByDescending(c => c.ToPick), "Mã cần lấy cho đơn đã chốt");
            case "damaged": return List(cells.Where(c => c.Damaged > 0).OrderByDescending(c => c.Damaged), "Mã có hàng hỏng");
            case "idle": return List(cells.Where(c => c.IsIdle).OrderByDescending(c => c.OnHand), "Hàng ế: còn hàng nhưng 30 ngày qua không bán");
            case "shelf_low": return List(cells.Where(c => c.ShelfLow && c.Sold30 > 0).OrderBy(c => c.Shelf), "Kệ dưới mức, cần lấy thêm từ bao/hàng chưa xếp");
            case "find":
                {
                    var q = Fold(Str(a, "query") ?? "");
                    if (q.Length == 0) return Error("Thiếu chữ cần tìm (query).");
                    var words = q.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                    return List(cells.Where(c =>
                    {
                        var hay = Fold($"{c.Sku} {c.ModelSku} {c.Variant.Product} {c.Variant.Color} {c.Variant.Size} {shelfOf.GetValueOrDefault(c.Variant.Id, "")}");
                        return words.All(hay.Contains);
                    }), "Kết quả tìm trong kho");
                }
            default:
                {
                    var res = new JsonObject
                    {
                        ["skuCount"] = cells.Count,
                        ["onHandTotal"] = cells.Sum(c => c.OnHand),
                        ["outCount"] = cells.Count(c => c.IsOut),
                        ["lowCount"] = cells.Count(c => c.IsLow),
                        ["toPickCount"] = cells.Count(c => c.ToPick > 0),
                        ["toPickUnits"] = cells.Sum(c => c.ToPick),
                        ["damagedUnits"] = cells.Sum(c => c.Damaged),
                        ["idleCount"] = cells.Count(c => c.IsIdle),
                        ["shelfLowCount"] = cells.Count(c => c.ShelfLow && c.Sold30 > 0),
                        ["returnsWaitingForCheck"] = snap.ReturnQueue.Count,
                    };
                    return new(res.ToJsonString(Json), Array.Empty<AiOrderRef>());
                }
        }
    }
}
