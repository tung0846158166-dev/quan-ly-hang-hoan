import Foundation

/// Hàng BẨN / RÁCH trên iPhone (chủ dự án 09/12/2026): danh sách + xuất file cho kế toán trừ kho,
/// gộp theo mẫu (tên + màu + size + loại lỗi) giống bảng trên máy tính.
public enum DefectReport {
    public static let headers = ["STT", "Tên sản phẩm", "Màu", "Size", "Loại lỗi", "Số lượng", "Số đơn", "Mã đơn hàng"]

    private static let parser: DateFormatter = {
        let f = DateFormatter()
        f.locale = Locale(identifier: "en_US_POSIX")
        f.timeZone = TimeZone(identifier: "Asia/Ho_Chi_Minh")
        f.dateFormat = "dd/MM/yyyy HH:mm:ss"
        return f
    }()

    /// Lúc đánh dấu (nil nếu không đọc được).
    public static func markedAt(_ r: OrderRow) -> Date? { r.dfa.isEmpty ? nil : parser.date(from: r.dfa) }

    /// Đơn đã đánh dấu, lọc theo khoảng ngày đánh dấu [from, to), mới nhất trước.
    public static func rows(_ all: [OrderRow], from: Date?, to: Date?) -> [OrderRow] {
        all.filter { r in
            guard !r.df.isEmpty else { return false }
            let d = markedAt(r)
            if let f = from { guard let d, d >= f else { return false } }
            if let t = to { guard let d, d < t else { return false } }
            return true
        }
        .sorted { (markedAt($0) ?? .distantPast) > (markedAt($1) ?? .distantPast) }
    }

    /// "5 đơn • Sai hàng 3 • Bẩn 2" (loại nhiều nhất trước).
    public static func countsText(_ rows: [OrderRow]) -> String {
        let groups = Dictionary(grouping: rows.filter { !$0.df.isEmpty }, by: { $0.df }).map { ($0.key, $0.value.count) }
            .sorted { $0.1 != $1.1 ? $0.1 > $1.1 : $0.0 < $1.0 }
        return (["\(rows.count) đơn"] + groups.map { "\($0.0) \($0.1)" }).joined(separator: " • ")
    }

    /// Bảng gộp: tiêu đề + mỗi mẫu một dòng + dòng TỔNG CỘNG. Hoàn một phần: chỉ tính dòng đã hoàn.
    /// Số lượng: đơn một dòng sản phẩm lấy số lượng của đơn, nhiều dòng thì mỗi dòng tính 1.
    public static func summary(_ rows: [OrderRow]) -> [[String]] {
        struct G { var name: String; var color: String; var size: String; var defect: String; var qty = 0; var orders: [String] = [] }
        var groups: [String: G] = [:]
        var order: [String] = []
        for r in rows where !r.df.isEmpty {
            var lines = ProductMetrics.productLines(for: r)
            if lines.contains(where: { $0.isPartialContext }) { lines = lines.filter { $0.isReturned } }
            if lines.isEmpty { lines = [OrderProductLine(id: 0, name: "(chưa rõ sản phẩm)", color: r.co, size: r.sz, isPartialContext: false, isReturned: true)] }
            let perLine = lines.count == 1 ? max(1, r.q) : 1
            let code = r.o.isEmpty ? r.c : r.o
            for l in lines {
                let key = [l.name, l.color, l.size, r.df].map { $0.lowercased().split(separator: " ").joined(separator: " ") }.joined(separator: "\u{1F}")
                if groups[key] == nil { groups[key] = G(name: l.name, color: l.color, size: l.size, defect: r.df); order.append(key) }
                groups[key]!.qty += perLine
                if !groups[key]!.orders.contains(code) { groups[key]!.orders.append(code) }
            }
        }
        var out = [headers]
        var total = 0
        for (i, k) in order.sorted(by: { (groups[$0]!.name, groups[$0]!.defect) < (groups[$1]!.name, groups[$1]!.defect) }).enumerated() {
            let g = groups[k]!
            total += g.qty
            out.append(["\(i + 1)", g.name, g.color, g.size, g.defect, "\(g.qty)", "\(g.orders.count)", g.orders.joined(separator: ", ")])
        }
        out.append(["", "TỔNG CỘNG", "", "", "", "\(total)", "\(rows.filter { !$0.df.isEmpty }.count)", ""])
        return out
    }

    /// CSV (UTF-8 có BOM để Excel đọc đúng tiếng Việt).
    public static func csv(_ table: [[String]]) -> Data {
        func esc(_ s: String) -> String { s.contains(where: { $0 == "," || $0 == "\"" || $0 == "\n" }) ? "\"" + s.replacingOccurrences(of: "\"", with: "\"\"") + "\"" : s }
        let text = table.map { $0.map(esc).joined(separator: ",") }.joined(separator: "\r\n")
        return Data([0xEF, 0xBB, 0xBF]) + Data(text.utf8)
    }
}
