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

    // 29/12/2026: mua 2 món CÙNG TÊN khác màu, khách trả 1: mọi màn hình chỉ tính món được trả
    private func row(_ items: String, partial: Bool = false) -> OrderRow {
        let json = "{\"id\":\"a1\",\"track\":\"T1\",\"orderId\":\"O1\",\"platform\":\"TikTok\",\"status\":\"Chưa về\",\"isPartialReturn\":\(partial),\"items\":" + items + "}"
        return CloudRowMapper.row(try! JSONDecoder().decode(CloudParcel.self, from: Data(json.utf8)), now: Date())!
    }

    func testRowSameNameTwoColorsOnlyReturnedOneCounts() {
        let r = row(#"[{"product":"RONAN","color":"Nâu","size":"L","qty":1,"returnedQty":0},{"product":"RONAN","color":"Hồng","size":"M","qty":1,"returnedQty":1}]"#, partial: true)
        XCTAssertEqual(r.ri, "0,1")
        XCTAssertEqual(ProductMetrics.productLines(for: r).map { $0.isReturned }, [false, true])
        XCTAssertEqual(ProductMetrics.scanText(r), "Hoàn 1 cái: RONAN · Hồng · M")
        XCTAssertEqual(ProductMetrics.countedItems(r).count, 1)
        XCTAssertEqual(RowsCache.decode(RowsCache.encode([r]), now: Date())?.first?.ri, "0,1")
    }

    func testRowBothReturnedShowsTwo() {
        let r = row(#"[{"product":"RONAN","color":"Nâu","size":"L","qty":1,"returnedQty":1},{"product":"RONAN","color":"Hồng","size":"M","qty":1,"returnedQty":1}]"#)
        XCTAssertEqual(r.ri, "")
        XCTAssertEqual(ProductMetrics.productLines(for: r).map { $0.isReturned }, [true, true])
        XCTAssertEqual(ProductMetrics.scanText(r), "2 cái: RONAN · Nâu · L | RONAN · Hồng · M")
    }

    func testRowPartialUnknownAndQuantityPartial() {
        let unknown = row(#"[{"product":"A","qty":1},{"product":"B","qty":1}]"#, partial: true)
        XCTAssertEqual(ProductMetrics.scanText(unknown), "Chưa rõ trả món nào (kiện có 2 cái): A | B")
        let one = row(#"[{"product":"A","color":"Đen","size":"M","qty":3,"returnedQty":1}]"#, partial: true)
        XCTAssertEqual(ProductMetrics.scanText(one), "Hoàn 1 cái: A · Đen · M")
        let single = row(#"[{"product":"A","qty":1,"returnedQty":1}]"#)
        XCTAssertEqual(ProductMetrics.scanText(single), "A")
    }

    // Khách gửi trả 2 món bằng 2 kiện: quét kiện nào chỉ hiện món của kiện đó
    func testTwoParcelsEachShowTheirOwnItem() {
        let first = row(#"[{"product":"RONAN","color":"Nâu","size":"L","qty":1,"returnedQty":1},{"product":"RONAN","color":"Hồng","size":"M","qty":1,"returnedQty":0}]"#)
        let second = row(#"[{"product":"RONAN","color":"Nâu","size":"L","qty":1,"returnedQty":0},{"product":"RONAN","color":"Hồng","size":"M","qty":1,"returnedQty":1}]"#, partial: true)
        XCTAssertEqual(ProductMetrics.scanText(first), "Hoàn 1 cái: RONAN · Nâu · L")
        XCTAssertEqual(ProductMetrics.scanText(second), "Hoàn 1 cái: RONAN · Hồng · M")
    }
}
