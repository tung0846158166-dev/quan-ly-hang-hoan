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
}
