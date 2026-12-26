import XCTest
@testable import ScannerCore

final class CloudStockTests: XCTestCase {
    private func sample() -> CloudStockSnapshot {
        CloudStockSnapshot(json: [
            "skus": [
                ["sub": "AO-DEN-M", "main": "AO", "color": "Đen", "size": "M", "name": "Áo thun", "shelfCode": "K12", "shelf": 3, "loose": 1, "bagged": 2, "damaged": 1, "toPick": 5],
                ["sub": "QUAN-XAM-L", "main": "QUAN", "color": "Xám", "size": "L", "name": "Quần", "shelfCode": "", "shelf": 0, "loose": 0, "bagged": 0, "damaged": 0, "toPick": 0],
            ],
            "bags": [["no": 7, "location": "Góc trái", "lines": [["sub": "AO-DEN-M", "qty": 2]]]],
        ])
    }

    func testParsesTotalsAndShortage() {
        let s = sample()
        XCTAssertEqual(s.skus.count, 2)
        XCTAssertEqual(s.skus[0].total, 6)
        XCTAssertTrue(s.skus[0].short)
        XCTAssertFalse(s.skus[1].short)
        XCTAssertEqual(s.bags[0].no, 7)
        XCTAssertEqual(s.bags[0].total, 2)
    }

    func testFindByShelfCodeThenSub() {
        let s = sample()
        XCTAssertEqual(s.find(code: " k12 ")?.sub, "AO-DEN-M")
        XCTAssertEqual(s.find(code: "quan-xam-l")?.sub, "QUAN-XAM-L")
        XCTAssertNil(s.find(code: "NOPE"))
        XCTAssertNil(s.find(code: ""))
    }

    func testSearchIgnoresDiacritics() {
        let s = sample()
        XCTAssertTrue(s.skus[0].matches("ao den"))
        XCTAssertTrue(s.skus[0].matches("K12"))
        XCTAssertFalse(s.skus[0].matches("quan"))
    }

    // 27/12/2026: tem kệ in từ máy tính và kiểm kê dần
    func testPrintedShelfLabelsAreFound() {
        let s = CloudStockSnapshot(json: ["skus": [["sub": "A", "shelfCode": "K-05"], ["sub": "B", "shelfCode": "K-12"]]])
        XCTAssertEqual(s.find(code: "QLK:K:K-05")?.sub, "A")
        XCTAssertEqual(s.find(code: "900012")?.sub, "B")
        XCTAssertEqual(s.find(code: "k-05")?.sub, "A")
        XCTAssertNil(s.find(code: "900099"))
        XCTAssertNil(s.find(code: "QLK:B:5"))
    }

    func testShelvesToCountNeverCountedFirstThenOldest() {
        let day = 86_400_000, now = 100 * 86_400_000
        let s = CloudStockSnapshot(json: ["skus": [
            ["sub": "CU", "shelfCode": "K-01", "countedAt": now - 40 * day], ["sub": "MOI", "shelfCode": "K-02", "countedAt": now - 2 * day],
            ["sub": "CHUA", "shelfCode": "K-03", "shelf": 1], ["sub": "CHUANHIEU", "shelfCode": "K-04", "shelf": 9], ["sub": "KHONGKE", "shelfCode": ""],
        ]])
        XCTAssertEqual(s.shelvesToCount(now: now).map(\.sub), ["CHUANHIEU", "CHUA", "CU"])
        XCTAssertEqual(s.countProgress(now: now).done, 1)
        XCTAssertEqual(s.countProgress(now: now).total, 4)
    }
}
