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
    /// Loại đơn để người quét biết ngay: "Đơn hủy" hoặc "Đơn hoàn · <loại sàn ghi>" (25/12/2026, chủ dự án đề xuất).
    public let kind: String
    /// true: đơn hủy (khác đơn hoàn: hàng không có khách trả về theo yêu cầu hoàn).
    public let cancelled: Bool
    /// Lý do / trạng thái sàn ghi (vd "Thay đổi ý định", "Huỷ sau chuẩn bị · Đã huỷ"); rỗng nếu sàn không ghi.
    public let reason: String
    /// Người + giờ quét đóng gói trên Salework ("" = không có), 30/12/2026.
    public var packed: String = ""
    public var total: Int { lines.reduce(0) { $0 + $1.qty } }

    /// Loại đơn + lý do của một kiện (dữ liệu sàn đã có trong kiện cloud, không chứa thông tin người mua).
    public static func describeKind(_ p: CloudParcel) -> (kind: String, cancelled: Bool, reason: String) {
        let t = p.orderType.trimmingCharacters(in: .whitespacesAndNewlines)
        let cancelled = ["Đơn hủy", "Đơn huỷ"].contains(t)
        let kind = cancelled ? "Đơn hủy" : (t.isEmpty ? "Đơn hoàn" : "Đơn hoàn · " + t)
        func clean(_ s: String?) -> String { (s ?? "").trimmingCharacters(in: .whitespacesAndNewlines) }
        let reason = cancelled
            ? [clean(p.platformStatus), clean(p.extra["cancelType"])].first(where: { !$0.isEmpty }) ?? ""
            : [clean(p.extra["returnReason"]), clean(p.platformStatus)].first(where: { !$0.isEmpty }) ?? ""
        return (kind, cancelled, reason)
    }

    public var title: String {
        if lines.isEmpty { return kind }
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
        let k = describeKind(p)
        // đơn hủy thường không có sản phẩm: vẫn báo loại đơn
        if out.isEmpty && !k.cancelled { return nil }
        var s = ScanProductSummary(lines: out, knownReturned: known, partialUnknown: !known && p.isPartialReturn, kind: k.kind, cancelled: k.cancelled, reason: k.reason)
        s.packed = p.packedText
        return s
    }
}
