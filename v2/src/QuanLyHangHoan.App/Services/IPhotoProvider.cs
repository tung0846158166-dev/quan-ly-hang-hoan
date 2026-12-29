using System.IO;
using QuanLyHangHoan.Data;

namespace QuanLyHangHoan.App.Services;

/// <summary>
/// Dịch vụ đọc ảnh theo yêu cầu và thống kê ảnh bị mất từ kho lưu trữ ảnh.
/// </summary>
public interface IPhotoProvider
{
    Task<PhotoData?> GetPhotoAsync(string photoId, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<string>> GetMissingPhotoIdsAsync(CancellationToken cancellationToken = default);
    /// <summary>Mã các ảnh khác của đơn (chế độ cloud: ảnh trên cloud, kể cả điện thoại chụp), mới nhất trước. Mặc định: không có.</summary>
    Task<IReadOnlyList<string>> ListPhotoIdsAsync(string parcelId, CancellationToken cancellationToken = default)
        => Task.FromResult<IReadOnlyList<string>>(Array.Empty<string>());
    /// <summary>Tải video khiếu nại về tệp tạm để mở bằng trình xem của Windows (29/12/2026).</summary>
    Task<(string? Path, string? Error)> DownloadVideoAsync(string photoId, CancellationToken cancellationToken = default)
        => Task.FromResult<(string?, string?)>((null, "Video chỉ xem được khi kết nối cloud."));
}

public sealed class SqlitePhotoProvider : IPhotoProvider
{
    private readonly string _dbPath;

    public SqlitePhotoProvider(string dbPath)
    {
        _dbPath = dbPath;
    }

    public Task<PhotoData?> GetPhotoAsync(string photoId, CancellationToken cancellationToken = default)
        => Task.Run(() => PhotoRepository.Get(_dbPath, photoId), cancellationToken);

    public Task<IReadOnlyList<string>> GetMissingPhotoIdsAsync(CancellationToken cancellationToken = default)
        => Task.Run(() => PhotoRepository.MissingIds(_dbPath), cancellationToken);
}

/// <summary>
/// Chế độ cloud: ảnh trong máy trước (dữ liệu cũ), rồi bộ nhớ đệm ảnh cloud, rồi tải từ cloud (R2) và lưu đệm.
/// Mất mạng / chưa ghép / cloud không có ảnh: trả null (màn hình báo không có ảnh), không ném lỗi.
/// </summary>
public sealed class CloudPhotoProvider : IPhotoProvider
{
    private readonly string _dbPath;
    private readonly Func<QuanLyHangHoan.Data.Cloud.CloudApi?> _api;

    public CloudPhotoProvider(string dbPath, Func<QuanLyHangHoan.Data.Cloud.CloudApi?> api)
    {
        _dbPath = dbPath;
        _api = api;
    }

    public async Task<PhotoData?> GetPhotoAsync(string photoId, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrEmpty(photoId)) return null;
        var local = await Task.Run(() => LocalOrNull(photoId) ?? QuanLyHangHoan.Data.Cloud.CloudPhotoCache.Get(_dbPath, photoId), cancellationToken).ConfigureAwait(false);
        if (local is not null) return local;
        if (_api() is not { } api) return null;
        try
        {
            var bytes = await api.GetPhotoAsync(photoId, thumb: false, cancellationToken).ConfigureAwait(false);
            if (bytes.Length == 0) return null;
            var mime = QuanLyHangHoan.Data.Cloud.CloudPhotoCache.DetectMime(bytes);
            await Task.Run(() => QuanLyHangHoan.Data.Cloud.CloudPhotoCache.Put(_dbPath, photoId, mime, bytes), cancellationToken).ConfigureAwait(false);
            return new PhotoData(photoId, mime, bytes, "cloud", false);
        }
        catch (QuanLyHangHoan.Data.Cloud.CloudApiException) { return null; }
        catch (System.Net.Http.HttpRequestException) { return null; }
        catch (TaskCanceledException) when (!cancellationToken.IsCancellationRequested) { return null; }   // hết giờ chờ
    }

    /// <summary>Thư mục tạm chứa video đã tải; tệp cũ hơn 7 ngày tự xóa.</summary>
    public string VideoDir { get; init; } = Path.Combine(Path.GetTempPath(), "QuanLyHangHoan-video");

    public async Task<(string? Path, string? Error)> DownloadVideoAsync(string photoId, CancellationToken cancellationToken = default)
    {
        if (_api() is not { } api) return (null, "Mất kết nối cloud: chưa mở được video.");
        try
        {
            Directory.CreateDirectory(VideoDir);
            foreach (var f in Directory.EnumerateFiles(VideoDir, QuanLyHangHoan.Data.Cloud.CloudVideo.Prefix + "*").ToList())
            {
                if (Path.GetFileNameWithoutExtension(f) == photoId) return (f, null);
                if (File.GetLastWriteTimeUtc(f) < DateTime.UtcNow.AddDays(-7)) { try { File.Delete(f); } catch (IOException) { /* đang mở: để lần sau */ } }
            }
            var bytes = await api.GetVideoAsync(photoId, cancellationToken).ConfigureAwait(false);
            var path = Path.Combine(VideoDir, QuanLyHangHoan.Data.Cloud.CloudVideo.FileName(photoId, bytes));
            var part = Path.Combine(VideoDir, "tai-" + Guid.NewGuid().ToString("N"));
            await File.WriteAllBytesAsync(part, bytes, cancellationToken).ConfigureAwait(false);
            File.Move(part, path, overwrite: true);
            return (path, null);
        }
        catch (QuanLyHangHoan.Data.Cloud.CloudApiException e) { return (null, e.Message); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return (null, "Không ghi được video vào máy: " + e.Message); }
    }

    public async Task<IReadOnlyList<string>> ListPhotoIdsAsync(string parcelId, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrEmpty(parcelId) || _api() is not { } api) return Array.Empty<string>();
        try { return await api.ParcelPhotoIdsAsync(parcelId, cancellationToken).ConfigureAwait(false); }
        catch (QuanLyHangHoan.Data.Cloud.CloudApiException) { return Array.Empty<string>(); }
        catch (System.Net.Http.HttpRequestException) { return Array.Empty<string>(); }
        catch (TaskCanceledException) when (!cancellationToken.IsCancellationRequested) { return Array.Empty<string>(); }
    }

    /// <summary>Ảnh gốc trong máy; máy mới chưa có bảng ảnh gốc thì coi như không có.</summary>
    private PhotoData? LocalOrNull(string photoId)
    {
        try { return PhotoRepository.Get(_dbPath, photoId); }
        catch (Microsoft.Data.Sqlite.SqliteException) { return null; }
    }

    public Task<IReadOnlyList<string>> GetMissingPhotoIdsAsync(CancellationToken cancellationToken = default)
        => Task.Run(() => { try { return PhotoRepository.MissingIds(_dbPath); } catch (Microsoft.Data.Sqlite.SqliteException) { return (IReadOnlyList<string>)Array.Empty<string>(); } }, cancellationToken);
}

public sealed class NoOpPhotoProvider : IPhotoProvider
{
    public Task<PhotoData?> GetPhotoAsync(string photoId, CancellationToken cancellationToken = default)
        => Task.FromResult<PhotoData?>(null);

    public Task<IReadOnlyList<string>> GetMissingPhotoIdsAsync(CancellationToken cancellationToken = default)
        => Task.FromResult<IReadOnlyList<string>>(Array.Empty<string>());
}
