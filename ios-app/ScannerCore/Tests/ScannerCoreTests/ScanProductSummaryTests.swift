import XCTest
@testable import ScannerCore

final class ScanProductSummaryTests: XCTestCase {
    private func result(_ o: CloudScanResult.Outcome, _ items: String?) -> CloudScanResult {
        var parcel: CloudParcel?
        if let items {
            let json = "{\"id\":\"a1\",\"items\":" + items + "}"
            parcel = try! JSONDecoder().decode(CloudParcel.self, from: Data(json.utf8))
        }
        return CloudScanResult(outcome: o, ack: true, message: "", parcel: parcel, receivedBy: nil, receivedAt: nil)
    }

    func testOnlyReturnedLinesWithReturnedQty() {
        let s = ScanProductSummary.make(result(.received, #"[{"product":"Áo A","color":"Đen","size":"M","qty":3,"returnedQty":1},{"product":"Quần B","qty":1,"returnedQty":0}]"#))
        XCTAssertEqual(s?.lines, [ScanProductSummary.Line(name: "Áo A", variant: "Đen · M", qty: 1)])
        XCTAssertEqual(s?.title, "Hoàn về: 1 sản phẩm")
    }

    func testUnknownReturnedShowsWholeParcelAndSaysSo() {
        let s = ScanProductSummary.make(result(.alreadyReceived, #"[{"product":"Áo A","size":"M","qty":2},{"product":"Quần B","qty":1}]"#))
        XCTAssertEqual(s?.knownReturned, false)
        XCTAssertEqual(s?.title, "Trong kiện: 3 sản phẩm")
    }

    func testPartialReturnWithoutMarksDoesNotClaimWholeParcelReturned() {
        let json = #"{"id":"a1","isPartialReturn":true,"items":[{"product":"Áo A","size":"M","qty":1},{"product":"Quần B","qty":1}]}"#
        let parcel = try! JSONDecoder().decode(CloudParcel.self, from: Data(json.utf8))
        let s = ScanProductSummary.make(CloudScanResult(outcome: .received, ack: true, message: "", parcel: parcel, receivedBy: nil, receivedAt: nil))
        XCTAssertEqual(s?.knownReturned, false)
        XCTAssertEqual(s?.partialUnknown, true)
        XCTAssertEqual(s?.title, "Hoàn một phần, chưa rõ món nào · kiện có 2 sản phẩm")
    }

    func testSameVariantIsSummed() {
        let s = ScanProductSummary.make(result(.received, #"[{"product":"Áo A","size":"M","qty":1,"returnedQty":1},{"product":"Áo A","size":"M","qty":1,"returnedQty":1}]"#))
        XCTAssertEqual(s?.lines.count, 1)
        XCTAssertEqual(s?.total, 2)
    }

    func testNothingForOtherOutcomesOrEmpty() {
        XCTAssertNil(ScanProductSummary.make(result(.notFound, nil)))
        XCTAssertNil(ScanProductSummary.make(result(.needsManualCheck, #"[{"product":"Áo A","qty":1}]"#)))
        XCTAssertNil(ScanProductSummary.make(result(.received, "[]")))
    }

    private func parcelResult(_ json: String) -> CloudScanResult {
        let parcel = try! JSONDecoder().decode(CloudParcel.self, from: Data(json.utf8))
        return CloudScanResult(outcome: .received, ack: true, message: "", parcel: parcel, receivedBy: nil, receivedAt: nil)
    }

    func testReturnOrderShowsKindAndReason() {
        let s = ScanProductSummary.make(parcelResult(#"{"id":"a1","orderType":"Trả hàng/Hoàn tiền","extra":{"returnReason":"Thay đổi ý định"},"items":[{"product":"Áo A","qty":1,"returnedQty":1}]}"#))
        XCTAssertEqual(s?.kind, "Đơn hoàn · Trả hàng/Hoàn tiền")
        XCTAssertEqual(s?.cancelled, false)
        XCTAssertEqual(s?.reason, "Thay đổi ý định")
    }

    func testCancelledOrderWithoutItemsStillReportsKind() {
        let s = ScanProductSummary.make(parcelResult(#"{"id":"a1","orderType":"Đơn hủy","platformStatus":"Huỷ sau chuẩn bị · Đã huỷ","items":[]}"#))
        XCTAssertEqual(s?.kind, "Đơn hủy")
        XCTAssertEqual(s?.cancelled, true)
        XCTAssertEqual(s?.reason, "Huỷ sau chuẩn bị · Đã huỷ")
        XCTAssertEqual(s?.title, "Đơn hủy")
    }

    func testUnknownTypeFallsBackToPlainReturn() {
        let s = ScanProductSummary.make(parcelResult(#"{"id":"a1","items":[{"product":"Áo A","qty":1}]}"#))
        XCTAssertEqual(s?.kind, "Đơn hoàn")
        XCTAssertEqual(s?.reason, "")
    }
}
