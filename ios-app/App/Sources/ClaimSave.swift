import Photos
import ScannerCore
import SwiftUI
import UIKit

/// Lưu ảnh, video bằng chứng vào thư viện Ảnh của iPhone để tải lên trang khiếu nại của sàn (chủ dự án 29/12/2026).
enum ClaimSave {
    /// nil = đã lưu hết; ngược lại là câu báo lỗi. Chỉ xin quyền THÊM ảnh, không đọc thư viện.
    static func toLibrary(photos: [Data], videos: [URL]) async -> String? {
        let status = await PHPhotoLibrary.requestAuthorization(for: .addOnly)
        guard status == .authorized || status == .limited else {
            return "Chưa cho phép lưu ảnh. Mở Cài đặt > Quét Hàng Hoàn v2 > Ảnh, chọn cho phép thêm ảnh."
        }
        do {
            try await PHPhotoLibrary.shared().performChanges {
                for data in photos { PHAssetCreationRequest.forAsset().addResource(with: .photo, data: data, options: nil) }
                for url in videos { PHAssetCreationRequest.forAsset().addResource(with: .video, fileURL: url, options: nil) }
            }
            return nil
        } catch { return "iPhone không lưu được ảnh, video. Kiểm tra bộ nhớ máy rồi thử lại." }
    }

    /// Chỉ lưu ảnh, video của một đơn bất kỳ (30/12/2026), không chép nội dung khiếu nại.
    @MainActor static func savePhotos(engine: SyncEngine, parcelId: String) async -> (text: String, ok: Bool) {
        let r = await downloadAll(engine: engine, parcelId: parcelId)
        var t = r.text
        for (a, b) in [("Đã chép nội dung nhưng chưa", "Chưa"), ("Đã chép nội dung. ", ""), (" và chép nội dung", "")] { t = t.replacingOccurrences(of: a, with: b) }
        return (t, r.ok)
    }

    /// Tải mọi ảnh, video của đơn từ cloud rồi lưu vào thư viện. Trả câu báo kết quả và cờ thành công.
    @MainActor static func downloadAll(engine: SyncEngine, parcelId: String) async -> (text: String, ok: Bool) {
        guard let api = engine.cloud.currentAPI else { return ("Đã chép nội dung. Mất kết nối cloud nên chưa tải được ảnh, video.", false) }
        do {
            let list = try await api.parcelPhotos(parcelId: parcelId).filter { !$0.expired }
            guard !list.isEmpty else { return ("Đã chép nội dung. Đơn này chưa có ảnh, video nào.", true) }
            var photos: [Data] = [], videos: [URL] = [], failed = 0
            for p in list {
                guard let url = try? await CloudPhotoFiles.fetch(api: api, dir: CloudPhotosCard.cacheDir, photoId: p.photoId, thumb: false) else { failed += 1; continue }
                if ClaimVideo.isVideo(p.photoId) { videos.append(url) }
                else if let data = try? Data(contentsOf: url) { photos.append(data) }
                else { failed += 1 }
            }
            guard !(photos.isEmpty && videos.isEmpty) else { return ("Đã chép nội dung nhưng chưa tải được ảnh, video. Kiểm tra mạng.", false) }
            if let e = await toLibrary(photos: photos, videos: videos) { return ("Đã chép nội dung. " + e, false) }
            return ("Đã lưu \(photos.count) ảnh, \(videos.count) video vào Ảnh và chép nội dung" + (failed > 0 ? ", còn \(failed) tệp chưa tải được" : ""), failed == 0)
        } catch { return ("Đã chép nội dung nhưng chưa tải được ảnh, video. Kiểm tra mạng.", false) }
    }
}
