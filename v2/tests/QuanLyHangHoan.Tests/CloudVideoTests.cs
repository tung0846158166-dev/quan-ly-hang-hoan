using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using QuanLyHangHoan.App.Services;
using QuanLyHangHoan.App.ViewModels;
using QuanLyHangHoan.Core.Models;
using QuanLyHangHoan.Data;
using QuanLyHangHoan.Data.Cloud;

namespace QuanLyHangHoan.Tests;

/// <summary>Video khiếu nại trên máy tính (chủ dự án 29/12/2026). Dữ liệu GIẢ.</summary>
public sealed class CloudVideoTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("qlhh-video-").FullName;
    public void Dispose() { try { Directory.Delete(_dir, true); } catch (IOException) { } }

    private sealed class Handler(Func<HttpRequestMessage, (HttpStatusCode, byte[])> reply) : HttpMessageHandler
    {
        public readonly List<string> Seen = new();
        public long Sent;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken ct)
        {
            Seen.Add(r.Method + " " + r.RequestUri!.PathAndQuery);
            if (r.Content is not null) { Assert.NotNull(r.Content.Headers.ContentLength); Sent = (await r.Content.ReadAsByteArrayAsync(ct)).Length; }
            var (code, body) = reply(r);
            return new HttpResponseMessage(code) { Content = new ByteArrayContent(body) };
        }
    }

    private static CloudApi Api(Handler h) => new(new HttpClient(h), "https://x.workers.dev", "tok");

    [Theory]
    [InlineData("a.MP4", "video/mp4")]
    [InlineData("a.mov", "video/quicktime")]
    [InlineData("a.avi", null)]
    public void Only_mp4_and_mov_are_accepted(string path, string? mime) => Assert.Equal(mime, CloudVideo.MimeFor(path));

    [Fact]
    public async Task Video_file_is_sent_as_complaint_evidence_with_its_length()
    {
        var file = Path.Combine(_dir, "a.mp4");
        File.WriteAllBytes(file, new byte[1234]);
        var h = new Handler(_ => (HttpStatusCode.OK, "{}"u8.ToArray()));
        await Api(h).PutVideoAsync("kn-video-1", "p1", file);
        Assert.Equal("PUT /v1/photos/kn-video-1?parcelId=p1&mime=video%2Fmp4&purpose=complaint", Assert.Single(h.Seen));
        Assert.Equal(1234, h.Sent);
    }

    [Fact]
    public async Task Parcel_list_asks_for_videos_and_a_video_is_downloaded_once_to_a_playable_file()
    {
        var mov = new byte[] { 0, 0, 0, 20, (byte)'f', (byte)'t', (byte)'y', (byte)'p', (byte)'q', (byte)'t', 32, 32, 9 };
        var h = new Handler(r => r.RequestUri!.AbsolutePath.EndsWith("/photos/kn-video-1") ? (HttpStatusCode.OK, mov)
            : r.RequestUri.PathAndQuery.EndsWith("/parcels/p1/photos?video=1") ? (HttpStatusCode.OK, Encoding.UTF8.GetBytes("[{\"photoId\":\"kn-video-1\",\"takenAt\":5}]"))
            : (HttpStatusCode.Gone, Encoding.UTF8.GetBytes("{\"error\":{\"code\":\"expired\",\"message\":\"Video đã hết hạn lưu\"}}")));
        var api = Api(h);
        var p = new CloudPhotoProvider(Path.Combine(_dir, "x.db"), () => api) { VideoDir = _dir };
        Assert.Equal(new[] { "kn-video-1" }, await p.ListPhotoIdsAsync("p1"));
        var (path, error) = await p.DownloadVideoAsync("kn-video-1");
        Assert.Null(error);
        Assert.EndsWith("kn-video-1.mov", path);
        Assert.Equal(mov, File.ReadAllBytes(path!));
        var before = h.Seen.Count;
        Assert.Equal(path, (await p.DownloadVideoAsync("kn-video-1")).Path);
        Assert.Equal(before, h.Seen.Count);
        Assert.Equal("Video đã hết hạn lưu", (await p.DownloadVideoAsync("kn-video-2")).Error);
    }

    private sealed class Photos(params string[] ids) : IPhotoProvider
    {
        public readonly List<string> Fetched = new();
        public Task<PhotoData?> GetPhotoAsync(string photoId, CancellationToken cancellationToken = default) { lock (Fetched) Fetched.Add(photoId); return Task.FromResult<PhotoData?>(null); }
        public Task<IReadOnlyList<string>> GetMissingPhotoIdsAsync(CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<string>>(Array.Empty<string>());
        public Task<IReadOnlyList<string>> ListPhotoIdsAsync(string parcelId, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<string>>(ids);
        public Task<(string? Path, string? Error)> DownloadVideoAsync(string photoId, CancellationToken cancellationToken = default) =>
            Task.FromResult<(string?, string?)>(photoId.EndsWith("hong") ? (null, "Video đã hết hạn lưu") : (photoId + ".mp4", null));
    }

    [Fact]
    public async Task Order_detail_lists_videos_apart_from_photos_and_opens_them()
    {
        var photos = new Photos("kn-video-1", "kn-video-hong", "p_1");
        var opened = new List<string>();
        var vm = new OrderDetailViewModel(new Order { Id = "p1", OrderId = "OD1", Track = "T1" }, new DateTime(2026, 12, 29), photos) { OpenFile = opened.Add };
        await vm.LoadAsync();
        Assert.Equal("p_1", vm.MainPhotoId);
        Assert.DoesNotContain(photos.Fetched, x => CloudVideo.IsVideo(x));        // không tải video khi chỉ mở chi tiết đơn
        Assert.Equal(new[] { "▶ Video 1", "▶ Video 2" }, vm.Videos.Select(v => v.Label));
        await vm.OpenVideoAsync(vm.Videos[0]);
        Assert.Equal(new[] { "kn-video-1.mp4" }, opened);
        Assert.Equal("", vm.VideoStatusText);
        await vm.OpenVideoAsync(vm.Videos[1]);
        Assert.Single(opened);
        Assert.Equal("Video đã hết hạn lưu", vm.VideoStatusText);
    }
}
