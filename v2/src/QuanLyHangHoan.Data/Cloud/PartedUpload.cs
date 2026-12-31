namespace QuanLyHangHoan.Data.Cloud;

/// <summary>Cách cắt tệp khi gửi lên cloud (31/12/2026). Giống hệt CloudPartedUpload trên iPhone.</summary>
public static class PartedUpload
{
    /// <summary>Số kết nối cùng lúc.</summary>
    public const int Lanes = 24;
    /// <summary>Tệp nhỏ hơn mức này gửi một lần cho gọn.</summary>
    public const int Threshold = 200_000;

    /// <summary>Đủ nhỏ để ảnh cũng chia được cho mọi kết nối, đủ lớn để video 40 MB không quá 200 phần.</summary>
    public static int PartSize(long size) => (int)Math.Clamp(size / Lanes + 1, 64_000, 256_000);
}
