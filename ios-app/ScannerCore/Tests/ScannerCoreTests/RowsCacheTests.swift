import XCTest
@testable import ScannerCore

final class RowsCacheTests: XCTestCase {
    private let now = Date(timeIntervalSince1970: 1_800_000_000)

    func testRoundTripKeepsEveryField() throws {
        var r = OrderRow(k: "c", c: "TEST1", o: "O1", p: "Shopee", n: "Áo | Quần\ndòng 2", co: "Đen", sz: "M", q: 3, rd: "01/02/2026", due: 0, st: "Đơn hủy")
        r.ty = "Đơn hủy"; r.pre = true; r.pd = false; r.rv = true; r.wl = true; r.wr = "lý do"; r.nt = "ghi chú"; r.rcd = "02/02/2026"; r.lv = 0
        r.ci = "id1"; r.pid = "id1"; r.ps = "Đã hủy"; r.x = "A B"; r.rw = 5; r.rws = 2; r.ar = 7; r.rn = "Áo"; r.pr = 9; r.cr = "SPX"
        r.kn = "Đang xử lý"; r.kna = "a"; r.knn = "b"; r.knd = "d"; r.df = "Rách"; r.dfa = "e"; r.ri = "1,0"; r.sb = "Gửi 2 kiện, nhận 1/2"; r.rf = "f"
        r.ra = 11; r.rs = 12; r.rr = 13; r.cf = 14; r.ct = 15; r.cw = "late"
        let plain = OrderRow(k: "m", c: "TEST2", o: "", p: "", n: "", co: "", sz: "", q: 1, rd: "", due: 0, st: "")
        XCTAssertEqual(RowsCache.decode(RowsCache.encode([r, plain]), now: now), [r, plain])
        // thêm trường vào OrderRow thì phải thêm vào RowsCache (và tăng phiên bản)
        XCTAssertEqual(Mirror(reflecting: r).children.count, 45)
    }

    func testAlertRecomputedAndCorruptRejected() throws {
        var r = OrderRow(k: "m", c: "T", o: "", p: "", n: "", co: "", sz: "", q: 1, rd: "", due: 1_800_000_000_000 - 1, st: "")
        r.lv = 0
        let d = RowsCache.encode([r])
        XCTAssertEqual(RowsCache.decode(d, now: now)?.first?.lv, 2)
        XCTAssertNil(RowsCache.decode(d.dropLast(3), now: now))
        XCTAssertNil(RowsCache.decode(Data("khac".utf8), now: now))
    }

    func testStoreCacheClearedOnReset() throws {
        let url = FileManager.default.temporaryDirectory.appendingPathComponent(UUID().uuidString + ".json")
        let s = CloudParcelStore(fileURL: url)
        var p = CloudParcel(id: "a"); p.track = "TRK1"
        s.upsertLocal(p)
        let rows = s.rows(now: now)
        s.saveRows(rows)
        XCTAssertEqual(CloudParcelStore(fileURL: url, deferLoad: true).cachedRows(now: now)?.map { $0.cloudId }, ["a"])
        s.reset()
        XCTAssertNil(s.cachedRows(now: now))
        s.saveRows(rows)                       // lượt ghi chạy muộn sau khi bỏ ghép: không được ghi lại
        XCTAssertNil(s.cachedRows(now: now))
    }

    func testScanTimeRangeInclusiveMinutes() {
        let r = ScanTimeRange(from: now.addingTimeInterval(3600), to: now)   // đảo đầu vẫn đúng
        let ms = 1_800_000_000_000
        XCTAssertTrue(r.contains(ms)); XCTAssertTrue(r.contains(ms + 3_600_000 + 59_000))
        XCTAssertFalse(r.contains(ms - 1)); XCTAssertFalse(r.contains(ms + 3_660_000))
    }
}
