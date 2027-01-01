import Foundation

/// Đường đi của kiện TikTok khách trả (chủ dự án duyệt 01/01/2027): cloud đọc lịch sử từng bước rồi ghi sẵn các mốc và hạn khiếu nại; app chỉ hiện và nhắc.
/// Cùng quy tắc và câu chữ với máy tính `ReturnProgress`.
public enum ReturnProgress {
    public static let slowDays = 7
    public static let shipDays = 10
    private static let dayMs = 86_400_000

    /// Đã tới lúc khiếu nại được (kể cả khi đã hết hạn).
    public static func claimReached(_ r: OrderRow, now: Int) -> Bool { r.cf > 0 && r.ct > 0 && now >= r.cf }

    /// Kiện chưa về đang trong hạn khiếu nại.
    public static func isOpen(_ r: OrderRow, now: Int) -> Bool { r.ct > 0 && ClaimWindow.needs(r, now: now) && now < r.ct }

    /// Một dòng cho chi tiết đơn; rỗng = không có gì để nói. `urgent` = cần làm ngay.
    public static func describe(_ r: OrderRow, now: Int) -> (text: String, urgent: Bool) {
        let none = ("", false)
        if r.ra == 0 && r.rs == 0 { return none }
        if !r.pd {
            guard r.rs > 0, !r.isComplaint, r.rv, let d = OrderStats.parseDate(r.rcd, calendar: CloudRowMapper.vietnamCalendar) else { return none }
            let until = Int(d.timeIntervalSince1970 * 1000) + (r.rr > 0 ? 7 : 2) * dayMs
            return now < until ? ("Hàng đã về: mở kiện kiểm tra, còn \(ClaimWindow.words(until - now)) để \(r.rr > 0 ? "khiếu nại" : "từ chối").", true) : none
        }
        if r.rs == 0 {
            let day = (now - r.ra) / dayMs + 1
            return (day <= shipDays ? "Sàn chấp nhận trả hàng \(date(r.ra)), khách chưa gửi (ngày \(max(1, day))/\(shipDays))."
                : "Sàn chấp nhận trả hàng \(date(r.ra)), khách chưa gửi sau \(day - 1) ngày. Quá \(shipDays) ngày thì sàn đóng yêu cầu, khách không được hoàn tiền.", false)
        }
        if r.isComplaint { return ("Khách gửi \(date(r.rs)), kho chưa nhận.", false) }
        if r.cf == 0 || r.ct == 0 { return ("Khách gửi \(date(r.rs)), đang về.", false) }
        let delivered = r.cw == "delivered"
        let days = Int((Double(r.cf - r.rs) / Double(dayMs)).rounded())
        let what = delivered ? "Sàn báo đã giao \(date(r.cf)) mà kho chưa quét nhận." : "Khách gửi \(date(r.rs)), quá \(days) ngày chưa giao tới shop."
        if now >= r.ct { return ("\(what) Đã hết hạn khiếu nại từ \(date(r.ct)).", false) }
        if now >= r.cf {
            return ("\(what) \(delivered ? "Tìm trong kho trước, không thấy thì khiếu nại" : "Khiếu nại") \"không nhận được hàng trả\" trước \(format(r.ct, "HH:mm dd/MM")) (còn \(ClaimWindow.words(r.ct - now))).", true)
        }
        let gone = (now - r.rs) / dayMs
        return (gone >= slowDays ? "Khách gửi \(date(r.rs)), \(gone) ngày chưa về, lâu hơn bình thường. Từ \(date(r.cf)) thì khiếu nại được."
            : "Khách gửi \(date(r.rs)), đang về (ngày \(max(1, gone + 1))). Tới \(date(r.cf)) chưa về thì khiếu nại được.", false)
    }

    static func date(_ ms: Int) -> String { format(ms, "dd/MM") }

    static func format(_ ms: Int, _ pattern: String) -> String {
        let f = DateFormatter()
        f.locale = Locale(identifier: "en_US_POSIX")
        f.timeZone = TimeZone(identifier: "Asia/Ho_Chi_Minh")
        f.dateFormat = pattern
        return f.string(from: Date(timeIntervalSince1970: Double(ms) / 1000))
    }
}
