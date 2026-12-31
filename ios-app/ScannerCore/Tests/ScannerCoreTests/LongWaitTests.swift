import XCTest
@testable import ScannerCore

/// 27/12/2026: nghi thất lạc, đơn hủy cũ, chờ vào kệ. Dữ liệu GIẢ.
final class LongWaitTests: XCTestCase {
    private let day = 86_400_000
    private let now = 1_798_340_400_000

    private func row(_ id: String, k: String = "m", arrivedDaysAgo: Int = 0, pd: Bool = true, rv: Bool = false, q: Int = 1, rcd: String = "", rn: String = "") -> OrderRow {
        var r = OrderRow(k: k, c: "T-" + id, o: "O-" + id, p: "Shopee", n: "Áo", co: "", sz: "", q: q, rd: "", due: 0, st: "")
        r.ar = arrivedDaysAgo > 0 ? now - arrivedDaysAgo * day : 0
        r.pd = pd; r.rv = rv; r.rcd = rcd; r.rn = rn; r.pid = id
        if k == "c" { r.ty = "Đơn hủy"; r.ci = id }
        return r
    }

    func testSuspectLostAndOldCancel() {
        XCTAssertTrue(LongWait.isSuspectLost(row("a", arrivedDaysAgo: 8), now: now))
        XCTAssertFalse(LongWait.isSuspectLost(row("b", arrivedDaysAgo: 6), now: now))
        XCTAssertFalse(LongWait.isSuspectLost(row("c", arrivedDaysAgo: 8, pd: false), now: now))
        XCTAssertFalse(LongWait.isSuspectLost(row("d"), now: now), "chưa về shop thì không phải thất lạc tại kho")
        XCTAssertFalse(LongWait.isSuspectLost(row("e", k: "c", arrivedDaysAgo: 20), now: now))
        XCTAssertTrue(LongWait.isOldCancel(row("e", k: "c", arrivedDaysAgo: 17), now: now))
        XCTAssertFalse(LongWait.isOldCancel(row("f", k: "c", arrivedDaysAgo: 15), now: now))
        XCTAssertFalse(LongWait.isOldCancel(row("g", k: "c", arrivedDaysAgo: 40, pd: false), now: now))
    }

    // Chủ dự án duyệt 31/12/2026: TikTok đã hoàn tiền mà kho chưa nhận, kể cả khi chưa có giờ hàng về
    func testRefundedButNotReceived() throws {
        let p = try JSONDecoder().decode(CloudParcel.self, from: Data(#"{"id":"a","track":"T","platform":"TikTok","status":"Chưa về","extra":{"refundedAt":"10/12/2026 09:00"}}"#.utf8))
        var r = try XCTUnwrap(CloudRowMapper.row(p, now: Date(timeIntervalSince1970: Double(now) / 1000)))
        XCTAssertEqual(r.rf, "10/12/2026 09:00")
        XCTAssertTrue(LongWait.isSuspectLost(r, now: now))
        r.pd = false; r.rv = true
        XCTAssertFalse(LongWait.isSuspectLost(r, now: now), "đã quét nhận thì hết nghi")
        let back = try JSONDecoder().decode(OrderRow.self, from: JSONEncoder().encode(r))
        XCTAssertEqual(back.rf, r.rf)
    }

    func testWaitingForShelf() throws {
        let cal = CloudRowMapper.vietnamCalendar
        let base = try XCTUnwrap(OrderStats.parseDate("22/12/2026 02:22", calendar: cal))
        let json: [String: Any] = ["baseline": Int(base.timeIntervalSince1970 * 1000), "parcels": [["id": "done", "qty": 1], ["id": "half", "qty": 1], ["id": "part", "qty": 1]]]
        let s = CloudShelved(json: json)
        let rows = [
            row("old", pd: false, rv: true, rcd: "21/12/2026 10:00:00"),
            row("done", pd: false, rv: true, rcd: "23/12/2026 10:00:00"),
            row("half", pd: false, rv: true, q: 2, rcd: "23/12/2026 11:00:00"),
            row("part", pd: false, rv: true, q: 3, rcd: "23/12/2026 11:30:00", rn: "Áo"),
            row("new", pd: false, rv: true, rcd: "24/12/2026 09:00:00"),
            row("wait"),
        ]
        XCTAssertEqual(s.waiting(rows, calendar: cal).map { $0.cloudId }, ["new", "half"])
        XCTAssertTrue(CloudShelved(json: [:]).waiting(rows, calendar: cal).isEmpty)
    }

    func testAllReasonsPerProduct() {
        func r(_ c: String, _ n: String, _ note: String) -> OrderRow {
            var x = row(c, pd: false, rv: true); x.n = n; x.nt = note; return x
        }
        let p = ProductMetrics.compute(rows: [r("1", "Áo Polo", "Đổi ý"), r("2", "Áo Polo", "đổi ý"), r("3", "Áo Polo | Áo Polo", "Khác mô tả"), r("4", "Áo Polo", "")]).products
        XCTAssertEqual(p.count, 1)
        XCTAssertEqual(p[0].reasons.map { $0.parcels }, [2, 1])
        XCTAssertEqual(p[0].reasons.map { $0.reason }, ["Đổi ý", "Khác mô tả"])
    }
}
