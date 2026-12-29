using System.Globalization;
using System.Text.RegularExpressions;
using QuanLyHangHoan.Core.Models;

namespace QuanLyHangHoan.Core.Import;

public sealed class ViettelPostMapResult
{
    public List<ImportedParcel> Parcels { get; } = new();
    public int Skipped { get; set; }
    /// <summary>Đơn chưa giao / đã hủy lấy / đang giao lại: bỏ qua, nạp ở file sau khi đã giao (cloud giữ nguyên trạng thái của kiện đã có).</summary>
    public int NotYetDelivered { get; set; }
}

/// <summary>
/// File "Danh sách vận đơn" của Viettel Post = đơn ĐỔI HÀNG ngoài sàn shop gửi cho khách (chủ dự án 24/12/2026): khách nhận xong mới gửi hàng cũ về,
/// dùng LẠI chính mã vận đơn đó. Mỗi vận đơn thành một kiện sàn "Ngoài sàn", loại "Đổi hàng":
///   Giao thành công -> "Chưa về" (chờ khách gửi hàng về);
///   Đang chuyển hoàn / Đã trả / cờ chuyển hoàn -> loại "Giao không thành công" (hàng đi bị trả về shop);
///   mã đuôi DH (chiều khách gửi trả) đã lấy hàng / đang đi -> "Chưa về", nạp ngay;
///   mọi trạng thái khác (đang đi, hủy lấy, phát lại...) -> BỎ QUA: cloud giữ nguyên trạng thái kiện đã có nên nạp sớm sẽ kẹt ở "Không cần nhận".
/// CHỈ đọc các cột mã, ngày, tên hàng, giá trị, trạng thái. KHÔNG đọc tên/SĐT/địa chỉ người nhận, tiền thu hộ, lý do (chủ dự án bỏ).
/// </summary>
public static class ViettelPostMapper
{
    public const string CarrierName = "Viettel Post";

    public static bool IsViettelPostExport(IReadOnlyList<Dictionary<string, string>> rows)
    {
        var keys = rows.Take(5).SelectMany(r => r.Keys).Select(LegacyText.Key).ToHashSet();
        return keys.Contains("mavandon") && keys.Contains("madonhang") && keys.Contains("dichvu") && keys.Contains("bcnhan");
    }

    private static string Cell(Dictionary<string, string> r, params string[] keys)
    {
        foreach (var kv in r)
            if (keys.Contains(LegacyText.Key(kv.Key)) && !string.IsNullOrWhiteSpace(kv.Value)) return kv.Value.Trim();
        return "";
    }

    public static ViettelPostMapResult Map(IEnumerable<Dictionary<string, string>> rows)
    {
        var result = new ViettelPostMapResult();
        var byTrack = new Dictionary<string, (ImportedParcel P, DateTime Changed)>(StringComparer.OrdinalIgnoreCase);
        var order = new List<string>();
        foreach (var r in rows)
        {
            var track = LegacyText.CleanTrackingCode(Cell(r, "mavandon"));
            if (track.Length == 0) { result.Skipped++; continue; }
            var statusText = Cell(r, "trangthai");
            var flag = Cell(r, "donchuyenhoan");
            var changed = ParseDate(Cell(r, "ngaychuyentrangthai"));
            if (!IsDeliveredOrReturning(statusText, flag) && !IsReturnLegOnTheWay(track, statusText)) { result.NotYetDelivered++; continue; }
            var p = Build(r, track, statusText, flag);
            if (byTrack.TryGetValue(track, out var old))
            {
                if (changed >= old.Changed) byTrack[track] = (p, changed);
            }
            else { byTrack[track] = (p, changed); order.Add(track); }
        }
        foreach (var t in order) result.Parcels.Add(byTrack[t].P);
        return result;
    }

    private static bool IsReturning(string statusText, string flag)
    {
        var s = LegacyText.RemoveTones(statusText);
        return s.Contains("chuyen hoan") || s.Contains("da tra") || flag.Equals("x", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsDeliveredOrReturning(string statusText, string flag) =>
        IsReturning(statusText, flag) || LegacyText.RemoveTones(statusText).Contains("giao thanh cong");

    /// <summary>
    /// Mã đuôi "DH" (dịch vụ GDH): Viettel Post tạo đúng lúc đơn gốc giao xong, là chiều hàng khách gửi TRẢ VỀ shop (đo trên file thật 30/12/2026:
    /// 198/229 mã DH giao xong về cùng một bưu cục, đơn gốc thì tỏa ra 294 bưu cục). Đã lấy hàng là đang trên đường về: nạp ngay để kho quét nhận được.
    /// </summary>
    private static bool IsReturnLegOnTheWay(string track, string statusText)
    {
        if (!Regex.IsMatch(track, @"^\d{6,}DH$", RegexOptions.IgnoreCase)) return false;
        var s = LegacyText.RemoveTones(statusText);
        return s.Contains("da lay hang") || s.Contains("dang van chuyen") || s.Contains("dang giao hang") || s.Contains("phat lai") || s.Contains("phat tiep");
    }

    /// <summary>Bỏ các kiện có mã vận đơn ĐÃ CÓ trong app (không động tới đơn cũ, kể cả 124 đơn khách đã trả). existingCodes: mọi mã đang có (không phân biệt hoa thường).</summary>
    public static List<ImportedParcel> ExcludeExisting(IEnumerable<ImportedParcel> parcels, IEnumerable<string> existingCodes, out int existingCount)
    {
        var have = new HashSet<string>(existingCodes.Where(c => !string.IsNullOrWhiteSpace(c)).Select(c => c.Trim().ToUpperInvariant()));
        var kept = new List<ImportedParcel>();
        existingCount = 0;
        foreach (var p in parcels)
        {
            if (have.Contains(p.Track.ToUpperInvariant())) existingCount++;
            else kept.Add(p);
        }
        return kept;
    }

    private static ImportedParcel Build(Dictionary<string, string> r, string track, string statusText, string flag)
    {
        var s = LegacyText.RemoveTones(statusText);
        string orderType, status;
        if (IsReturning(statusText, flag))
        {
            orderType = "Giao không thành công";
            status = s.Contains("da tra") ? ReceiveStatus.NotReturned : ReceiveStatus.NotYetArrived;
        }
        else
        {
            orderType = "Đổi hàng";
            status = ReceiveStatus.NotYetArrived;
        }

        var created = Cell(r, "ngaytao");
        var orderId = Cell(r, "madonhang");
        var text = Cell(r, "tenhang");
        var (product, qty) = SplitProduct(text);
        var price = LegacyText.ParseMoney(Cell(r, "giatri"));
        var changedText = Cell(r, "ngaychuyentrangthai");

        return new ImportedParcel
        {
            Platform = OffPlatform.Name,
            OrderType = orderType,
            PlatformStatus = OffPlatform.ChannelStatus(CarrierName),
            Status = status,
            OrderId = orderId.Length > 0 ? orderId : track,
            Track = track,
            Carrier = CarrierName,
            ShipDate = created,
            ReturnDate = created,
            Price = price,
            PriceHasValue = price > 0,
            Note = $"Đơn đổi hàng Viettel Post · {statusText}" + (changedText.Length > 0 ? $" · {changedText}" : ""),
            Items = new List<ImportedItem> { new() { Product = product, Qty = qty } },
        };
    }

    private static (string Product, int Qty) SplitProduct(string text)
    {
        var m = Regex.Match(text, @"^\s*(\d{1,4})\s*[xX]\s+(.+)$", RegexOptions.Singleline);
        if (m.Success) return (m.Groups[2].Value.Trim(), int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture));
        return (text.Length > 0 ? text : "Đơn đổi hàng (không ghi tên hàng)", 1);
    }

    private static DateTime ParseDate(string s) =>
        DateTime.TryParseExact(s, new[] { "dd/MM/yyyy HH:mm:ss", "dd/MM/yyyy HH:mm", "dd/MM/yyyy" }, CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d : DateTime.MinValue;
}
