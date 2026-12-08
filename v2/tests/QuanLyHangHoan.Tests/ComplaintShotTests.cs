using System.Windows.Media;
using System.Windows.Media.Imaging;
using QuanLyHangHoan.App.Views;

namespace QuanLyHangHoan.Tests;

/// <summary>Ảnh chụp màn hình khiếu nại (08/12/2026): luôn thành JPEG dưới giới hạn 1 MB của cloud, kể cả ảnh to/nhiễu.</summary>
public sealed class ComplaintShotTests
{
    [Fact]
    public void Large_noisy_screenshot_becomes_a_jpeg_under_the_cloud_limit()
    {
        const int w = 3840, h = 2160;
        var px = new byte[w * h * 4];
        new Random(7).NextBytes(px);   // nhiễu: khó nén nhất
        var src = BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgra32, null, px, w * 4);
        var jpeg = ComplaintShot.ToJpeg(src);
        Assert.InRange(jpeg.Length, 1, ComplaintShot.MaxBytes);
        Assert.Equal(new byte[] { 0xFF, 0xD8 }, jpeg[..2]);
    }
}
