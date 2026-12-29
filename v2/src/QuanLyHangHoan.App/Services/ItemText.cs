namespace QuanLyHangHoan.App.Services;

/// <summary>Tên + màu + size của một món, đúng chữ người dùng thấy.</summary>
public sealed record ItemText(string Product, string Color, string Size)
{
    /// <summary>Bỏ khoảng trắng thừa (cloud cũng làm y vậy).</summary>
    public ItemText Cleaned() => new(Clean(Product), Clean(Color), Clean(Size));
    private static string Clean(string? s) => string.Join(' ', (s ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    /// <summary>Tên tạm của đơn chưa rõ hàng, không phải tên thật.</summary>
    public static bool IsPlaceholder(string? product) => string.IsNullOrWhiteSpace(product) || product.TrimStart().StartsWith("Chưa rõ sản phẩm", StringComparison.OrdinalIgnoreCase);
}
