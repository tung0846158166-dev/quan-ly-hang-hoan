namespace QuanLyHangHoan.Data.Cloud;

/// <summary>Video bằng chứng khiếu nại (chủ dự án 29/12/2026): mã bắt đầu "kn-video-", tối đa 40 MB, cloud giữ 60 ngày.</summary>
public static class CloudVideo
{
    public const string Prefix = "kn-video-";
    public const long MaxBytes = 40_000_000;
    public const int KeepDays = 60;

    public static bool IsVideo(string photoId) => photoId.StartsWith(Prefix, StringComparison.Ordinal);
    public static string NewId() => Prefix + Guid.NewGuid().ToString("N");

    /// <summary>Loại tệp cloud nhận; null = không phải video MP4 / MOV.</summary>
    public static string? MimeFor(string path) => Path.GetExtension(path).ToLowerInvariant() switch { ".mp4" or ".m4v" => "video/mp4", ".mov" => "video/quicktime", _ => null };

    /// <summary>Tệp mở được bằng trình xem của Windows: tên lấy từ mã video, đuôi theo nội dung (MOV của iPhone có dấu "qt").</summary>
    public static string FileName(string photoId, byte[] bytes)
    {
        var mov = bytes.Length >= 12 && bytes[4] == 'f' && bytes[5] == 't' && bytes[6] == 'y' && bytes[7] == 'p' && bytes[8] == 'q' && bytes[9] == 't';
        return string.Concat(photoId.Where(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_')) + (mov ? ".mov" : ".mp4");
    }
}
