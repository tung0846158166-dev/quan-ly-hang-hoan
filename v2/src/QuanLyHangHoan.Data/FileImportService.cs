using QuanLyHangHoan.Core.Import;
using QuanLyHangHoan.Data.Import;

namespace QuanLyHangHoan.Data;

public enum FileKind { Unknown, TikTok, Shopee, ViettelPost }

public sealed record FileImportItem(string Name, FileKind Kind, int Rows, string? Error);

public sealed class FileImportResult
{
    public bool Ok { get; init; } = true;
    public string Message { get; init; } = "";
    public List<FileImportItem> Files { get; } = new();
    public TikTokImportResult? TikTok { get; set; }
    public TikTokImportResult? Shopee { get; set; }
    /// <summary>File vận đơn Viettel Post (đơn đổi hàng ngoài sàn).</summary>
    public TikTokImportResult? ViettelPost { get; set; }
    /// <summary>Viettel Post: vận đơn đã có trong app (không động tới) / chưa giao hoặc đã hủy lấy (nạp ở file sau).</summary>
    public int ViettelPostExisting { get; set; }
    public int ViettelPostNotYetDelivered { get; set; }
    /// <summary>Vì sao có vận đơn Viettel Post không được thêm; trống nếu không nạp file loại này hoặc không bỏ qua đơn nào.</summary>
    public string ViettelPostSkippedText
    {
        get
        {
            if (ViettelPost is null) return "";
            var parts = new List<string>();
            if (ViettelPostExisting > 0) parts.Add($"{ViettelPostExisting} vận đơn đã có sẵn");
            if (ViettelPostNotYetDelivered > 0) parts.Add($"{ViettelPostNotYetDelivered} đơn gửi đi chưa giao xong hoặc đã hủy lấy");
            return parts.Count == 0 ? "" : "Viettel Post bỏ qua " + string.Join(", ", parts);
        }
    }
    public int Added => (TikTok?.Added ?? 0) + (Shopee?.Added ?? 0) + (ViettelPost?.Added ?? 0);
    public int Updated => (TikTok?.Updated ?? 0) + (Shopee?.Updated ?? 0) + (ViettelPost?.Updated ?? 0);
    public int Ambiguous => (TikTok?.Ambiguous.Count ?? 0) + (Shopee?.Ambiguous.Count ?? 0) + (ViettelPost?.Ambiguous.Count ?? 0);
}

/// <summary>
/// Nạp tay một hay nhiều file Excel/CSV đơn sàn (TikTok / Salework / Shopee): tự nhận diện từng file, bỏ cột cá nhân ngay khi đọc,
/// gộp các file CÙNG loại thành một lô (bỏ dòng trùng giữa các file xuất chồng nhau), mỗi loại nạp trong MỘT giao dịch.
/// File lạ / hỏng được báo trong danh sách, không làm hỏng các file còn lại. Không đọc/ghi/xóa file gốc (nhận byte từ giao diện).
/// </summary>
public static class FileImportService
{
    public static FileKind Detect(IReadOnlyList<Dictionary<string, string>> rows)
    {
        if (rows.Count == 0) return FileKind.Unknown;
        if (ViettelPostMapper.IsViettelPostExport(rows)) return FileKind.ViettelPost;   // trước Shopee: cùng có cột mã đơn hàng / mã vận đơn
        if (TikTokMapper.IsTikTokExport(rows)) return FileKind.TikTok;
        var keys = rows.Take(5).SelectMany(r => r.Keys).Select(LegacyText.Key).ToList();
        // Chỉ file TikTok dùng "Nạp file Excel". File xuất từ Salework (có "Giá Salework" + "Loại đơn hoàn"/"Mã phiếu nhập hoàn") phải đi cùng
        // đường như nạp tự động từ Salework, tránh cùng một đơn bị nhận nhầm là Shopee rồi trùng với dòng Salework tự lấy.
        if (keys.Contains("giasalework") && (keys.Contains("loaidonhoan") || keys.Contains("maphieunhaphoan"))) return FileKind.TikTok;
        return keys.Any(k => k.Contains("madonhang") || k.Contains("orderid") || k.Contains("madon") || k.Contains("mavandon") || k.Contains("trackingnumber") || k.Contains("trackingid"))
            ? FileKind.Shopee : FileKind.Unknown;
    }

    /// <param name="cloud">Chế độ cloud: gửi kiện lên cloud gộp (không gộp vào máy). null = nạp vào máy như cũ.</param>
    public static FileImportResult Import(string dbPath, IReadOnlyList<(string Name, byte[] Bytes)> files, TikTokMapOptions options,
        ImportProductMode mode, DateTime now, QuanLyHangHoan.Data.Cloud.CloudImportSink? cloud = null, string cloudSource = "file")
    {
        var result = new FileImportResult();
        var byKind = new Dictionary<FileKind, List<SourceFile>> { [FileKind.TikTok] = new(), [FileKind.Shopee] = new(), [FileKind.ViettelPost] = new() };
        foreach (var (name, bytes) in files)
        {
            try
            {
                var all = SpreadsheetReader.Read(name, bytes);
                // File Viettel Post: Detect đọc cột "Người nhận"/"Địa chỉ"... nên chỉ bỏ cột cá nhân SAU khi nhận diện, và bộ đọc riêng chỉ lấy cột cần.
                var rows = ViettelPostMapper.IsViettelPostExport(all) ? all : SpreadsheetReader.DropPersonalColumns(all);
                var kind = Detect(rows);
                result.Files.Add(new FileImportItem(name, kind, rows.Count, kind == FileKind.Unknown ? "Không phải file đơn hàng (không thấy cột mã đơn / mã vận đơn)." : null));
                if (kind != FileKind.Unknown) byKind[kind].Add(new SourceFile(name, rows));
            }
            catch (Exception ex)
            {
                result.Files.Add(new FileImportItem(name, FileKind.Unknown, 0, ex.Message));
            }
        }

        if (byKind[FileKind.ViettelPost].Count > 0)
        {
            if (cloud is null)
                return new FileImportResult { Ok = false, Message = "File Viettel Post cần kết nối cloud để nạp (chưa kết nối)." }.WithFiles(result.Files);
            var mapped = new List<ImportedParcel>();
            foreach (var f in byKind[FileKind.ViettelPost])
            {
                var m = ViettelPostMapper.Map(f.Rows);
                mapped.AddRange(m.Parcels);
                result.ViettelPostNotYetDelivered += m.NotYetDelivered;
            }
            var fresh = ViettelPostMapper.ExcludeExisting(mapped, ExistingCodes(dbPath), out var existing);
            result.ViettelPostExisting = existing;
            var vr = cloud.ApplyParcels(fresh, cloudSource).Import;
            result.ViettelPost = vr;
            if (!vr.Ok) return new FileImportResult { Ok = false, Message = vr.Message, ViettelPost = vr }.WithFiles(result.Files);
        }

        foreach (var (kind, source) in new[] { (FileKind.TikTok, ImportSource.TikTok), (FileKind.Shopee, ImportSource.Shopee) })
        {
            var list = byKind[kind];
            if (list.Count == 0) continue;
            var prep = PlatformImportPrep.Prepare(list);
            var groups = prep.Groups.Select(g => (IReadOnlyList<Dictionary<string, string>>)g).ToList();
            var r = cloud is not null
                ? cloud.Apply(groups, options, mode, source, cloudSource).Import
                : TikTokImportService.ApplyGroups(dbPath, groups, options, mode, now, source);
            if (kind == FileKind.TikTok) result.TikTok = r; else result.Shopee = r;
            if (!r.Ok) return new FileImportResult { Ok = false, Message = r.Message, TikTok = result.TikTok, Shopee = result.Shopee }.WithFiles(result.Files);
        }
        return result;
    }

    /// <summary>Mọi mã đang có trong app (cả đơn đã lưu trữ / đã xóa): mã vận đơn các loại, mã quét phụ.</summary>
    private static IEnumerable<string> ExistingCodes(string dbPath)
    {
        var codes = new List<string>();
        if (!File.Exists(dbPath)) return codes;
        using var conn = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={dbPath};Mode=ReadOnly;Pooling=False");
        conn.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT track, return_track, alt_track, forward_track, tracking_codes, scan_aliases FROM orders";
        using var rd = cmd.ExecuteReader();
        while (rd.Read())
            for (var i = 0; i < rd.FieldCount; i++)
                if (!rd.IsDBNull(i))
                    codes.AddRange(rd.GetString(i).Split(new[] { ',', ';', '|', ' ', '\n', '[', ']', '"' }, StringSplitOptions.RemoveEmptyEntries));
        return codes;
    }

    private static FileImportResult WithFiles(this FileImportResult r, IEnumerable<FileImportItem> files) { r.Files.AddRange(files); return r; }
}
