import Foundation

public struct PlannedNotice: Equatable {
    public var id: String
    public var title: String
    public var body: String
    public var fire: Date
}

/// Lập kế hoạch thông báo cục bộ (iOS giới hạn 64 thông báo chờ nên chỉ lấy tối đa 48 đơn + 7 bản tóm tắt + 7 bản nhắc khiếu nại).
public enum NotificationPlanner {
    public static func plan(rows: [OrderRow], now: Date, calendar: Calendar = .current,
                            maxOrders: Int = 48, summaryDays: Int = 7, summaryHour: Int = 8, summaryMinute: Int = 30) -> [PlannedNotice] {
        var out: [PlannedNotice] = []
        let nowMs = Int(now.timeIntervalSince1970 * 1000)

        var perOrder: [PlannedNotice] = []
        for r in rows where r.due > 0 {
            let warnMs = r.due - 12 * 3_600_000
            let desc = [r.n, [r.co, r.sz].filter { !$0.isEmpty }.joined(separator: "/")].filter { !$0.isEmpty }.joined(separator: " ")
            if warnMs > nowMs + 60_000 {
                perOrder.append(PlannedNotice(id: "warn-" + r.id, title: "Đơn sắp đến hạn",
                    body: "\(r.c) \(desc): còn 12 giờ", fire: Date(timeIntervalSince1970: Double(warnMs) / 1000)))
            } else if r.due > nowMs + 60_000 {
                perOrder.append(PlannedNotice(id: "due-" + r.id, title: "Đơn đến hạn",
                    body: "\(r.c) \(desc): đã đến hạn mà chưa về", fire: Date(timeIntervalSince1970: Double(r.due) / 1000)))
            }
        }
        perOrder.sort { $0.fire < $1.fire }
        out += perOrder.prefix(maxOrders)

        let start = calendar.startOfDay(for: now)
        for i in 0..<summaryDays {
            guard let day = calendar.date(byAdding: .day, value: i, to: start),
                  let fire = calendar.date(bySettingHour: summaryHour, minute: summaryMinute, second: 0, of: day),
                  fire > now else { continue }
            let fireMs = Int(fire.timeIntervalSince1970 * 1000)
            // 27/12/2026: đơn hủy đếm riêng (chỉ biết giờ hủy, không biết hàng đã về) để số đơn hoàn khớp Tổng quan và tab Đơn
            let overdue = rows.filter { $0.k != "c" && $0.due > 0 && $0.due <= fireMs }.count
            let soon = rows.filter { $0.k != "c" && $0.due > fireMs && $0.due <= fireMs + 86_400_000 }.count
            let cancelled = rows.filter { $0.k == "c" && $0.due > 0 && $0.due <= fireMs }.count
            if overdue + soon + cancelled == 0 { continue }
            out.append(PlannedNotice(id: "summary-\(i)", title: "Đơn hoàn cần xử lý",
                                     body: "\(overdue) đơn quá hạn, \(soon) đơn sắp đến hạn" + (cancelled > 0 ? ", \(cancelled) đơn hủy chưa quét về" : ""), fire: fire))
        }
        // 8 giờ sáng mỗi ngày: kiện TikTok khách trả chưa về đang khiếu nại được (chủ dự án duyệt 01/01/2027); đặt sẵn nên app đóng vẫn báo
        for i in 0..<summaryDays {
            guard let day = calendar.date(byAdding: .day, value: i, to: start),
                  let fire = calendar.date(bySettingHour: 8, minute: 0, second: 0, of: day), fire > now,
                  let night = calendar.date(byAdding: .day, value: 1, to: day) else { continue }
            let fireMs = Int(fire.timeIntervalSince1970 * 1000), nightMs = Int(night.timeIntervalSince1970 * 1000)
            let open = rows.filter { ReturnProgress.isOpen($0, now: fireMs) }
            if open.isEmpty { continue }
            let today = open.filter { ReturnProgress.lastDay($0.ct) < nightMs }.count
            out.append(PlannedNotice(id: "claim-\(i)", title: "Khiếu nại TikTok",
                                     body: "\(open.count) đơn chưa về, đang khiếu nại được" + (today > 0 ? ", \(today) đơn nên gửi NGAY HÔM NAY" : ""), fire: fire))
        }
        return out
    }
}
