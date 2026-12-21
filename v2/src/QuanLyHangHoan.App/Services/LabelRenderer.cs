using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Shapes;
using QRCoder;

namespace QuanLyHangHoan.App.Services;

/// <summary>Nội dung một tem. ShelfLabel: mẫu / màu / size / mã kệ. BagLabel: số bao / vị trí / hàng trong bao.</summary>
public abstract record StockLabel(string QrText);

public sealed record ShelfLabel(string Code, string Model, string Color, string Size) : StockLabel("QLK:K:" + Code)
{
    /// <summary>Số in dưới mã vạch của kệ: "K-07" -> "900007".</summary>
    public static string Number(string code) => "9" + code[2..].PadLeft(5, '0');
}

public sealed record BagLabel(int No, string Location, DateTime At, IReadOnlyList<(string Name, int Qty)> Lines) : StockLabel("QLK:B:" + No.ToString(CultureInfo.InvariantCulture));

/// <summary>Vẽ và in tem khổ 100 x 150 mm (mỗi tờ một tem, đen trắng).</summary>
public static class LabelRenderer
{
    public const double Width = 100 / 25.4 * 96, Height = 150 / 25.4 * 96;
    private const int BagRows = 7;

    public static FrameworkElement Render(StockLabel label)
    {
        var root = new DockPanel { Margin = new Thickness(18), LastChildFill = true };
        if (label is ShelfLabel s)
        {
            var bottom = Pair(Caption("Size", s.Size.Length == 0 ? "—" : s.Size, 76, HorizontalAlignment.Left), Caption("Kệ", s.Code, 48, HorizontalAlignment.Right));
            DockPanel.SetDock(bottom, Dock.Bottom); root.Children.Add(bottom);
            var top = new StackPanel();
            top.Children.Add(Fit(Text(s.Model, 52, FontWeights.ExtraBold), 340));
            top.Children.Add(Fit(Text(s.Color, 28, FontWeights.Normal), 340));
            DockPanel.SetDock(top, Dock.Top); root.Children.Add(top);
            var number = ShelfLabel.Number(s.Code);
            var code = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            code.Children.Add(Qr(s.QrText, 190));
            var bars = Bars(number);
            bars.Margin = new Thickness(0, 8, 0, 0);
            code.Children.Add(bars);
            code.Children.Add(Text(number, 18, FontWeights.Bold));
            root.Children.Add(code);
        }
        else if (label is BagLabel b)
        {
            var head = Pair(Fit(Text($"BAO {b.No}", 50, FontWeights.ExtraBold), 220), Caption("Vị trí", b.Location, 38, HorizontalAlignment.Right, 115));
            DockPanel.SetDock(head, Dock.Top); root.Children.Add(head);
            var foot = Pair(Text($"Nhập {b.At:dd/MM/yyyy}", 16, FontWeights.Normal), Text($"Tổng {b.Lines.Sum(l => l.Qty)} cái", 18, FontWeights.Bold));
            DockPanel.SetDock(foot, Dock.Bottom); root.Children.Add(foot);
            var qr = Qr(b.QrText, 200);
            qr.Margin = new Thickness(0, 10, 0, 10);
            DockPanel.SetDock(qr, Dock.Top); root.Children.Add(qr);
            var list = new StackPanel();
            var shown = b.Lines.Count > BagRows ? BagRows - 1 : b.Lines.Count;
            foreach (var (name, qty) in b.Lines.Take(shown)) list.Children.Add(Line(name, qty.ToString(CultureInfo.InvariantCulture)));
            if (shown < b.Lines.Count) list.Children.Add(Line($"… còn {b.Lines.Count - shown} loại nữa, quét mã để xem", ""));
            root.Children.Add(list);
        }
        var page = new Border { Width = Width, Height = Height, Background = Brushes.White, Child = root };
        TextElement.SetFontFamily(page, new FontFamily("Segoe UI"));
        return page;
    }

    public static FixedDocument Document(IReadOnlyList<StockLabel> labels)
    {
        var doc = new FixedDocument();
        doc.DocumentPaginator.PageSize = new Size(Width, Height);
        foreach (var label in labels)
        {
            var page = new FixedPage { Width = Width, Height = Height };
            page.Children.Add(Render(label));
            var content = new PageContent();
            ((IAddChild)content).AddChild(page);
            doc.Pages.Add(content);
        }
        return doc;
    }

    /// <summary>Mở hộp thoại in của Windows (chọn máy in tem). false = người dùng đóng hộp thoại.</summary>
    public static bool Print(IReadOnlyList<StockLabel> labels)
    {
        var dialog = new PrintDialog();
        if (dialog.ShowDialog() != true) return false;
        dialog.PrintTicket.PageMediaSize = new System.Printing.PageMediaSize(Width, Height);
        dialog.PrintDocument(Document(labels).DocumentPaginator, $"Tem kho ({labels.Count})");
        return true;
    }

    private static FrameworkElement Qr(string text, double size)
    {
        using var data = new QRCodeGenerator().CreateQrCode(text, QRCodeGenerator.ECCLevel.Q);
        var matrix = data.ModuleMatrix;
        var geometry = new StreamGeometry();
        using (var g = geometry.Open())
            for (var y = 0; y < matrix.Count; y++)
                for (var x = 0; x < matrix.Count; x++)
                {
                    if (!matrix[y][x]) continue;
                    g.BeginFigure(new Point(x, y), true, true);
                    g.PolyLineTo([new Point(x + 1, y), new Point(x + 1, y + 1), new Point(x, y + 1)], false, false);
                }
        var canvas = new Canvas { Width = matrix.Count, Height = matrix.Count };   // ModuleMatrix đã gồm viền trắng 4 ô
        canvas.Children.Add(new System.Windows.Shapes.Path { Data = geometry, Fill = Brushes.Black });
        return new Viewbox { Width = size, Height = size, Child = canvas, HorizontalAlignment = HorizontalAlignment.Center };
    }

    private static FrameworkElement Bars(string digits)
    {
        const int quiet = 10;
        var canvas = new Canvas { Height = 60 };
        double x = quiet;
        var black = true;
        foreach (var width in QuanLyHangHoan.Core.Stock.Barcode.Itf(digits))
        {
            if (black)
            {
                var bar = new Rectangle { Width = width, Height = 60, Fill = Brushes.Black };
                Canvas.SetLeft(bar, x);
                canvas.Children.Add(bar);
            }
            x += width;
            black = !black;
        }
        canvas.Width = x + quiet;
        return new Viewbox { Width = 300, Height = 80, Stretch = Stretch.Fill, Child = canvas, HorizontalAlignment = HorizontalAlignment.Center };
    }

    private static TextBlock Text(string text, double size, FontWeight weight) =>
        new() { Text = text, FontSize = size, FontWeight = weight, Foreground = Brushes.Black, TextAlignment = TextAlignment.Center, VerticalAlignment = VerticalAlignment.Bottom };

    /// <summary>Chữ dài thì thu nhỏ cho vừa bề ngang, không cắt.</summary>
    private static FrameworkElement Fit(TextBlock text, double maxWidth) =>
        new Viewbox { Child = text, MaxWidth = maxWidth, MaxHeight = text.FontSize * 1.4, StretchDirection = StretchDirection.DownOnly };

    private static FrameworkElement Caption(string caption, string value, double size, HorizontalAlignment align, double maxWidth = 180)
    {
        var p = new StackPanel { HorizontalAlignment = align };
        var c = Text(caption, 16, FontWeights.Normal);
        c.HorizontalAlignment = align;
        p.Children.Add(c);
        var v = Fit(Text(value, size, FontWeights.ExtraBold), maxWidth);
        v.HorizontalAlignment = align;
        p.Children.Add(v);
        return p;
    }

    private static Grid Pair(FrameworkElement left, FrameworkElement right)
    {
        var g = new Grid();
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        left.HorizontalAlignment = HorizontalAlignment.Left;
        Grid.SetColumn(right, 1);
        g.Children.Add(left); g.Children.Add(right);
        return g;
    }

    private static Border Line(string name, string qty)
    {
        var right = Text(qty, 18, FontWeights.Bold);
        var left = Text(name, 17, FontWeights.Normal);
        left.TextTrimming = TextTrimming.CharacterEllipsis;
        return new Border { BorderBrush = Brushes.Black, BorderThickness = new Thickness(0, 0, 0, 1), Padding = new Thickness(0, 3, 0, 3), Child = Pair(left, right) };
    }
}
