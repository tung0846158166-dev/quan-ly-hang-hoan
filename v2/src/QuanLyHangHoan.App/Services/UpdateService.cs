using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Text.Json;

namespace QuanLyHangHoan.App.Services;

/// <summary>Một bản cập nhật máy tính đã phát hành trên GitHub (tag "pc-v2-x.y.z").</summary>
public sealed record AppUpdate(Version Version, string DownloadUrl, string Notes);

/// <summary>
/// Tự cập nhật bản máy tính (29/11/2026): hỏi GitHub Releases (công khai, không cần đăng nhập) xem có tag "pc-v2-x.y.z" mới hơn bản đang chạy không,
/// tải bộ cài đúng loại máy (chính / phụ) rồi chạy cài lặng lẽ; bộ cài đóng app, ghi đè tệp, GIỮ NGUYÊN dữ liệu, tự mở lại app.
/// </summary>
public static class UpdateService
{
    public const string ReleasesApi = "https://api.github.com/repos/tung0846158166-dev/quan-ly-hang-hoan/releases?per_page=100";
    /// <summary>Bản phát hành chính thức mới nhất (bản iPhone tự dựng là bản thử nên không lấn mất bản máy tính).</summary>
    public const string LatestApi = "https://api.github.com/repos/tung0846158166-dev/quan-ly-hang-hoan/releases/latest";
    /// <summary>Trang công khai, tự chuyển tới bản chính thức mới nhất; không tính vào hạn mức 60 lượt hỏi mỗi giờ của API.</summary>
    public const string LatestPage = "https://github.com/tung0846158166-dev/quan-ly-hang-hoan/releases/latest";
    public const string TagPrefix = "pc-v2-";

    /// <summary>Phiên bản đang chạy; null = bản chạy thử từ mã nguồn (không tự cập nhật).</summary>
    public static Version? CurrentVersion()
    {
        var v = typeof(UpdateService).Assembly.GetName().Version;
        return v is null || (v.Major <= 1 && v.Minor == 0) ? null : new Version(v.Major, v.Minor, Math.Max(0, v.Build));
    }

    public static string EditionTag => AppEdition.IsSecondary ? "may-phu" : "may-chinh";

    /// <summary>Chọn bản mới nhất hợp lệ trong JSON danh sách release (thuần, có test).</summary>
    public static AppUpdate? PickLatest(string releasesJson, Version current, string editionTag)
    {
        using var doc = JsonDocument.Parse(releasesJson);
        AppUpdate? best = null;
        foreach (var r in doc.RootElement.EnumerateArray())
        {
            if (r.TryGetProperty("draft", out var d) && d.GetBoolean()) continue;
            var tag = r.TryGetProperty("tag_name", out var t) ? t.GetString() ?? "" : "";
            if (!tag.StartsWith(TagPrefix, StringComparison.OrdinalIgnoreCase)) continue;
            if (!Version.TryParse(tag[TagPrefix.Length..], out var v) || v <= current) continue;
            if (best is not null && v <= best.Version) continue;
            string? url = null;
            if (r.TryGetProperty("assets", out var assets))
                foreach (var a in assets.EnumerateArray())
                {
                    var name = a.GetProperty("name").GetString() ?? "";
                    if (name.EndsWith($"-{editionTag}-setup.exe", StringComparison.OrdinalIgnoreCase)) { url = a.GetProperty("browser_download_url").GetString(); break; }
                }
            if (url is null) continue;
            var notes = r.TryGetProperty("body", out var b) ? b.GetString() ?? "" : "";
            best = new AppUpdate(v, url, notes.Length > 600 ? notes[..600] + "…" : notes);
        }
        return best;
    }

    /// <summary>Bản mới suy từ địa chỉ trang ".../releases/tag/pc-v2-x.y.z" (29/12/2026: API hết lượt hỏi thì máy tính không biết có bản mới).</summary>
    public static AppUpdate? FromLatestPage(Uri? landed, Version current, string editionTag)
    {
        const string mark = "/releases/tag/" + TagPrefix;
        var url = landed?.GetLeftPart(UriPartial.Path) ?? "";
        var at = url.IndexOf(mark, StringComparison.OrdinalIgnoreCase);
        if (at < 0 || !Version.TryParse(url[(at + mark.Length)..], out var v) || v <= current) return null;
        return new AppUpdate(v, $"{url[..at]}/releases/download/{TagPrefix}{v}/QuanLyHangHoan-v2-{v}-{editionTag}-setup.exe", "");
    }

    private static HttpClient NewClient()
    {
        var http = new HttpClient { Timeout = TimeSpan.FromMinutes(10) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("qlhh-pc-updater");
        return http;
    }

    public static async Task<AppUpdate?> CheckAsync(CancellationToken ct = default)
    {
        var cur = CurrentVersion();
        if (cur is null) return null;
        using var http = NewClient();
        AppUpdate? best = null;
        try { best = PickLatest("[" + await http.GetStringAsync(LatestApi, ct) + "]", cur, EditionTag); } catch (HttpRequestException) { }
        AppUpdate? fromList;
        try { fromList = PickLatest(await http.GetStringAsync(ReleasesApi, ct), cur, EditionTag); }
        catch (HttpRequestException)
        {
            if (best is not null) return best;
            using var page = await http.GetAsync(LatestPage, HttpCompletionOption.ResponseHeadersRead, ct);
            return FromLatestPage(page.RequestMessage?.RequestUri, cur, EditionTag);
        }
        return fromList is not null && (best is null || fromList.Version > best.Version) ? fromList : best;
    }

    /// <summary>Tải bộ cài về thư mục tạm rồi chạy cài lặng lẽ. Trả về true nếu đã khởi chạy bộ cài (app nên thoát ngay sau đó).</summary>
    public static async Task<bool> DownloadAndRunAsync(AppUpdate u, CancellationToken ct = default)
    {
        var dir = Path.Combine(Path.GetTempPath(), "QuanLyHangHoan-update");
        Directory.CreateDirectory(dir);
        var file = Path.Combine(dir, $"QuanLyHangHoan-{u.Version}-{EditionTag}-setup.exe");
        // 07/12/2026: bộ cài các bản cũ để lại trong thư mục tạm (~50 MB mỗi bản): xóa, chỉ giữ bản đang tải
        foreach (var old in Directory.EnumerateFiles(dir, "QuanLyHangHoan-*-setup.exe*"))
            if (!string.Equals(old, file, StringComparison.OrdinalIgnoreCase)) { try { File.Delete(old); } catch (IOException) { } catch (UnauthorizedAccessException) { } }
        using (var http = NewClient())
        {
            var bytes = await http.GetByteArrayAsync(u.DownloadUrl, ct);
            if (bytes.Length < 1_000_000) return false;   // tệp lạ / lỗi tải: không chạy
            await File.WriteAllBytesAsync(file + ".part", bytes, ct);
        }
        File.Move(file + ".part", file, overwrite: true);
        Process.Start(new ProcessStartInfo(file, "/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /CLOSEAPPLICATIONS") { UseShellExecute = true });
        return true;
    }
}
