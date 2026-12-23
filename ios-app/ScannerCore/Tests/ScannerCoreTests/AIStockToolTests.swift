import XCTest
@testable import ScannerCore

/// Công cụ kho của trợ lý AI trên iPhone (chỉ đọc). Dữ liệu GIẢ.
final class AIStockToolTests: XCTestCase {
    private func sku(_ sub: String, shelf: Int = 0, loose: Int = 0, bagged: Int = 0, damaged: Int = 0, toPick: Int = 0) -> CloudStockSku {
        CloudStockSku(sub: sub, main: "M", color: "Đen", size: "L", name: "Áo FAKE", shelfCode: "A1",
                      shelf: shelf, loose: loose, bagged: bagged, damaged: damaged, toPick: toPick)
    }

    private func run(_ skus: [CloudStockSku], _ args: String) -> [String: Any] {
        let t = AIOrderTools(rows: { [] }, stockProvider: { skus })
        let r = t.execute(name: "stock_status", argsJSON: args)
        return (try? JSONSerialization.jsonObject(with: Data(r.json.utf8))) as? [String: Any] ?? [:]
    }

    func testOutLowAndToPickModes() {
        let all = [sku("A", shelf: 0), sku("B", shelf: 3), sku("C", shelf: 50), sku("D", shelf: 2, toPick: 6)]
        XCTAssertEqual(run(all, #"{"mode":"out"}"#)["count"] as? Int, 1)
        XCTAssertEqual(run(all, #"{"mode":"low"}"#)["count"] as? Int, 2)
        let pick = run(all, #"{"mode":"to_pick"}"#)
        let items = pick["items"] as? [[String: Any]] ?? []
        XCTAssertEqual(items.first?["sku"] as? String, "D")
        XCTAssertEqual(items.first?["missing"] as? Int, 4)
    }

    func testNoStockProviderGivesErrorNotInvention() {
        let t = AIOrderTools(rows: { [] })
        let r = t.execute(name: "stock_status", argsJSON: "{}")
        XCTAssertTrue(r.json.contains("error"))
    }

    func testToolIsOfferedForStockQuestionsOnly() {
        XCTAssertTrue(AIOrderTools.definitionsFor("mã nào sắp hết hàng").contains("stock_status"))
        XCTAssertFalse(AIOrderTools.definitionsFor("hôm nay hoàn bao nhiêu đơn").contains("stock_status"))
    }
}
