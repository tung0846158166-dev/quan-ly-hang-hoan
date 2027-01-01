import Foundation

/// Lý do khiếu nại chọn nhanh (chủ dự án 02/01/2027): bấm một nút là xong, vẫn gõ thêm được. Lưu dạng "lý do" hoặc "lý do: ghi thêm".
/// Cùng danh sách và quy tắc với máy tính `ClaimReasons`.
public enum ClaimReasons {
    public static let refunded = "Hoàn tiền chưa trả hàng", delivered = "Sàn báo đã giao chưa về kho", lost = "Mất kiện", used = "Đã qua sử dụng"
    public static let notReceived = [refunded, delivered, lost]
    public static let opened = CloudOps.defects + [used]
    public static let success = ["Sàn đền đủ tiền", "Sàn đền một phần", "Đã tìm thấy hàng"]
    public static let failed = ["Sàn từ chối", "Thiếu bằng chứng", "Hết hạn khiếu nại"]

    /// Các nút cho một lần khiếu nại; kiện đã nhận thì lý do "mở kiện thấy" lên trước.
    public static func forClaim(received: Bool) -> [String] { received ? opened + notReceived : notReceived + opened }

    public static func forStatus(_ status: String, received: Bool) -> [String] {
        status == "Thành công" ? success : status == "Thất bại" ? failed : forClaim(received: received)
    }

    /// Tách "lý do: ghi thêm"; không bắt đầu bằng lý do có sẵn thì reason rỗng.
    public static func split(_ text: String, options: [String]? = nil) -> (reason: String, extra: String) {
        let t = text.trimmingCharacters(in: .whitespacesAndNewlines)
        for r in options ?? (opened + notReceived) {
            if t == r { return (r, "") }
            if t.hasPrefix(r + ":") { return (r, String(t.dropFirst(r.count + 1)).trimmingCharacters(in: .whitespacesAndNewlines)) }
        }
        return ("", t)
    }

    /// Bấm một nút: đổi lý do, giữ chữ đã gõ thêm; bấm lại nút đang chọn thì bỏ.
    public static func pick(_ text: String, _ reason: String, options: [String]) -> String {
        let (old, extra) = split(text, options: options)
        return old == reason ? extra : extra.isEmpty ? reason : "\(reason): \(extra)"
    }

    /// Lý do hợp nhất với kiện chưa về kho, chọn sẵn để bấm một lần là xong.
    public static func suggest(_ r: OrderRow) -> String {
        r.rs == 0 || r.cw == "delivered" || r.cw == "reviewed" ? delivered : r.rr > 0 ? refunded : lost
    }
}
