import Foundation

/// Đường đi của kiện TikTok khách trả (chủ dự án duyệt 01/01/2027): cloud đọc lịch sử từng bước rồi ghi sẵn các mốc và hạn khiếu nại; app chỉ hiện và nhắc.
/// Cùng quy tắc và câu chữ với máy tính `ReturnProgress`.
public enum ReturnProgress {
    public static let slowDays = 7
    public static let shipDays = 10
    private static let dayMs = 86_400_000

    /// Đã tới lúc khiếu nại được (kể cả khi đã hết hạn).
    public static func claimReached(_ r: OrderRow, now: Int) -> Bool { r.cw == "reviewed" || r.cf > 0 && r.ct > 0 && now >= r.cf }

    /// Kiện chưa về đang trong hạn khiếu nại.
    public static func isOpen(_ r: OrderRow, now: Int) -> Bool { r.ct > 0 && ClaimWindow.needs(r, now: now) && now < r.ct }

    /// Ngày nên khiếu nại xong (đầu ngày): sớm hơn hạn muộn nhất MỘT ngày, vì sàn đếm theo ngày lịch và mốc giao chỉ suy ra được (02/01/2027).
    public static func lastDay(_ claimTo: Int) -> Int { startOfDay(claimTo) - dayMs }
    static let estimate = "hạn dự kiến, hạn đúng xem trên Seller Center"
    private static func startOfDay(_ ms: Int) -> Int { (ms + 7 * 3_600_000) / dayMs * dayMs - 7 * 3_600_000 }   // giờ Việt Nam
    private static func by(_ claimTo: Int, _ now: Int) -> String {
        (startOfDay(now) < lastDay(claimTo) ? "trước hết ngày \(date(lastDay(claimTo)))" : "NGAY HÔM NAY") + " (\(estimate))"
    }

    /// Chữ ngắn cho danh sách; không đếm giờ vì hạn là dự kiến.
    public static func dueText(_ claimTo: Int, now: Int) -> String {
        now >= claimTo ? "Dự kiến hết \(date(claimTo))" : startOfDay(now) < lastDay(claimTo) ? "Đến \(date(lastDay(claimTo))) (dự kiến)" : "Làm ngay hôm nay"
    }

    /// Một dòng cho chi tiết đơn; rỗng = không có gì để nói. `urgent` = cần làm ngay.
    public static func describe(_ r: OrderRow, now: Int) -> (text: String, urgent: Bool) {
        let none = ("", false)
        if r.ra == 0 && r.rs == 0 { return none }
        if !r.pd {
            guard r.rs > 0, !r.isComplaint, r.rv, let d = OrderStats.parseDate(r.rcd, calendar: CloudRowMapper.vietnamCalendar) else { return none }
            if r.cw == "reviewed" { return none }
            let got = Int(d.timeIntervalSince1970 * 1000)
            if r.rr == 0 { return now < got + 2 * dayMs ? ("Hàng đã về: mở kiện kiểm tra ngay, loại đơn này sàn chỉ cho 2 ngày từ lúc giao để từ chối.", true) : none }
            let until = r.cw == "delivered" && r.ct > 0 ? min(got + 7 * dayMs, r.ct) : got + 7 * dayMs
            return now < until ? ("Hàng đã về: mở kiện kiểm tra, có vấn đề thì khiếu nại \(by(until, now)).", true) : none
        }
        if r.rs == 0 {
            let day = (now - r.ra) / dayMs + 1
            return (day <= shipDays ? "Sàn chấp nhận trả hàng \(date(r.ra)), khách chưa gửi (ngày \(max(1, day))/\(shipDays))."
                : "Sàn chấp nhận trả hàng \(date(r.ra)), khách chưa gửi sau \(day - 1) ngày. Quá \(shipDays) ngày thì sàn đóng yêu cầu, khách không được hoàn tiền.", false)
        }
        if r.isComplaint { return ("Khách gửi \(date(r.rs)), kho chưa nhận.", false) }
        if r.cw == "reviewed" {
            return ("Sàn báo đã giao mà kho chưa quét nhận. Loại đơn này shop chỉ có 2 ngày để từ chối, sàn đã tự duyệt. Tìm trong kho ngay; không thấy thì vào Seller Center xem còn nút Khiếu nại không.", true)
        }
        if r.cf == 0 || r.ct == 0 { return ("Khách gửi \(date(r.rs)), đang về.", false) }
        let delivered = r.cw == "delivered"
        let days = Int((Double(r.cf - r.rs) / Double(dayMs)).rounded())
        let sent = (r.ra > 0 ? "Sàn duyệt trả \(date(r.ra)), khách gửi " : "Khách gửi ") + date(r.rs)
        let late = "quá \(days) ngày chưa giao tới shop"
        let what: String
        if delivered { what = "Sàn báo đã giao khoảng \(date(r.cf)) mà kho chưa quét nhận." }
        else if r.rr == 0 { what = "\(sent), \(late)." }
        else if r.rr < r.cf - 3_600_000 { what = "\(sent) và được hoàn tiền trước, \(late)." }
        else { what = "\(sent), \(late) nên sàn hoàn tiền \(date(r.rr))." }
        if now >= r.ct { return ("\(what) Hạn khiếu nại dự kiến đã qua \(date(r.ct)); vào Seller Center xem còn nút Khiếu nại không.", false) }
        if now >= r.cf {
            return ("\(what) \(delivered ? "Tìm trong kho trước, không thấy thì khiếu nại" : "Khiếu nại") \"không nhận được hàng trả\" \(by(r.ct, now)).", true)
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
