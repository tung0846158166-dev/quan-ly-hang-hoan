import XCTest
@testable import ScannerCore

/// Quét nhận kiện chưa có tên sản phẩm thì phải nhập thêm tên + màu + size (chủ dự án 24/12/2026). Dữ liệu GIẢ.
final class ProductInfoRuleTests: XCTestCase {
    private func result(_ o: CloudScanResult.Outcome, _ items: String?) -> CloudScanResult {
        var parcel: CloudParcel?
        if let items {
            parcel = try! JSONDecoder().decode(CloudParcel.self, from: Data(("{\"id\":\"a1\",\"items\":" + items + "}").utf8))
        }
        return CloudScanResult(outcome: o, ack: true, message: "", parcel: parcel, receivedBy: nil, receivedAt: nil)
    }

    func testNoItemsOrBlankNameNeedsInfo() {
        XCTAssertTrue(ProductInfoRule.needsInfo(result(.received, "[]")))
        XCTAssertTrue(ProductInfoRule.needsInfo(result(.received, #"[{"product":"  ","qty":1}]"#)))
        XCTAssertTrue(ProductInfoRule.needsInfo(result(.alreadyReceived, "[]")), "quét trùng mà vẫn thiếu thì vẫn nhắc nhập")
    }

    func testHasNameDoesNotNeedInfo() {
        XCTAssertFalse(ProductInfoRule.needsInfo(result(.received, #"[{"product":"Áo A","qty":1}]"#)))
    }

    func testOtherOutcomesNeverAskForInfo() {
        for o in [CloudScanResult.Outcome.ambiguous, .notFound, .needsManualCheck, .error] {
            XCTAssertFalse(ProductInfoRule.needsInfo(result(o, "[]")))
        }
        XCTAssertFalse(ProductInfoRule.needsInfo(result(.received, nil)), "không có kiện thì không có gì để nhập")
    }

    func testValidationRequiresAllThreeFields() {
        XCTAssertNil(ProductInfoRule.validate(product: "Áo A", color: "Đen", size: "M"))
        XCTAssertNotNil(ProductInfoRule.validate(product: " ", color: "Đen", size: "M"))
        XCTAssertNotNil(ProductInfoRule.validate(product: "Áo A", color: "", size: "M"))
        XCTAssertNotNil(ProductInfoRule.validate(product: "Áo A", color: "Đen", size: "  "))
    }

    func testOpShape() {
        let op = CloudOps.setItemInfo(id: "p1", product: " Áo A ", color: "Đen", size: "M")
        XCTAssertEqual(op["type"] as? String, "setItemInfo")
        XCTAssertEqual(op["id"] as? String, "p1")
        XCTAssertEqual(op["product"] as? String, "Áo A")
        XCTAssertEqual(op["color"] as? String, "Đen")
        XCTAssertEqual(op["size"] as? String, "M")
    }
}
