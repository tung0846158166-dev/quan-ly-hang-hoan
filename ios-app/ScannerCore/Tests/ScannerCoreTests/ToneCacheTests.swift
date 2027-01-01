import XCTest
@testable import ScannerCore

final class ToneCacheTests: XCTestCase {
    func testRemoveTonesSameResultFirstAndCachedCall() {
        let a = ProductMetrics.removeTones("Áo Khoác ĐEN Lavi Studio")
        let b = ProductMetrics.removeTones("Áo Khoác ĐEN Lavi Studio")
        XCTAssertEqual(a, "ao khoac den lavi studio")
        XCTAssertEqual(a, b)
        XCTAssertEqual(ProductMetrics.removeTones(""), "")
        XCTAssertEqual(ProductMetrics.groupKey("Áo Polo - Premium"), "aopolopremium")
    }

    func testRemoveTonesIsSafeFromManyThreads() {
        let names = (0..<50).map { "Áo mẫu \($0) Đỏ" }
        DispatchQueue.concurrentPerform(iterations: 400) { i in
            let n = names[i % names.count]
            XCTAssertEqual(ProductMetrics.removeTones(n), "ao mau \(i % names.count) do")
        }
    }

    func testCancelAfterPrepStillDetectedWithAndWithoutTones() {
        func row(_ ps: String) -> OrderRow {
            var r = OrderRow(k: "m", c: "X", o: "O", p: "Shopee", n: "", co: "", sz: "", q: 1, rd: "", due: 0, st: "")
            r.ps = ps
            return r
        }
        XCTAssertTrue(row("Huỷ sau chuẩn bị · Đã huỷ").isCancelAfterPrep)
        XCTAssertTrue(row("huy sau chuan bi").isCancelAfterPrep)
        XCTAssertFalse(row("Huỷ trước chuẩn bị").isCancelAfterPrep)
        XCTAssertFalse(row("").isCancelAfterPrep)
        XCTAssertTrue(row("Huỷ sau đóng gói · Đã huỷ").isCancelAfterPrep)
        XCTAssertTrue(row("Huỷ sau đóng gói · Đã huỷ").isCancelAfterPacking)
        XCTAssertFalse(row("Huỷ sau chuẩn bị · Đã huỷ").isCancelAfterPacking)
    }
}
