namespace QuanLyHangHoan.Core.Stock;

/// <summary>
/// Mã vạch Interleaved 2 of 5 (chỉ chữ số, số chữ số chẵn). Dùng số chứ không dùng mã phụ: máy quét gõ như bàn phím,
/// chữ sẽ bị bộ gõ tiếng Việt biến đổi và mã có dấu không in được.
/// </summary>
public static class Barcode
{
    private static readonly string[] Digits = ["nnwwn", "wnnnw", "nwnnw", "wwnnn", "nnwnw", "wnwnn", "nwwnn", "nnnww", "wnnwn", "nwnwn"];

    /// <summary>Bề rộng các vạch, xen kẽ đen / trắng, bắt đầu bằng đen. Hẹp = 1, rộng = 3.</summary>
    public static IReadOnlyList<int> Itf(string digits)
    {
        if (digits.Length == 0 || digits.Length % 2 != 0 || !digits.All(char.IsAsciiDigit)) throw new ArgumentException("Cần số chữ số chẵn.", nameof(digits));
        var widths = new List<int> { 1, 1, 1, 1 };
        for (var i = 0; i < digits.Length; i += 2)
            for (var k = 0; k < 5; k++)
            {
                widths.Add(Digits[digits[i] - '0'][k] == 'w' ? 3 : 1);        // chữ số thứ nhất nằm ở vạch đen
                widths.Add(Digits[digits[i + 1] - '0'][k] == 'w' ? 3 : 1);    // chữ số thứ hai nằm ở khoảng trắng
            }
        widths.AddRange([3, 1, 1]);
        return widths;
    }
}
