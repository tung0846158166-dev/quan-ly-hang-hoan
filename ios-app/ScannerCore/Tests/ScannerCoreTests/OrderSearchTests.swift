import XCTest
@testable import ScannerCore

/// 01/01/2027: bộ lọc tab Đơn làm lại. Dữ liệu GIẢ.
final class OrderSearchTests: XCTestCase {
    private let now = 1_798_340_400_000
    private let hour = 3_600_000

    private func row(_ c: String, k: String = "m", p: String = "Shopee", pd: Bool = true, hoursAgo: Int = 0, n: String = "Áo thử", kn: String = "", wl: Bool = false, rd: String = "20/12/2026") -> OrderRow {
        var r = OrderRow(k: k, c: c, o: "DON" + c, p: p, n: n, co: "Đen", sz: "M", q: 1, rd: rd, due: 0, st: "")
        r.pd = pd; r.rv = !pd; r.kn = kn; r.wl = wl
        if hoursAgo > 0 { r.ar = now - hoursAgo * hour; r.lv = hoursAgo >= 24 ? 2 : hoursAgo >= 12 ? 1 : 0 } else { r.lv = 0 }
        return r
    }

    private var rows: [OrderRow] {
        [row("VE0001"), row("CHO001", hoursAgo: 30), row("CHO002", p: "TikTok Shop", hoursAgo: 13), row("NHAN01", pd: false, hoursAgo: 50),
         row("HUY001", k: "c", n: "Quần thử"), row("LUU001", k: "a", pd: false, kn: "Thành công"), row("KN0001", p: "TikTok Shop", hoursAgo: 40, kn: "Đang xử lý", wl: true)]
    }

    private func codes(_ edit: (inout OrderSearch) -> Void) -> [String] {
        var s = OrderSearch(); edit(&s)
        return s.run(rows, now: now).shown.map { $0.c }
    }

    func testEachQuestion() {
        XCTAssertEqual(codes { _ in }, ["VE0001", "CHO001", "CHO002", "NHAN01", "KN0001"])
        XCTAssertEqual(codes { $0.status = .incoming }, ["VE0001"])
        XCTAssertEqual(codes { $0.status = .waiting }, ["CHO001", "CHO002", "KN0001"])
        XCTAssertEqual(codes { $0.status = .received }, ["NHAN01"])
        XCTAssertEqual(codes { $0.status = .overdue }, ["CHO001", "KN0001"])
        XCTAssertEqual(codes { $0.status = .soon }, ["CHO002"])
        XCTAssertEqual(codes { $0.status = .needClaim }, ["CHO001", "CHO002"])      // gấp nhất lên đầu, không gồm đơn đã khiếu nại
        XCTAssertEqual(codes { $0.kind = .cancelled }, ["HUY001"])
        XCTAssertEqual(codes { $0.kind = .archived }, ["LUU001"])
        XCTAssertEqual(codes { $0.status = .complaint }, ["LUU001", "KN0001"])      // khiếu nại: gồm cả lưu trữ
        XCTAssertEqual(codes { $0.status = .watch }, ["KN0001"])
    }

    func testCombinesAndCountsMatchTheList() {
        XCTAssertEqual(codes { $0.status = .waiting; $0.platform = "TikTok" }, ["CHO002", "KN0001"])
        XCTAssertEqual(codes { $0.kind = .cancelled; $0.status = .received }, [])
        for k in OrderKind.allCases {
            for f in OrderFilter.allCases {
                var s = OrderSearch(); s.kind = k; s.status = f
                let out = s.run(rows, now: now)
                XCTAssertEqual(out.counts[f] ?? 0, out.shown.count, "\(k) \(f)")
            }
        }
    }

    func testCodeSearchIgnoresFilters() {
        XCTAssertEqual(codes { $0.text = "HUY001" }, ["HUY001"])
        XCTAssertEqual(codes { $0.text = " LUU001 "; $0.status = .pending; $0.platform = "TikTok" }, ["LUU001"])
        XCTAssertFalse(OrderSearch.looksLikeCode("áo polo 2026"))
        XCTAssertFalse(OrderSearch.looksLikeCode("premium"))
        XCTAssertFalse(OrderSearch.looksLikeCode("12345"))
    }

    func testWordSearchTellsWhatTheFilterHides() {
        var s = OrderSearch(); s.text = "thử"
        let out = s.run(rows, now: now)
        XCTAssertEqual((out.shown.count, out.outside).0, 5)
        XCTAssertEqual(out.outside, 2)               // đơn hủy + lưu trữ
        s.everywhere = true
        XCTAssertEqual(s.run(rows, now: now).shown.count, 7)
        s.text = ""                                  // xóa chữ tìm: bộ lọc có hiệu lực lại
        XCTAssertEqual(s.run(rows, now: now).shown.count, 5)
    }

    func testDateRange() {
        let cal = CloudRowMapper.vietnamCalendar
        let d = cal.startOfDay(for: OrderStats.parseDate("21/12/2026", calendar: cal)!)
        var s = OrderSearch(); s.range = (d, d)
        XCTAssertEqual(s.run([row("A"), row("B", rd: "21/12/2026"), row("C", rd: "")], now: now).shown.map { $0.c }, ["B"])
    }
}
