using System.Net.Http;
using QuanLyHangHoan.Core.Models;

namespace QuanLyHangHoan.App.ViewModels;

/// <summary>Dùng chung sổ với cloud để điện thoại cho hàng vào kệ được cả khi máy tính tắt.</summary>
public sealed partial class WarehouseViewModel
{
    private Func<IReadOnlyDictionary<string, Order>, Task<int>>? _cloudSync;
    private bool _syncing, _syncAgain;

    public void UseCloud(Func<IReadOnlyDictionary<string, Order>, Task<int>> sync) => _cloudSync = sync;

    public async Task SyncCloudAsync()
    {
        if (_cloudSync is null) return;
        if (_syncing) { _syncAgain = true; return; }
        _syncing = true;
        try
        {
            do
            {
                _syncAgain = false;
                var orders = _orders.GroupBy(o => o.Id).ToDictionary(g => g.Key, g => g.First());
                if (await _cloudSync(orders) > 0) { if (_shown) Refresh(); else _dirty = true; }
            }
            while (_syncAgain);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or QuanLyHangHoan.Data.Cloud.CloudApiException
                                       or InvalidOperationException or Microsoft.Data.Sqlite.SqliteException or System.Text.Json.JsonException)
        {
            // mất mạng hoặc cloud chưa cập nhật bản mới: lần sau thử lại, việc ở máy vẫn lưu
        }
        finally { _syncing = false; }
    }
}
