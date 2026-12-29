using System.IO;
using QuanLyHangHoan.Data.Cloud;

namespace QuanLyHangHoan.App.Services;

/// <summary>Tải hết ảnh, video của một đơn về thư mục riêng để kéo thả lên trang khiếu nại của sàn (chủ dự án 29/12/2026).</summary>
public static class ClaimPackage
{
    public static string DefaultRoot => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads", "Khieu nai");

    public static async Task<(string Folder, int Photos, int Videos, int Failed)> SaveAsync(IPhotoProvider provider, string parcelId, string orderCode, string mainPhotoId, string root)
    {
        var ids = (await provider.ListPhotoIdsAsync(parcelId)).ToList();
        if (mainPhotoId.Length > 0 && !ids.Contains(mainPhotoId)) ids.Add(mainPhotoId);
        var name = string.Concat((orderCode.Length > 0 ? orderCode : parcelId).Select(c => char.IsLetterOrDigit(c) || c is '-' or '_' ? c : '_'));
        var folder = Path.Combine(root, name);
        int photos = 0, videos = 0, failed = 0;
        if (ids.Count == 0) return (folder, 0, 0, 0);
        Directory.CreateDirectory(folder);
        foreach (var id in ids)
        {
            // tên tệp lấy từ mã ảnh nên tải lại thì ghi đè đúng tệp đó, không sinh bản trùng
            var file = string.Concat(id.Where(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_'));
            if (CloudVideo.IsVideo(id))
            {
                var (path, _) = await provider.DownloadVideoAsync(id);
                if (path is null) { failed++; continue; }
                File.Copy(path, Path.Combine(folder, "video-" + file + Path.GetExtension(path)), overwrite: true);
                videos++;
            }
            else
            {
                var data = await provider.GetPhotoAsync(id);
                if (data?.Bytes is not { Length: > 0 } bytes) { failed++; continue; }
                var ext = data.Mime switch { "image/png" => ".png", "image/webp" => ".webp", _ => ".jpg" };
                await File.WriteAllBytesAsync(Path.Combine(folder, "anh-" + file + ext), bytes);
                photos++;
            }
        }
        return (folder, photos, videos, failed);
    }
}
