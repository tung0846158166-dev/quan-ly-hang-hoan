namespace QuanLyHangHoan.App.Services;

/// <summary>
/// Tìm NHIỀU mã một lúc (30/11/2026): "abc123 bca456, cab789" hoặc dán cột mã từ Excel (mỗi dòng một mã).
/// Chỉ coi là tìm nhiều mã khi có từ 2 cụm trở lên VÀ cụm nào cũng giống mã (từ 6 ký tự, có chữ số),
/// để tìm chữ bình thường như "áo thun đen" vẫn là tìm một cụm như cũ.
/// </summary>
public static class MultiCodeQuery
{
    private static readonly char[] Separators = [' ', ',', ';', '\t', '\r', '\n', '|'];

    /// <summary>Danh sách mã (không trùng) nếu là tìm nhiều mã; null nếu là tìm một cụm bình thường.</summary>
    public static IReadOnlyList<string>? Split(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var parts = text.Split(Separators, StringSplitOptions.RemoveEmptyEntries)
            .Select(p => p.Trim())
            .Where(p => p.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (parts.Count < 2) return null;
        return parts.All(p => p.Length >= 6 && p.Any(char.IsDigit)) ? parts : null;
    }
}
