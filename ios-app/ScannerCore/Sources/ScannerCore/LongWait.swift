import Foundation

/// Kiện chờ quá lâu (27/12/2026, cùng ngưỡng với máy tính `LongWait`): chỉ lọc để kiểm tra, không tự đổi trạng thái.
public enum LongWait {
    public static let suspectLostDays = 7
    public static let oldCancelDays = 16
    private static let dayMs = 86_400_000

    /// Nghi thất lạc: hàng hoàn sàn báo đã về trên 7 ngày, hoặc sàn đã hoàn tiền cho khách từ lâu (cloud đánh dấu, 31/12/2026), mà kho chưa nhận.
    public static func isSuspectLost(_ r: OrderRow, now: Int) -> Bool {
        r.pd && !r.isCancelled && !r.isArchived && (!r.rf.isEmpty || ReturnProgress.claimReached(r, now: now) || (r.ar > 0 && now - r.ar > suspectLostDays * dayMs))
    }

    /// Đơn hủy chờ quá 16 ngày: nhiều khả năng không có hàng về (`ar` của đơn hủy = lúc xác nhận hủy).
    public static func isOldCancel(_ r: OrderRow, now: Int) -> Bool {
        r.pd && r.k == "c" && r.ar > 0 && now - r.ar > oldCancelDays * dayMs
    }
}

/// Sổ "đã vào kệ" trên cloud (GET /stock/shelved): mỗi kiện đã xử lý mấy cái.
public struct CloudShelved: Equatable {
    public let baseline: Int          // lúc bắt đầu sổ kho (ms); 0 = chưa bắt đầu
    public let done: [String: Int]

    public init(baseline: Int, done: [String: Int]) { self.baseline = baseline; self.done = done }

    public init(json r: [String: Any]) {
        var map: [String: Int] = [:]
        for p in (r["parcels"] as? [[String: Any]]) ?? [] { if let id = p["id"] as? String { map[id] = CloudAPI.int(p["qty"]) } }
        self.init(baseline: CloudAPI.int(r["baseline"]), done: map)
    }

    /// Kiện đã nhận từ khi bắt đầu sổ kho mà chưa xử lý đủ số cái; mới nhận lên trước.
    public func waiting(_ rows: [OrderRow], calendar: Calendar = CloudRowMapper.vietnamCalendar) -> [OrderRow] {
        guard baseline > 0 else { return [] }
        var out: [(OrderRow, Int)] = []
        for r in rows where r.rv && !r.cloudId.isEmpty {
            guard let d = OrderStats.parseDate(r.rcd, calendar: calendar) else { continue }
            let at = Int(d.timeIntervalSince1970 * 1000)
            if at + 60_000 < baseline { continue }
            if (done[r.cloudId] ?? 0) >= Self.units(r) { continue }
            out.append((r, at))
        }
        return out.sorted { $0.1 > $1.1 }.map { $0.0 }
    }

    /// Số cái quay về: hoàn một phần thì chỉ đếm các sản phẩm đã hoàn.
    static func units(_ r: OrderRow) -> Int {
        let each = r.ri.split(separator: ",").compactMap { Int($0) }.reduce(0, +)
        if each > 0 { return each }
        let returned = r.rn.components(separatedBy: " | ").filter { !$0.trimmingCharacters(in: .whitespaces).isEmpty }.count
        return max(1, returned > 0 ? min(returned, r.q) : r.q)
    }
}

public extension CloudAPI {
    func stockShelved() async throws -> CloudShelved { CloudShelved(json: try await getJSON("/stock/shelved")) }
}
