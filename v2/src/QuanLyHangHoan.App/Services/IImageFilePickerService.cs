using Microsoft.Win32;

namespace QuanLyHangHoan.App.Services;

public interface IImageFilePickerService
{
    string? PickImageFile(string title);
    /// <summary>Chọn một video MP4 / MOV; null = bấm hủy.</summary>
    string? PickVideoFile(string title) => null;
}

public sealed class WindowsImageFilePickerService : IImageFilePickerService
{
    public string? PickVideoFile(string title)
    {
        var dialog = new OpenFileDialog { Title = title, Filter = "Video (*.mp4;*.mov;*.m4v)|*.mp4;*.mov;*.m4v", CheckFileExists = true };
        return dialog.ShowDialog() == true ? dialog.FileName : null;
    }

    public string? PickImageFile(string title)
    {
        var dialog = new OpenFileDialog
        {
            Title = title,
            Filter = "Ảnh (*.jpg;*.jpeg;*.png)|*.jpg;*.jpeg;*.png",
            Multiselect = false,
            CheckFileExists = true
        };

        return dialog.ShowDialog() == true ? dialog.FileName : null;
    }
}
