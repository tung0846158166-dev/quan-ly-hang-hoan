using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace QuanLyHangHoan.App.Views;

/// <summary>
/// Khiếu nại chuyển THÀNH CÔNG (chủ dự án 08/12/2026): ghi lý do + dán nhanh ảnh chụp màn hình (Ctrl+V, kéo thả tệp, tối đa 6 ảnh).
/// Ảnh được thu nhỏ thành JPEG dưới 1 MB (giới hạn cloud) ngay khi dán.
/// </summary>
public partial class ComplaintSuccessWindow : Window
{
    public const int MaxShots = 6;
    private readonly List<byte[]> _images = new();

    /// <param name="fieldLabel">null = chỉ thêm ảnh (không có ô lý do).</param>
    public ComplaintSuccessWindow(string title, string subtitle, string? fieldLabel, IReadOnlyList<string>? options = null)
    {
        InitializeComponent();
        Title = title;
        TitleText.Text = title;
        SubtitleText.Text = subtitle;
        if (fieldLabel is null) { FieldLabelText.Visibility = NoteInput.Visibility = Visibility.Collapsed; Loaded += (_, _) => PasteZone.Focus(); }
        else { ReasonChips.Fill(ChipPanel, NoteInput, options); FieldLabelText.Text = fieldLabel; Loaded += (_, _) => NoteInput.Focus(); }
    }

    public string EditedText => NoteInput.Text ?? string.Empty;
    public IReadOnlyList<byte[]> Images => _images;

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape) { DialogResult = false; e.Handled = true; return; }
        // Ctrl+V: có ảnh trong bộ nhớ tạm thì dán ảnh (chữ thì để ô lý do dán như thường)
        if (e.Key == Key.V && Keyboard.Modifiers == ModifierKeys.Control && TryPasteImages()) e.Handled = true;
    }

    private void PasteZone_Click(object sender, MouseButtonEventArgs e)
    {
        if (!TryPasteImages()) ShotStatus.Text = "Bộ nhớ tạm chưa có ảnh. Chụp màn hình (Win + Shift + S) rồi bấm Ctrl + V.";
    }

    private void Window_Drop(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(DataFormats.FileDrop) is string[] files) AddFiles(files);
    }

    private bool TryPasteImages()
    {
        try
        {
            if (Clipboard.ContainsFileDropList()) return AddFiles(Clipboard.GetFileDropList().Cast<string>());
            if (ReadClipboardImage() is { } img) { AddBitmap(img); return true; }
        }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.ExternalException or InvalidOperationException or NotSupportedException or IOException)
        {
            ShotStatus.Text = "Không đọc được ảnh trong bộ nhớ tạm, thử chụp lại.";
            return true;
        }
        return false;
    }

    /// <summary>Ưu tiên dạng PNG (giữ đúng màu ảnh chụp màn hình); không có thì lấy ảnh thường.</summary>
    private static BitmapSource? ReadClipboardImage()
    {
        if (Clipboard.GetData("PNG") is MemoryStream png)
        {
            var dec = new PngBitmapDecoder(png, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
            if (dec.Frames.Count > 0) return dec.Frames[0];
        }
        return Clipboard.ContainsImage() ? Clipboard.GetImage() : null;
    }

    private bool AddFiles(IEnumerable<string> files)
    {
        var any = false;
        foreach (var f in files)
        {
            var ext = Path.GetExtension(f).ToLowerInvariant();
            if (ext is not (".png" or ".jpg" or ".jpeg" or ".bmp" or ".gif" or ".webp")) continue;
            try
            {
                var bmp = new BitmapImage();
                bmp.BeginInit(); bmp.CacheOption = BitmapCacheOption.OnLoad; bmp.UriSource = new Uri(f); bmp.EndInit(); bmp.Freeze();
                AddBitmap(bmp); any = true;
            }
            catch (Exception ex) when (ex is IOException or NotSupportedException or UriFormatException or FileFormatException) { ShotStatus.Text = $"Không mở được ảnh {Path.GetFileName(f)}."; }
        }
        return any;
    }

    private void AddBitmap(BitmapSource src)
    {
        if (_images.Count >= MaxShots) { ShotStatus.Text = $"Tối đa {MaxShots} ảnh."; return; }
        var jpeg = ComplaintShot.ToJpeg(src);
        _images.Add(jpeg);
        var thumb = new Image { Source = src, Height = 76, Stretch = Stretch.Uniform, MaxWidth = 130 };
        var remove = new Button { Content = "✕", Width = 22, Height = 22, Padding = new Thickness(0), FontSize = 11, Cursor = Cursors.Hand,
            HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, -6, -6, 0), ToolTip = "Bỏ ảnh này" };
        var cell = new Grid { Margin = new Thickness(0, 0, 10, 6) };
        cell.Children.Add(new Border { Child = thumb, BorderThickness = new Thickness(1), BorderBrush = Brushes.LightGray, CornerRadius = new CornerRadius(4) });
        cell.Children.Add(remove);
        remove.Click += (_, e) => { e.Handled = true; var i = ShotsPanel.Children.IndexOf(cell); if (i >= 0) { _images.RemoveAt(i); ShotsPanel.Children.RemoveAt(i); } Refresh(); };
        ShotsPanel.Children.Add(cell);
        Refresh();
    }

    private void Refresh()
    {
        EmptyHint.Visibility = _images.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        ShotStatus.Text = _images.Count == 0 ? "" : $"{_images.Count} ảnh • Ctrl + V để dán thêm";
    }

    private void SaveButton_Click(object sender, RoutedEventArgs e) => DialogResult = true;
    private void CancelButton_Click(object sender, RoutedEventArgs e) => DialogResult = false;
}

/// <summary>Đổi ảnh thành JPEG nhỏ hơn giới hạn cloud (1 MB): cạnh dài tối đa 1800 px, giảm chất lượng/kích thước tới khi vừa.</summary>
public static class ComplaintShot
{
    public const int MaxBytes = 950_000;

    public static byte[] ToJpeg(BitmapSource src)
    {
        BitmapSource rgb = new FormatConvertedBitmap(src, PixelFormats.Bgr24, null, 0);   // bỏ kênh trong suốt (ảnh chụp màn hình đôi khi alpha = 0)
        var maxSide = 1800.0;
        for (var attempt = 0; attempt < 8; attempt++)
        {
            var scale = Math.Min(1.0, maxSide / Math.Max(rgb.PixelWidth, rgb.PixelHeight));
            BitmapSource frame = scale < 1.0 ? new TransformedBitmap(rgb, new ScaleTransform(scale, scale)) : rgb;
            foreach (var q in new[] { 85, 72, 60 })
            {
                var enc = new JpegBitmapEncoder { QualityLevel = q };
                enc.Frames.Add(BitmapFrame.Create(frame));
                using var ms = new MemoryStream();
                enc.Save(ms);
                if (ms.Length <= MaxBytes) return ms.ToArray();
            }
            maxSide *= 0.75;
        }
        throw new InvalidOperationException("Ảnh quá lớn.");
    }
}
