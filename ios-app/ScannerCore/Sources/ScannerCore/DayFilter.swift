import Foundation

/// Lọc theo ngày hủy, dùng chung cho "Đơn hủy" và "Hủy sau đóng gói" (01/01/2027). Giờ Việt Nam, tính cả hai đầu.
public struct DayFilter: Equatable, Sendable {
    public enum Choice: String, CaseIterable, Sendable {
        case all = "Mọi ngày", today = "Hôm nay", yesterday = "Hôm qua", d7 = "7 ngày", d30 = "30 ngày", month = "Tháng này", custom = "Tự chọn ngày"
    }

    public var choice: Choice = .all
    public var from = Date()
    public var to = Date()

    public init() {}

    /// nil = không lọc. Chọn ngược ngày (từ sau đến) thì tự đổi chỗ.
    public func bounds(now: Date) -> (Date, Date)? {
        let cal = CloudRowMapper.vietnamCalendar
        let today = cal.startOfDay(for: now)
        func back(_ d: Int) -> Date { cal.date(byAdding: .day, value: -d, to: today) ?? today }
        switch choice {
        case .all: return nil
        case .today: return (today, today)
        case .yesterday: return (back(1), back(1))
        case .d7: return (back(6), today)
        case .d30: return (back(29), today)
        case .month: return (cal.date(from: cal.dateComponents([.year, .month], from: today)) ?? today, today)
        case .custom:
            let a = cal.startOfDay(for: from), b = cal.startOfDay(for: to)
            return (min(a, b), max(a, b))
        }
    }

    /// Đơn không đọc được ngày hủy chỉ hiện ở "Mọi ngày".
    public func apply(_ rows: [OrderRow], now: Date) -> [OrderRow] {
        guard let (a, b) = bounds(now: now) else { return rows }
        let cal = CloudRowMapper.vietnamCalendar
        return rows.filter { r in
            guard let d = OrderStats.parseDate(r.rd, calendar: cal) else { return false }
            let day = cal.startOfDay(for: d)
            return day >= a && day <= b
        }
    }
}
