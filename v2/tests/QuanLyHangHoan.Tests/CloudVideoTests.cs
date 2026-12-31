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

    /// <summary>Cloud giả nhận từng phần; <paramref name="dropFirst"/>: rớt mạng lần đầu của mỗi phần.</summary>
    private sealed class PartCloud(bool dropFirst = false, string? finishError = null, bool partsRefused = false) : HttpMessageHandler
    {
        public readonly SortedDictionary<int, byte[]> Parts = new();
        public readonly List<string> Finish = new();
        public int Tries, Busiest;
        private int _busy;
        private readonly HashSet<string> _seen = new();
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken ct)
        {
            var url = r.RequestUri!.PathAndQuery;
            Assert.Equal("Bearer", r.Headers.Authorization?.Scheme);
            Interlocked.Increment(ref Tries);
            var now = Interlocked.Increment(ref _busy);
            try
            {
                lock (Parts) Busiest = Math.Max(Busiest, now);
                await Task.Delay(5, ct);
                var cut = url.IndexOf("/parts/", StringComparison.Ordinal);
                if (dropFirst) lock (_seen) if (_seen.Add(url)) throw new HttpRequestException("rớt mạng");
                if (cut < 0)
                {
                    lock (Finish) Finish.Add(url);
                    return finishError is null ? new(HttpStatusCode.OK) { Content = new StringContent("{}") }
                        : new(HttpStatusCode.Conflict) { Content = new StringContent("{\"error\":{\"code\":\"conflict\",\"message\":\"" + finishError + "\"}}") };
                }
                if (partsRefused) return new(HttpStatusCode.TooManyRequests) { Content = new StringContent("{}") };
                var body = await r.Content!.ReadAsByteArrayAsync(ct);
                lock (Parts) Parts[int.Parse(url[(cut + 7)..])] = body;
                return new(HttpStatusCode.OK) { Content = new StringContent("{}") };
            }
            finally { Interlocked.Decrement(ref _busy); }
        }
        public byte[] Whole => Parts.Values.SelectMany(x => x).ToArray();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Big_video_goes_up_in_parallel_parts_and_only_dropped_parts_are_resent(bool dropFirst)
    {
        var data = new byte[10_000_001]; new Random(7).NextBytes(data);
        var file = Path.Combine(_dir, "to.mp4"); File.WriteAllBytes(file, data);
        var cloud = new PartCloud(dropFirst);
        await new CloudApi(new HttpClient(cloud), "https://x.workers.dev", "tok").PutVideoAsync("kn-video-9", "p 1", file);
        Assert.Equal(data, cloud.Whole);
        Assert.Equal(40, cloud.Parts.Count);
        Assert.Equal("/v1/photos/kn-video-9?parcelId=p%201&mime=video%2Fmp4&purpose=complaint&parts=40&size=10000001", Assert.Single(cloud.Finish));
        Assert.Equal(dropFirst ? 82 : 41, cloud.Tries);
        Assert.InRange(cloud.Busiest, 2, PartedUpload.Lanes);
    }

    [Fact]
    public async Task Big_photo_goes_up_in_parts_small_one_in_a_single_request_and_refusal_is_reported()
    {
        var data = new byte[900_000]; new Random(8).NextBytes(data);
        var cloud = new PartCloud();
        await new CloudApi(new HttpClient(cloud), "https://x.workers.dev", "tok").PutPhotoAsync("kn-1", "p1", "image/jpeg", false, data, complaint: true);
        Assert.Equal(data, cloud.Whole);
        Assert.Equal(15, cloud.Parts.Count);
        Assert.EndsWith("&purpose=complaint&parts=15&size=900000", Assert.Single(cloud.Finish));

        var small = new PartCloud();
        await new CloudApi(new HttpClient(small), "https://x.workers.dev", "tok").PutPhotoAsync("kn-2", "p1", "image/jpeg", false, new byte[1000], complaint: true);
        Assert.Empty(small.Parts); Assert.Single(small.Finish);

        var no = new PartCloud(finishError: "Đơn này chưa khiếu nại");
        var e = await Assert.ThrowsAsync<CloudApiException>(() => new CloudApi(new HttpClient(no), "https://x.workers.dev", "tok").PutPhotoAsync("kn-3", "p1", "image/jpeg", false, data, complaint: true));
        Assert.Equal("Đơn này chưa khiếu nại", e.Message);
        Assert.Single(no.Finish);          // cloud từ chối rõ ràng thì không gửi lại

        var full = new PartCloud(partsRefused: true);   // hết hạn mức giữa chừng: báo đúng lý do, không gọi ghép
        e = await Assert.ThrowsAsync<CloudApiException>(() => new CloudApi(new HttpClient(full), "https://x.workers.dev", "tok").PutPhotoAsync("kn-4", "p1", "image/jpeg", false, data, complaint: true));
        Assert.Equal("quota_exceeded", e.Code);
        Assert.Empty(full.Finish);
    }

    [Theory]
    [InlineData(200_001)]
    [InlineData(900_000)]
    [InlineData(12_000_000)]
    [InlineData(40_000_000)]
    public void Parts_stay_within_cloud_limits(long size)
    {
        var step = PartedUpload.PartSize(size);
        Assert.InRange(step, 1, 1_000_000);
        Assert.InRange((size + step - 1) / step, 2, 200);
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

    private sealed class Clip : IClipboardService { public string Text = ""; public void SetText(string text) => Text = text; }

    private sealed class Files(string video) : IPhotoProvider
    {
        public Task<PhotoData?> GetPhotoAsync(string photoId, CancellationToken cancellationToken = default) =>
            Task.FromResult(photoId == "mat" ? null : new PhotoData(photoId, "image/png", new byte[] { 1, 2 }, "cloud", false));
        public Task<IReadOnlyList<string>> GetMissingPhotoIdsAsync(CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<string>>(Array.Empty<string>());
        public Task<IReadOnlyList<string>> ListPhotoIdsAsync(string parcelId, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<string>>(new[] { "kn-1", "kn-video-1", "mat" });
        public Task<(string? Path, string? Error)> DownloadVideoAsync(string photoId, CancellationToken cancellationToken = default) => Task.FromResult<(string?, string?)>((video, null));
    }

    [Fact]
    public async Task One_button_saves_photos_and_videos_and_copies_the_text()
    {
        var video = Path.Combine(_dir, "nguon.mp4"); File.WriteAllBytes(video, new byte[] { 9 });
        var clip = new Clip(); var notes = new List<string>(); var opened = new List<string>();
        var vm = new ComplaintsViewModel(onNotify: (m, _) => notes.Add(m), clipboard: clip, photoProvider: new Files(video)) { PackageRoot = Path.Combine(_dir, "kn"), OpenFolder = opened.Add };
        var o = new Order { Id = "p1", OrderId = "OD/1", Track = "T1", Platform = "Shopee", Status = "Chưa trả", ComplaintStatus = "Đang xử lý", PhotoId = "nhan" };
        vm.LoadOrders(new[] { o }, Array.Empty<Order>(), new DateTime(2026, 12, 29));
        for (var i = 0; i < 2; i++) await vm.PrepareClaimAsync(vm.VisibleRows[0]);   // bấm lại không sinh tệp trùng
        var folder = Path.Combine(_dir, "kn", "OD_1");
        Assert.Equal(new[] { "anh-kn-1.png", "anh-nhan.png", "video-kn-video-1.mp4" }, Directory.GetFiles(folder).Select(Path.GetFileName).Order());
        Assert.Equal(new[] { folder, folder }, opened);
        Assert.StartsWith("Đơn OD/1 (mã hoàn T1): ", clip.Text);
        Assert.Contains("2 ảnh, 1 video", notes[^1]); Assert.Contains("Còn 1 tệp", notes[^1]);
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
