import XCTest
@testable import ScannerCore

/// Hàng bẩn / rách trên iPhone (09/12/2026). Dữ liệu GIẢ.
final class DefectReportTests: XCTestCase {
    private func r(_ id: String, _ df: String, _ at: String, n: String, co: String = "", sz: String = "", q: Int = 1, rn: String = "") -> OrderRow {
        var x = OrderRow(k: "m", c: "T-" + id, o: "O-" + id, p: "Shopee", n: n, co: co, sz: sz, q: q, rd: "", due: 0, st: "Hàng đã trả")
        x.df = df; x.dfa = at; x.rn = rn
        return x
    }

    func testFilterByMarkedDateNewestFirst() {
        let rows = [r("a", "Bẩn", "02/12/2026 08:00:00", n: "Áo"), r("b", "Rách", "07/12/2026 08:00:00", n: "Áo"),
                    r("c", "Bẩn", "20/11/2026 08:00:00", n: "Áo"), r("d", "", "", n: "Áo")]
        let f = DateFormatter(); f.dateFormat = "dd/MM/yyyy"; f.timeZone = TimeZone(identifier: "Asia/Ho_Chi_Minh")
        let dec = DefectReport.rows(rows, from: f.date(from: "01/12/2026"), to: nil)
        XCTAssertEqual(dec.map { $0.o }, ["O-b", "O-a"])
        XCTAssertEqual(DefectReport.rows(rows, from: nil, to: nil).count, 3)
    }

    func testSummaryGroupsByModelAndDefect() {
        let t = DefectReport.summary([
            r("1", "Bẩn", "x", n: "Áo thun", co: "Đen", sz: "M", q: 2),
            r("2", "Bẩn", "x", n: "Áo thun", co: "Đen", sz: "M", q: 1),
            r("3", "Rách", "x", n: "Áo thun", co: "Đen", sz: "M", q: 1),
        ])
        XCTAssertEqual(t[0], DefectReport.headers)
        XCTAssertEqual(t[1], ["1", "Áo thun", "Đen", "M", "Bẩn", "3", "2", "O-1, O-2"])
        XCTAssertEqual(t[2], ["2", "Áo thun", "Đen", "M", "Rách", "1", "1", "O-3"])
        XCTAssertEqual(t.last?[5], "4")
        XCTAssertEqual(t.last?[6], "3")
        let csv = String(decoding: DefectReport.csv(t), as: UTF8.self)
        XCTAssertTrue(csv.contains("\"O-1, O-2\""))
    }
}
