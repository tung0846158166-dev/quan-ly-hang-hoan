import Foundation

/// Video bằng chứng khiếu nại (chủ dự án 29/12/2026): chỉ cho đơn có vấn đề / đang khiếu nại, KHÔNG quay khi quét hàng loạt.
/// Cloud nhận tối đa 40 MB một video và giữ 60 ngày.
public enum ClaimVideo {
    public static let prefix = "kn-video-"
    public static let maxBytes = 40_000_000
    public static let maxSeconds = 180.0
    public static let recordSeconds = 60.0
    public static let keepDays = 60
    /// Khoảng 12 MB một phút; video dài nhất (3 phút) vẫn dưới mức cloud nhận.
    public static let videoBitrate = 1_500_000
    public static let audioBitrate = 64_000

    public static func newId() -> String { prefix + UUID().uuidString.replacingOccurrences(of: "-", with: "").lowercased() }
    public static func isVideo(_ photoId: String) -> Bool { photoId.hasPrefix(prefix) }

    /// Dự phòng khi bộ nén riêng (ClaimVideoCompressor) không chạy được với video này: mức nén có sẵn của iPhone, thử lần lượt (0 = 720p, 1 = 540p, 2 = 480p): video càng dài càng bắt đầu ở mức nhỏ. Rỗng = dài quá, không nhận.
    public static func levels(seconds: Double) -> [Int] {
        guard seconds > 0, seconds <= maxSeconds else { return [] }
        return Array((seconds <= 45 ? 0 : seconds <= 90 ? 1 : 2)...2)
    }

    /// "3 ảnh, 1 video"
    public static func countText(_ ids: [String]) -> String {
        let videos = ids.filter(isVideo).count, photos = ids.count - videos
        return [photos > 0 ? "\(photos) ảnh" : "", videos > 0 ? "\(videos) video" : ""].filter { !$0.isEmpty }.joined(separator: ", ")
    }
}

/// Bấm "Hàng lỗi" trên thẻ sau khi quét: loại lỗi quyết định cách ghi sổ kho.
public enum ReturnDefect {
    /// Rách / Bẩn: hàng vẫn ở kho nhưng không bán được. Sai / Thiếu / Túi rỗng: không có đúng món đó để nhập kho.
    public static func outcome(for defect: String) -> String { defect == "Rách" || defect == "Bẩn" ? "dirty" : "claim" }
    public static func doneText(_ done: String) -> String { done == "dirty" ? "Đã ghi: rách / bẩn, không vào kệ" : "Đã ghi: sai / thiếu, không vào kệ" }
    /// Đơn chỉ mang MỘT loại lỗi: đã có dấu rồi thì giữ dấu đầu, không để món sau ghi đè món trước.
    public static func shouldMark(current: String) -> Bool { current.isEmpty }
}
