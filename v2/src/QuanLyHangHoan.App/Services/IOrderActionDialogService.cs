using QuanLyHangHoan.Data;

namespace QuanLyHangHoan.App.Services;

public interface IOrderActionDialogService
{
    string? PromptStatus(string orderId, string tracking, string currentStatus);

    string? PromptMultilineText(string title, string subtitle, string fieldLabel, string initialValue);

    /// <summary>Lý do khiếu nại (02/01/2027): hàng nút chọn nhanh + ô ghi thêm. null = Hủy. Mặc định: chỉ ô chữ.</summary>
    string? PromptReason(string title, string subtitle, string fieldLabel, IReadOnlyList<string> options, string initialValue)
        => PromptMultilineText(title, subtitle, fieldLabel, initialValue);

    /// <summary>Khiếu nại THÀNH CÔNG (08/12/2026): lý do + ảnh chụp màn hình dán vào (JPEG). null = Hủy. Mặc định: chỉ hỏi lý do.</summary>
    (string Text, IReadOnlyList<byte[]> Images)? PromptComplaintSuccess(string title, string subtitle, string fieldLabel, IReadOnlyList<string> options)
        => PromptMultilineText(title, subtitle, fieldLabel, "") is { } t ? (t, Array.Empty<byte[]>()) : null;

    /// <summary>Thêm ảnh khiếu nại cho đơn đã khiếu nại (08/12/2026): chỉ ô dán ảnh. null = Hủy. Mặc định: không hỗ trợ.</summary>
    IReadOnlyList<byte[]>? PromptComplaintPhotos(string title, string subtitle) => null;

    (bool IsWatchlist, string Reason)? PromptWatchlist(string orderId, string tracking, bool currentWatchlist, string currentReason);

    bool ConfirmDeleteSingle(string tracking, string orderId, string fromTable);

    bool ConfirmBulkAction(string title, int count, string detail);

    void ShowHistory(string orderId, string tracking, IReadOnlyList<HistoryEntry> entries);
}
