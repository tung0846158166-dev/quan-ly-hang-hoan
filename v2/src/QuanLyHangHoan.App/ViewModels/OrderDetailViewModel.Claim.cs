using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using QuanLyHangHoan.App.Services;
using QuanLyHangHoan.Core.Alerts;
using QuanLyHangHoan.Core.Models;

namespace QuanLyHangHoan.App.ViewModels;

/// <summary>Nội dung khiếu nại soạn sẵn ngay trong chi tiết đơn (chủ dự án 31/12/2026), cùng điều kiện và câu chữ với iPhone.</summary>
public sealed partial class OrderDetailViewModel
{
    /// <summary>Rỗng khi đơn không có gì để khiếu nại (thẻ tự ẩn).</summary>
    public string ClaimText { get; private set; } = "";
    public bool HasClaimText => ClaimText.Length > 0;
    /// <summary>"Hạn khiếu nại: Còn 9 giờ"; rỗng khi đã khiếu nại hoặc chưa rõ giờ hàng về.</summary>
    public string ClaimLeftText { get; private set; } = "";
    /// <summary>Kiện TikTok khách trả đang ở bước nào (01/01/2027); rỗng thì ẩn.</summary>
    public string ProgressText { get; private set; } = "";
    public bool ProgressUrgent { get; private set; }
    [ObservableProperty] private string _claimResultText = "";

    private void InitClaim(DateTime now)
    {
        var arrived = AlertThresholds.AlertAnchor(_order);
        var pending = AlertThresholds.IsOrderPending(_order.Status);
        var due = ClaimWindow.DueOf(pending, AlertThresholds.IsCancelledOrder(_order), OffPlatform.Is(_order), _order.ComplaintStatus.Length > 0, arrived, _order.Progress, now);
        if (due is { } until) ClaimLeftText = _order.Progress.ClaimTo is null ? "Hạn khiếu nại (2 ngày từ lúc hàng về): " + ClaimWindow.LeftUntil(until, now)
            : $"Hạn khiếu nại: {ReturnProgress.DueText(until, now)}. Hạn đúng xem trên Seller Center.";
        (ProgressText, ProgressUrgent) = _order.Progress.Describe(pending, AlertThresholds.TryParseVietnamDateTime(_order.RecvDate), _order.ComplaintStatus.Length > 0, now);
        if (due is not null || _order.ComplaintStatus.Length > 0 || _order.Defect.Length > 0) ClaimText = ComplaintsViewModel.DraftText(_order);
    }

    [RelayCommand]
    public void CopyClaim()
    {
        if (!HasClaimText || _clipboardService is null) return;
        _clipboardService.SetText(ClaimText);
        ClaimResultText = "Đã chép. Dán vào ô khiếu nại trên sàn.";
    }

    /// <summary>Chép nội dung rồi tải hết ảnh, video của đơn về máy.</summary>
    [RelayCommand]
    public async Task PrepareClaimAsync()
    {
        if (!HasClaimText || _clipboardService is null) return;
        _clipboardService.SetText(ClaimText);
        ClaimResultText = "Đã chép nội dung, đang tải ảnh và video…";
        await DownloadPhotosAsync();
        ClaimResultText = "Đã chép nội dung. " + DownloadText;
    }
}
