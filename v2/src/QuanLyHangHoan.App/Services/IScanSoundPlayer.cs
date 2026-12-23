using System.Media;

namespace QuanLyHangHoan.App.Services;

public interface IScanSoundPlayer
{
    void PlaySuccess();
    void PlayError();

    /// <summary>Kiện đã nhận / quét trùng. Mặc định dùng tiếng lỗi để các bộ phát cũ vẫn chạy.</summary>
    void PlayDuplicate() => PlayError();

    /// <summary>Nhiều kiện khớp, cần kiểm tra thủ công. Mặc định dùng tiếng lỗi.</summary>
    void PlayAmbiguous() => PlayError();
}

public sealed class SystemScanSoundPlayer : IScanSoundPlayer
{
    public void PlaySuccess() => SystemSounds.Asterisk.Play();
    public void PlayError() => SystemSounds.Hand.Play();

    // Bíp theo nhịp riêng để phân biệt bằng tai khi bắn súng liên tục, không phụ thuộc bộ âm thanh hệ thống của Windows.
    public void PlayDuplicate() => Pattern(new[] { (880, 150), (880, 150) }, SystemSounds.Exclamation);
    public void PlayAmbiguous() => Pattern(new[] { (660, 130), (660, 130), (660, 130) }, SystemSounds.Exclamation);

    private static void Pattern((int Hz, int Ms)[] beeps, SystemSound fallback)
    {
        Task.Run(() =>
        {
            try
            {
                foreach (var (hz, ms) in beeps)
                {
                    Console.Beep(hz, ms);
                    Thread.Sleep(70);
                }
            }
            catch
            {
                fallback.Play();   // máy không có thiết bị bíp: dùng âm hệ thống
            }
        });
    }
}

public sealed class NoOpScanSoundPlayer : IScanSoundPlayer
{
    public void PlaySuccess() { }
    public void PlayError() { }
    public void PlayDuplicate() { }
    public void PlayAmbiguous() { }
}
