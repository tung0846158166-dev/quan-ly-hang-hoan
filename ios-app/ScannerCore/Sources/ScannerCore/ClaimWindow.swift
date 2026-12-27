import Foundation

/// Hạn khiếu nại (chủ dự án 27/12/2026): sàn cho 2 NGÀY kể từ lúc hàng về shop. Khác mốc nhắc quét vàng 12 giờ / đỏ 24 giờ (`due`, giữ nguyên).
/// Cùng quy tắc với máy tính `ClaimWindow`.
public enum ClaimWindow {
    public static let lengthMs = 2 * 86_400_000

    public static func due(_ r: OrderRow) -> Int { r.ar + lengthMs }

    /// Đơn "Cần khiếu nại": sàn báo hàng hoàn đã về, kho chưa quét nhận, chưa khiếu nại. Không gồm đơn hủy và đơn ngoài sàn.
    public static func needs(_ r: OrderRow) -> Bool {
        r.pd && r.k == "m" && !r.isCancelled && !r.isComplaint && r.ar > 0 && !OffPlatform.isOffPlatform(r)
    }

    public static func isOpen(_ r: OrderRow, now: Int) -> Bool { now < due(r) }

    /// "Còn 9 giờ" / "Còn 1 ngày 3 giờ" / "Còn 40 phút" / "Hết hạn 3 ngày".
    public static func leftText(_ r: OrderRow, now: Int) -> String {
        let left = due(r) - now
        return left > 0 ? "Còn " + words(left) : "Hết hạn " + words(-left)
    }

    private static func words(_ ms: Int) -> String {
        let h = ms / 3_600_000
        if h == 0 { return "\(max(1, ms / 60_000)) phút" }
        let d = h / 24
        if d == 0 { return "\(h) giờ" }
        return h % 24 == 0 ? "\(d) ngày" : "\(d) ngày \(h % 24) giờ"
    }

    /// Còn hạn lên trước (gấp nhất trên cùng), rồi tới hết hạn (vừa hết hạn trước).
    public static func sorted(_ rows: [OrderRow], now: Int) -> [OrderRow] {
        rows.sorted { a, b in
            let oa = isOpen(a, now: now), ob = isOpen(b, now: now)
            if oa != ob { return oa }
            return oa ? a.ar < b.ar : a.ar > b.ar
        }
    }
}

/// Soạn sẵn nội dung khiếu nại gửi sàn. Chỉ dùng mã đơn, sản phẩm, giờ; KHÔNG có thông tin khách. Cùng câu chữ với máy tính `ComplaintDraft`.
public enum ComplaintDraft {
    /// `problem` rỗng = kho chưa nhận được kiện.
    public static func build(orderId: String, track: String, products: String, problem: String, note: String, arrivedAt: String, receivedAt: String) -> String {
        let what: String
        switch problem {
        case "": what = "Sàn báo kiện hàng hoàn đã về shop nhưng shop chưa nhận được kiện này."
        case "Sai hàng": what = "Shop mở kiện hàng hoàn và thấy sai hàng: sản phẩm trong kiện không đúng với đơn."
        case "Thiếu hàng": what = "Shop mở kiện hàng hoàn và thấy thiếu hàng so với đơn."
        case "Rách": what = "Shop mở kiện hàng hoàn và thấy sản phẩm bị rách."
        case "Bẩn": what = "Shop mở kiện hàng hoàn và thấy sản phẩm bị bẩn."
        case "Túi rỗng": what = "Shop mở kiện hàng hoàn và thấy túi rỗng, không có sản phẩm bên trong."
        default: what = "Shop mở kiện hàng hoàn và thấy hàng có vấn đề: \(problem)."
        }
        var lines = [what]
        func add(_ label: String, _ value: String) {
            let v = value.trimmingCharacters(in: .whitespacesAndNewlines)
            if !v.isEmpty { lines.append("- \(label): \(v)") }
        }
        add("Mã đơn hàng", orderId)
        add("Mã vận đơn", track)
        add("Sản phẩm trên đơn", products)
        add("Sàn báo hàng về lúc", arrivedAt)
        if !problem.isEmpty { add("Shop nhận kiện lúc", receivedAt) }
        add("Chi tiết", note)
        lines.append(problem.isEmpty ? "Nhờ sàn kiểm tra hành trình kiện hàng và bồi thường cho shop nếu kiện thất lạc."
                                     : "Shop gửi kèm ảnh chụp kiện hàng. Nhờ sàn kiểm tra và bồi thường cho shop.")
        return lines.joined(separator: "\n")
    }

    /// Nội dung cho một đơn. `problem` / `note` để trống thì lấy lỗi đã đánh dấu và lý do khiếu nại đầu tiên của đơn.
    public static func text(_ r: OrderRow, problem: String = "", note: String = "") -> String {
        var kind = problem.isEmpty ? r.df : problem
        if kind.isEmpty && r.rv { kind = "xem chi tiết bên dưới" }
        var detail = note
        if detail.isEmpty, let first = r.knn.split(separator: "\n").first {
            // "ngày giờ · trạng thái: lý do" -> chỉ lấy lý do
            detail = first.range(of: ": ").map { String(first[$0.upperBound...]) } ?? String(first)
            if detail == kind { detail = "" }
            else if detail.hasPrefix(kind + ": ") { detail = String(detail.dropFirst(kind.count + 2)) }
        }
        var lines = ProductMetrics.productLines(for: r)
        if lines.contains(where: { $0.isPartialContext }) { lines = lines.filter { $0.isReturned } }
        let products = lines.map { l in
            let v = [l.color, l.size].filter { !$0.isEmpty }.joined(separator: ", ")
            return l.name + (v.isEmpty ? "" : " · " + v) + (lines.count == 1 ? " × \(max(1, r.q))" : "")
        }.joined(separator: "; ")
        return build(orderId: r.o, track: r.c == r.o ? "" : r.c, products: products, problem: kind, note: detail,
                     arrivedAt: r.ar > 0 && !r.isCancelled ? stamp(r.ar) : "", receivedAt: r.rv ? r.rcd : "")
    }

    private static func stamp(_ ms: Int) -> String {
        let f = DateFormatter()
        f.locale = Locale(identifier: "en_US_POSIX")
        f.timeZone = TimeZone(identifier: "Asia/Ho_Chi_Minh")
        f.dateFormat = "dd/MM/yyyy HH:mm"
        return f.string(from: Date(timeIntervalSince1970: Double(ms) / 1000))
    }
}
