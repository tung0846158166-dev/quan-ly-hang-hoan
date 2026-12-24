import Foundation

/// Luật bắt buộc nhập sản phẩm khi quét nhận (chủ dự án 24/12/2026): file đơn ngoài sàn không có tên sản phẩm nên không đồng bộ được vào kho.
/// Việc NHẬN hàng vẫn được ghi trước (persistence-before-ACK); phần nhập thêm là bước sau, chỉ điền chỗ trống, không ghi đè tên đã có.
public enum ProductInfoRule {
    /// Kiện vừa nhận (hoặc quét trùng) mà chưa có dòng sản phẩm nào, hoặc có dòng trống tên.
    public static func needsInfo(_ r: CloudScanResult) -> Bool {
        guard r.outcome == .received || r.outcome == .alreadyReceived, let p = r.parcel else { return false }
        if p.items.isEmpty { return true }
        return p.items.contains { $0.product.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty }
    }

    /// nil = hợp lệ; ngược lại là câu báo lỗi tiếng Việt. Cả tên, màu, size đều phải có.
    public static func validate(product: String, color: String, size: String) -> String? {
        func empty(_ s: String) -> Bool { s.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty }
        if empty(product) { return "Nhập tên sản phẩm." }
        if empty(color) { return "Nhập màu." }
        if empty(size) { return "Nhập size." }
        return nil
    }
}
