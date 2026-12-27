namespace QuanLyHangHoan.App.Services;

/// <summary>Khi nào cần nhắc lấy lại Salework sau một lượt hỏng (tách riêng để test).</summary>
public static class SaleworkRetryReminder
{
    public static bool IsDue(bool lastOk, string note, long lastTicks, DateTime now)
    {
        if (lastOk || lastTicks <= 0) return false;
        note ??= "";
        if (note.Contains("Đã dừng", StringComparison.OrdinalIgnoreCase)) return false;   // người dùng tự đóng cửa sổ
        var at = new DateTime(lastTicks);
        if (now - at < TimeSpan.FromMinutes(30) || now - at > TimeSpan.FromDays(3)) return false;
        // hết hạn mức: cloud mở lại 07:00, nhắc trước đó chỉ làm lượt sau hỏng tiếp
        if (note.Contains("07:00", StringComparison.Ordinal))
        {
            var open = at.TimeOfDay < TimeSpan.FromHours(7) ? at.Date.AddHours(7) : at.Date.AddDays(1).AddHours(7);
            return now >= open.AddMinutes(5);
        }
        return true;
    }
}
