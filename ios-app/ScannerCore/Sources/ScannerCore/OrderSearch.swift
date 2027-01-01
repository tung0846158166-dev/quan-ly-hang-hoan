import Foundation

/// Lọc tab Đơn hàng (01/01/2027, chủ dự án: "vào lọc đơn mà không hiểu gì"): bốn câu hỏi rõ nghĩa, chọn kết hợp được —
/// tình trạng (`OrderFilter`), loại đơn (`OrderKind`), sàn, ngày.
public enum OrderFilter: String, CaseIterable, Sendable {
    case any = "Tất cả"
    case pending = "Chưa nhận"
    case incoming = "Đang về"
    case waiting = "Đã về, chưa quét"
    case received = "Đã nhận"
    case overdue = "Quá 24 giờ chưa quét"
    case soon = "Chờ 12 đến 24 giờ"
    case needClaim = "Cần khiếu nại"
    case suspectLost = "Nghi thất lạc"
    case watch = "Đang theo dõi"
    case complaint = "Có khiếu nại"
    case complaintOpen = "Khiếu nại đang xử lý"
    case complaintWon = "Khiếu nại thành công"
    case complaintLost = "Khiếu nại thất bại"

    /// Theo dõi và khiếu nại là danh sách riêng: mặc định gồm cả đơn hủy và lưu trữ.
    var crossesKinds: Bool {
        switch self {
        case .watch, .complaint, .complaintOpen, .complaintWon, .complaintLost: return true
        default: return false
        }
    }
}

public enum OrderKind: String, CaseIterable, Sendable {
    case returns = "Hàng hoàn", cancelled = "Đơn hủy", partial = "Hoàn 1 phần", archived = "Lưu trữ"
}

public enum OrderDateField: String, CaseIterable, Sendable {
    case returnDate = "Ngày hoàn / hủy", arrived = "Giờ hàng về shop", received = "Ngày nhận kho"
}

public struct OrderSearch: Sendable {
    public var text = ""
    public var platform = ""
    public var status: OrderFilter = .any
    public var kind: OrderKind = .returns
    public var dateField: OrderDateField = .returnDate
    /// Khoảng ngày (đầu ngày, giờ Việt Nam, tính cả hai đầu); nil = mọi ngày.
    public var range: (Date, Date)?
    /// Đang gõ tìm và muốn xem mọi đơn khớp, bỏ qua bộ lọc.
    public var everywhere = false

    public init() {}

    public struct Output {
        public var shown: [OrderRow] = []
        public var counts: [OrderFilter: Int] = [:]
        /// Số đơn khớp chữ đang tìm nhưng bị bộ lọc che mất.
        public var outside = 0
        public var nowMs = 0
    }

    /// Chữ đang gõ là một mã (liền nhau, có số, từ 6 ký tự): tìm trong MỌI đơn. Trước đây đang ở "Tất cả" mà tìm mã đơn hủy thì báo không có.
    public static func looksLikeCode(_ raw: String) -> Bool {
        let t = raw.trimmingCharacters(in: .whitespacesAndNewlines)
        return t.count >= 6 && !t.contains(where: { $0.isWhitespace }) && t.contains(where: { $0.isNumber })
    }

    public var ignoresFilters: Bool {
        !text.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty && (everywhere || Self.looksLikeCode(text))
    }

    public func run(_ rows: [OrderRow], now: Int) -> Output {
        var out = Output()
        out.nowMs = now
        let q = text.trimmingCharacters(in: .whitespacesAndNewlines)
        let qc = q.isEmpty ? "" : TrackingCode.clean(q)
        let all = ignoresFilters
        let plat = platform.isEmpty ? "" : DashboardMetrics.normalizedPlatform(platform)
        out.shown.reserveCapacity(min(rows.count, 512))
        for r in rows {
            if !Self.matches(r, q, qc) { continue }
            if all { out.shown.append(r); continue }
            var fits = plat.isEmpty || DashboardMetrics.normalizedPlatform(r.p) == plat
            if fits, let rg = range {
                if let d = Self.day(of: r, dateField) { fits = d >= rg.0 && d <= rg.1 } else { fits = false }
            }
            var picked = false
            if fits {
                let inKind = Self.isKind(r, kind)
                for f in OrderFilter.allCases where (inKind || (kind == .returns && f.crossesKinds)) && Self.has(r, f, now: now) {
                    out.counts[f, default: 0] += 1
                    if f == status { picked = true }
                }
            }
            if picked { out.shown.append(r) } else if !q.isEmpty { out.outside += 1 }
        }
        if !all && status == .needClaim { out.shown = ClaimWindow.sorted(out.shown, now: now) }   // sắp hết hạn lên đầu
        return out
    }

    static func isKind(_ r: OrderRow, _ k: OrderKind) -> Bool {
        switch k {
        case .returns: return r.k == "m"
        case .cancelled: return r.isCancelled && !r.isArchived
        case .partial: return DashboardMetrics.isPartialReturn(r)
        case .archived: return r.isArchived
        }
    }

    static func has(_ r: OrderRow, _ f: OrderFilter, now: Int) -> Bool {
        switch f {
        case .any: return true
        case .pending: return r.pd
        case .incoming: return r.pd && r.ar == 0
        case .waiting: return r.pd && r.ar > 0
        case .received: return r.rv
        case .overdue: return r.pd && r.alertLevel(now: now) == .overdue
        case .soon: return r.pd && r.alertLevel(now: now) == .soon
        case .needClaim: return ClaimWindow.needs(r, now: now)
        case .suspectLost: return LongWait.isSuspectLost(r, now: now)
        case .watch: return r.isWatchedActive
        case .complaint: return r.isComplaint
        case .complaintOpen: return r.kn == "Đang xử lý"
        case .complaintWon: return r.kn == "Thành công"
        case .complaintLost: return r.kn == "Thất bại"
        }
    }

    private static func matches(_ r: OrderRow, _ q: String, _ qc: String) -> Bool {
        if q.isEmpty { return true }
        for f in [r.c, r.o, r.x, r.n, r.co, r.sz, r.wr, r.nt] {
            if f.localizedCaseInsensitiveContains(q) { return true }
            if !qc.isEmpty && f.localizedCaseInsensitiveContains(qc) { return true }
        }
        return false
    }

    /// Ngày của đơn theo loại ngày đang lọc (đầu ngày, giờ Việt Nam); nil = đơn không có ngày đó.
    private static func day(of r: OrderRow, _ f: OrderDateField) -> Date? {
        let cal = CloudRowMapper.vietnamCalendar
        let d: Date?
        switch f {
        case .returnDate: d = OrderStats.parseDate(r.rd, calendar: cal)
        case .arrived: d = r.ar > 0 ? Date(timeIntervalSince1970: Double(r.ar) / 1000) : nil
        case .received: d = r.rv ? OrderStats.parseDate(r.rcd, calendar: cal) : nil
        }
        return d.map { cal.startOfDay(for: $0) }
    }
}
