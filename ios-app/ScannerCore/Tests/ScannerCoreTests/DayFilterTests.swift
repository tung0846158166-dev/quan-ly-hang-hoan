import XCTest
@testable import ScannerCore

/// Lọc ngày hủy. Dữ liệu GIẢ.
final class DayFilterTests: XCTestCase {
    private func day(_ y: Int, _ m: Int, _ d: Int, _ h: Int = 12) -> Date {
        CloudRowMapper.vietnamCalendar.date(from: DateComponents(year: y, month: m, day: d, hour: h))!
    }
    private func row(_ rd: String) -> OrderRow { OrderRow(k: "c", c: rd, o: "DON", p: "Shopee", n: "Áo thử", co: "", sz: "", q: 1, rd: rd, due: 0, st: "") }

    private func codes(_ c: DayFilter.Choice, from: Date? = nil, to: Date? = nil) -> [String] {
        var f = DayFilter(); f.choice = c
        if let from { f.from = from }
        if let to { f.to = to }
        let rows = ["01/01/2027", "31/12/2026", "26/12/2026", "25/12/2026", "03/12/2026", "02/12/2026", ""].map(row)
        return f.apply(rows, now: day(2027, 1, 1, 23)).map { $0.rd }
    }

    func testPresets() {
        XCTAssertEqual(codes(.all).count, 7)
        XCTAssertEqual(codes(.today), ["01/01/2027"])
        XCTAssertEqual(codes(.yesterday), ["31/12/2026"])
        XCTAssertEqual(codes(.d7), ["01/01/2027", "31/12/2026", "26/12/2026"])
        XCTAssertEqual(codes(.d30), ["01/01/2027", "31/12/2026", "26/12/2026", "25/12/2026", "03/12/2026"])
        XCTAssertEqual(codes(.month), ["01/01/2027"])
    }

    func testCustomIncludesBothEndsAndAcceptsReversedDays() {
        XCTAssertEqual(codes(.custom, from: day(2026, 12, 25, 20), to: day(2026, 12, 31, 1)), ["31/12/2026", "26/12/2026", "25/12/2026"])
        XCTAssertEqual(codes(.custom, from: day(2026, 12, 31), to: day(2026, 12, 25)), ["31/12/2026", "26/12/2026", "25/12/2026"])
    }
}
