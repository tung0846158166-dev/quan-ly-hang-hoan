import Foundation

/// Người dùng tự gõ / sửa tên, màu, size của một món (29/12/2026): hàng không có mã, hoặc sửa trong chi tiết đơn.
public struct ItemText: Codable, Equatable, Hashable {
    public var product: String
    public var color: String
    public var size: String
    public init(product: String = "", color: String = "", size: String = "") {
        self.product = product; self.color = color; self.size = size
    }
    /// Bỏ khoảng trắng thừa (cloud cũng làm y vậy).
    public var cleaned: ItemText {
        func c(_ s: String) -> String { s.split(whereSeparator: { $0.isWhitespace }).joined(separator: " ") }
        return ItemText(product: c(product), color: c(color), size: c(size))
    }
    public var label: String { [product, color, size].filter { !$0.isEmpty }.joined(separator: " · ") }
}

public enum ItemEdit {
    /// nil = lưu được. Chỉ bắt buộc có tên: hàng không có mã có thể không có màu / size.
    public static func validate(_ t: ItemText) -> String? { t.cleaned.product.isEmpty ? "Nhập tên sản phẩm." : nil }

    /// Thao tác gửi cloud; `was` là chữ đang thấy để cloud từ chối nếu máy khác vừa sửa.
    public static func op(id: String, index: Int, was: ItemText, now: ItemText) -> [String: Any] {
        var op = CloudOps.setItemInfo(id: id, product: now.cleaned.product, color: now.cleaned.color, size: now.cleaned.size)
        op["index"] = index
        op["edit"] = true
        op["was"] = ["product": was.product, "color": was.color, "size": was.size]
        return op
    }

    /// Tên vừa gõ lên đầu danh sách gợi ý, không trùng (không phân biệt hoa thường / dấu), giữ 60 tên gần nhất.
    public static func remember(_ t: ItemText, in list: [ItemText]) -> [ItemText] {
        let new = t.cleaned
        guard !new.product.isEmpty else { return list }
        func key(_ x: ItemText) -> String { ProductMetrics.removeTones(x.cleaned.label) }
        return Array(([new] + list.filter { key($0) != key(new) }).prefix(60))
    }

    /// Gợi ý theo chữ đang gõ ở ô tên (bỏ dấu). Ô trống thì hiện các tên gần nhất. Đã khớp hẳn thì thôi gợi ý.
    public static func suggest(_ typed: ItemText, in list: [ItemText], limit: Int = 6) -> [ItemText] {
        let words = ProductMetrics.removeTones(typed.cleaned.product).split(separator: " ")
        return Array(list.filter { x in
            if x == typed.cleaned { return false }
            let hay = ProductMetrics.removeTones(x.label)
            return words.allSatisfy { hay.contains($0) }
        }.prefix(limit))
    }
}
