using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using QuanLyHangHoan.App.Views;
using QuanLyHangHoan.Core.Models;

namespace QuanLyHangHoan.Tests.UiTests;

/// <summary>02/01/2027: hộp lý do khiếu nại có hàng nút chọn nhanh.</summary>
public sealed class T042QuickClaimReasonUiTests
{
    [Fact]
    public void Tapping_a_reason_fills_the_box_and_switching_keeps_typed_words() => WpfTestHost.Run(() =>
    {
        var win = new EditNoteWindow("⚖️ Lý do khiếu nại", "Mã đơn: DONTHU1  •  MVĐ: VDTHU1", "Chọn nhanh, cần thì ghi thêm:", ClaimReasons.Refunded, ClaimReasons.ForClaim(received: false));
        win.Show();
        try
        {
            WpfTestHost.PumpDispatcher(win);
            var panel = (WrapPanel)win.FindName("ChipPanel");
            var chips = panel.Children.OfType<ToggleButton>().ToList();
            Assert.Equal(9, chips.Count);
            Assert.Equal(ClaimReasons.Refunded, Assert.Single(chips, c => c.IsChecked == true).Content);
            if (Environment.GetEnvironmentVariable("QLHH_SHOT_DIR") is { Length: > 0 } dir) WpfTestHost.SaveWindowPng(win, Path.Combine(dir, "ly-do-khieu-nai.png"));

            void Tap(string name) => chips.Single(c => (string)c.Content == name).RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            Tap("Rách");
            Assert.Equal("Rách", win.EditedText);
            ((TextBox)win.FindName("NoteInput")).Text = "Rách: ở tay áo";
            Tap("Bẩn");
            Assert.Equal("Bẩn: ở tay áo", win.EditedText);
            Assert.Equal("Bẩn", Assert.Single(chips, c => c.IsChecked == true).Content);
            Tap("Bẩn");
            Assert.Equal("ở tay áo", win.EditedText);
            Assert.DoesNotContain(chips, c => c.IsChecked == true);
        }
        finally { win.Close(); }

        // các hộp ghi chú khác không có nút
        var note = new EditNoteWindow("Ghi chú", "", "Ghi chú:", "");
        Assert.Equal(Visibility.Collapsed, ((WrapPanel)note.FindName("ChipPanel")).Visibility);
        note.Close();
    });
}
