using QuanLyHangHoan.App.Services;

namespace QuanLyHangHoan.Tests;

public sealed class UpdateServiceTests
{
    private const string Json = """
    [
      {"tag_name":"ios-v2-build-86","draft":false,"assets":[{"name":"a.ipa","browser_download_url":"https://x/a.ipa"}]},
      {"tag_name":"pc-v2-2.3.0","draft":true,"assets":[{"name":"QuanLyHangHoan-v2-2.3.0-may-chinh-setup.exe","browser_download_url":"https://x/draft"}]},
      {"tag_name":"pc-v2-2.2.1","draft":false,"body":"Sửa lỗi","assets":[
         {"name":"QuanLyHangHoan-v2-2.2.1-may-chinh-setup.exe","browser_download_url":"https://x/chinh"},
         {"name":"QuanLyHangHoan-v2-2.2.1-may-phu-setup.exe","browser_download_url":"https://x/phu"}]},
      {"tag_name":"pc-v2-2.2.0","draft":false,"assets":[{"name":"QuanLyHangHoan-v2-2.2.0-may-chinh-setup.exe","browser_download_url":"https://x/old"}]}
    ]
    """;

    [Fact]
    public void Picks_newest_published_pc_release_for_the_right_edition()
    {
        var u = UpdateService.PickLatest(Json, new Version(2, 2, 0), "may-chinh");
        Assert.NotNull(u);
        Assert.Equal(new Version(2, 2, 1), u!.Version);
        Assert.Equal("https://x/chinh", u.DownloadUrl);
        Assert.Equal("https://x/phu", UpdateService.PickLatest(Json, new Version(2, 2, 0), "may-phu")!.DownloadUrl);
    }

    [Fact]
    public void No_update_when_already_latest()
        => Assert.Null(UpdateService.PickLatest(Json, new Version(2, 2, 1), "may-chinh"));

    [Fact]
    public void Latest_page_address_is_enough_when_the_api_is_rate_limited()
    {
        var page = new Uri("https://github.com/tung0846158166-dev/quan-ly-hang-hoan/releases/tag/pc-v2-2.8.3");
        var u = UpdateService.FromLatestPage(page, new Version(2, 8, 2), "may-phu");
        Assert.Equal(new Version(2, 8, 3), u!.Version);
        Assert.Equal("https://github.com/tung0846158166-dev/quan-ly-hang-hoan/releases/download/pc-v2-2.8.3/QuanLyHangHoan-v2-2.8.3-may-phu-setup.exe", u.DownloadUrl);
        Assert.Null(UpdateService.FromLatestPage(page, new Version(2, 8, 3), "may-phu"));
        Assert.Null(UpdateService.FromLatestPage(new Uri("https://github.com/x/y/releases/tag/ios-v2-build-9"), new Version(2, 8, 2), "may-phu"));
        Assert.Null(UpdateService.FromLatestPage(null, new Version(2, 8, 2), "may-phu"));
    }
}
