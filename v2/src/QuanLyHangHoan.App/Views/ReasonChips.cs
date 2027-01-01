using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using QuanLyHangHoan.Core.Models;

namespace QuanLyHangHoan.App.Views;

/// <summary>Hàng nút chọn nhanh lý do khiếu nại phía trên ô chữ (02/01/2027).</summary>
internal static class ReasonChips
{
    public static void Fill(WrapPanel panel, TextBox input, IReadOnlyList<string>? options)
    {
        if (options is not { Count: > 0 }) return;
        panel.Visibility = Visibility.Visible;
        foreach (var option in options)
        {
            var chip = new ToggleButton { Content = option, Margin = new Thickness(0, 0, 6, 6), Padding = new Thickness(12, 6, 12, 6), FontSize = 12.5, FontWeight = FontWeights.SemiBold, Cursor = System.Windows.Input.Cursors.Hand, Template = Shape() };
            chip.Click += (_, _) =>
            {
                input.Text = ClaimReasons.Pick(input.Text, option, options);
                input.CaretIndex = input.Text.Length;
                input.Focus();
                Paint();
            };
            panel.Children.Add(chip);
        }
        input.TextChanged += (_, _) => Paint();
        Paint();

        void Paint()
        {
            var now = ClaimReasons.Split(input.Text, options).Reason;
            foreach (var c in panel.Children.OfType<ToggleButton>())
            {
                var on = (string)c.Content == now;
                c.IsChecked = on;
                c.SetResourceReference(Control.BackgroundProperty, on ? "PrimaryBtnBgBrush" : "PillBgBrush");
                c.SetResourceReference(Control.BorderBrushProperty, on ? "PrimaryBtnBgBrush" : "PillBorderBrush");
                if (on) c.Foreground = System.Windows.Media.Brushes.White; else c.SetResourceReference(Control.ForegroundProperty, "PillFgBrush");
            }
        }
    }

    private static ControlTemplate Shape()
    {
        var border = new FrameworkElementFactory(typeof(Border));
        border.SetValue(Border.CornerRadiusProperty, new CornerRadius(14));
        border.SetValue(Border.BorderThicknessProperty, new Thickness(1));
        border.SetBinding(Border.BackgroundProperty, new System.Windows.Data.Binding("Background") { RelativeSource = System.Windows.Data.RelativeSource.TemplatedParent });
        border.SetBinding(Border.BorderBrushProperty, new System.Windows.Data.Binding("BorderBrush") { RelativeSource = System.Windows.Data.RelativeSource.TemplatedParent });
        border.SetBinding(Border.PaddingProperty, new System.Windows.Data.Binding("Padding") { RelativeSource = System.Windows.Data.RelativeSource.TemplatedParent });
        border.AppendChild(new FrameworkElementFactory(typeof(ContentPresenter)));
        return new ControlTemplate(typeof(ToggleButton)) { VisualTree = border };
    }
}
