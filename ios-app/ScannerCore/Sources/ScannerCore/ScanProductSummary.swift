import Foundation

/// Sản phẩm báo ngay sau lượt quét nhận hoàn (thành công / quét trùng), chủ dự án 03/12/2026.
/// Có dòng ghi số hoàn (returnedQty > 0): chỉ báo các dòng đó. Không dòng nào ghi: báo đủ sản phẩm trong kiện và nói rõ, KHÔNG đoán số hoàn.
public struct ScanProductSummary: Equatable, Sendable {
    public struct Line: Equatable, Sendable {
        public let name: String
        public let variant: String
        public let qty: Int

        public init(name: String, variant: String, qty: Int) {
            self.name = name; self.variant = variant; self.qty = qty
        }
    }
    public let lines: [Line]
    /// true: số hoàn do sàn ghi; false: sàn không ghi, đang báo số trong kiện.
    public let knownReturned: Bool
    /// true: Sheet/sàn ghi đây là hoàn MỘT PHẦN nhưng không ghi món nào hoàn: danh sách chỉ là các món trong kiện.
    public let partialUnknown: Bool
    public var total: Int { lines.reduce(0) { $0 + $1.qty } }

    public var title: String {
        if knownReturned { return "Hoàn về: \(total) sản phẩm" }
        if partialUnknown { return "Hoàn một phần, chưa rõ món nào · kiện có \(total) sản phẩm" }
        return "Trong kiện: \(total) sản phẩm"
    }

    /// nil khi kết quả không phải nhận / quét trùng, hoặc kiện không có sản phẩm.
    public static func make(_ r: CloudScanResult) -> ScanProductSummary? {
        guard r.outcome == .received || r.outcome == .alreadyReceived, let p = r.parcel else { return nil }
        let returned = p.items.filter { $0.returnedQty > 0 }
        let known = !returned.isEmpty
        let source = known ? returned : p.items
        var out: [Line] = []
        for i in source {
            let qty = known ? i.returnedQty : i.qty
            guard qty > 0 else { continue }
            let name = i.product.trimmingCharacters(in: .whitespacesAndNewlines)
            let shown = name.isEmpty ? "(không có tên)" : name
            let parts = [i.color, i.size].map { $0.trimmingCharacters(in: .whitespacesAndNewlines) }
            let variant = parts.filter { !$0.isEmpty }.joined(separator: " · ")
            if let k = out.firstIndex(where: { $0.name == shown && $0.variant == variant }) {
                out[k] = Line(name: shown, variant: variant, qty: out[k].qty + qty)
            } else {
                out.append(Line(name: shown, variant: variant, qty: qty))
            }
        }
        return out.isEmpty ? nil : ScanProductSummary(lines: out, knownReturned: known, partialUnknown: !known && p.isPartialReturn)
    }
}
