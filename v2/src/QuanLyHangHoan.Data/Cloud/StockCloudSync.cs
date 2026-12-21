using System.Text.Json.Nodes;
using QuanLyHangHoan.Core.Models;

namespace QuanLyHangHoan.Data.Cloud;

/// <summary>Một lượt đồng bộ sổ kho với cloud: lấy về việc làm trên điện thoại, gửi bảng mã + số kệ, rồi gửi việc làm ở máy.</summary>
public static class StockCloudSync
{
    public static async Task<int> RunAsync(StockStore store, CloudApi api, bool owner, IReadOnlyDictionary<string, Order> orders, DateTime now, CancellationToken ct = default)
    {
        var changed = store.ApplyCloud(await api.StockDecisionsAsync(store.CloudSince, ct).ConfigureAwait(false), orders, now);
        // chỉ máy chủ cửa hàng được thay bảng mã
        if (owner && store.CloudCatalog() is var (body, hash))
        {
            await api.PutStockCatalogAsync(body, ct).ConfigureAwait(false);
            store.CloudCatalogSent(hash);
        }
        foreach (var (key, outcome, op) in store.CloudPending())
        {
            var result = await api.StockOpAsync(op, ct).ConfigureAwait(false);
            if (result["ok"]?.GetValue<bool>() == true) store.CloudSent(key, outcome);   // bị từ chối thì để đó, lượt sau gửi lại
        }
        return changed;
    }
}
