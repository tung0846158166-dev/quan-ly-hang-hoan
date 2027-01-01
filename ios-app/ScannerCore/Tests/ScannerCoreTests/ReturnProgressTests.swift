import XCTest
@testable import ScannerCore

/// 01/01/2027: đường đi + hạn khiếu nại của kiện TikTok khách trả. Dữ liệu GIẢ, cùng ca với máy tính (ReturnProgressTests).
final class ReturnProgressTests: XCTestCase {
    private let cal = CloudRowMapper.vietnamCalendar
    private func ms(_ s: String) -> Int { Int(OrderStats.parseDate(s, calendar: cal)!.timeIntervalSince1970 * 1000) }
    private var now: Int { ms("01/01/2027 10:00") }

    private func row(_ id: String, _ extra: [String: String], status: String = "Chưa trả", complaint: String = "", returnedAt: String = "", recv: String = "") -> OrderRow {
        var p = CloudParcel(id: id)
        p.orderId = "DON" + id; p.track = "VD" + id; p.platform = "TikTok"; p.orderType = "Trả hàng/Hoàn tiền"; p.status = status
        p.complaintStatus = complaint; p.returnedAt = returnedAt; p.recvDate = recv
        p.extra = extra
        return CloudRowMapper.row(p, now: Date(timeIntervalSince1970: Double(now) / 1000), calendar: cal)!
    }
    private let late = ["rtAccepted": "17/12/2026 09:00", "rtShipped": "18/12/2026 09:00", "claimFrom": "01/01/2027 09:00", "claimTo": "08/01/2027 09:00", "claimWhy": "late"]
    private let delivered = ["rtAccepted": "20/12/2026 08:00", "rtShipped": "22/12/2026 08:00", "claimFrom": "27/12/2026 18:00", "claimTo": "01/01/2027 18:00", "claimWhy": "delivered"]
    private let coming = ["rtAccepted": "28/12/2026 08:00", "rtShipped": "29/12/2026 08:00", "rtRefunded": "29/12/2026 08:00", "claimFrom": "03/01/2027 08:00", "claimTo": "10/01/2027 08:00", "claimWhy": "late"]

    func testWordsForEachStep() {
        XCTAssertEqual(ReturnProgress.describe(row("1", ["rtAccepted": "30/12/2026 20:00"]), now: now).text, "Sàn chấp nhận trả hàng 30/12, khách chưa gửi (ngày 2/10).")
        XCTAssertEqual(ReturnProgress.describe(row("2", ["rtAccepted": "20/12/2026 08:00"]), now: now).text,
                       "Sàn chấp nhận trả hàng 20/12, khách chưa gửi sau 12 ngày. Quá 10 ngày thì sàn đóng yêu cầu, khách không được hoàn tiền.")
        XCTAssertEqual(ReturnProgress.describe(row("3", coming), now: now).text, "Khách gửi 29/12, đang về (ngày 4). Tới 03/01 chưa về thì khiếu nại được.")
        XCTAssertEqual(ReturnProgress.describe(row("4", ["rtShipped": "23/12/2026 08:00", "claimFrom": "06/01/2027 08:00", "claimTo": "13/01/2027 08:00", "claimWhy": "late"]), now: now).text,
                       "Khách gửi 23/12, 9 ngày chưa về, lâu hơn bình thường. Từ 06/01 thì khiếu nại được.")
        let l = ReturnProgress.describe(row("5", late), now: now)
        XCTAssertEqual(l.text, "Khách gửi 18/12, quá 14 ngày chưa giao tới shop. Khiếu nại \"không nhận được hàng trả\" trước 09:00 08/01 (còn 6 ngày 23 giờ).")
        XCTAssertTrue(l.urgent)
        XCTAssertEqual(ReturnProgress.describe(row("6", delivered), now: now).text,
                       "Sàn báo đã giao 27/12 mà kho chưa quét nhận. Tìm trong kho trước, không thấy thì khiếu nại \"không nhận được hàng trả\" trước 18:00 01/01 (còn 8 giờ).")
        XCTAssertEqual(ReturnProgress.describe(row("7", delivered), now: now + 86_400_000).text, "Sàn báo đã giao 27/12 mà kho chưa quét nhận. Đã hết hạn khiếu nại từ 01/01.")
        XCTAssertEqual(ReturnProgress.describe(row("8", delivered, status: "Hàng đã trả", recv: "31/12/2026 11:00:00"), now: now).text, "Hàng đã về: mở kiện kiểm tra, còn 1 ngày 1 giờ để từ chối.")
        XCTAssertEqual(ReturnProgress.describe(row("9", coming, status: "Hàng đã trả", recv: "31/12/2026 11:00:00"), now: now).text, "Hàng đã về: mở kiện kiểm tra, còn 6 ngày 1 giờ để khiếu nại.")
        XCTAssertEqual(ReturnProgress.describe(row("10", [:]), now: now).text, "")
    }

    func testNeedsClaimUsesTikTokWindowNotArrival() {
        // TikTok: hạn theo mốc sàn, kể cả khi có giờ "về shop"; chưa tới hạn thì chưa nhắc
        let rows = [row("late", late), row("giao", delivered, returnedAt: "27/12/2026 18:00"), row("dang-ve", coming, returnedAt: "31/12/2026 08:00"),
                    row("kn", late, complaint: "Đang xử lý"), row("da-nhan", late, status: "Hàng đã trả", recv: "31/12/2026 11:00:00")]
        XCTAssertEqual(ClaimWindow.sorted(rows.filter { ClaimWindow.needs($0, now: now) }, now: now).map { $0.cloudId }, ["giao", "late"])
        XCTAssertEqual(ClaimWindow.leftText(rows[1], now: now), "Còn 8 giờ")
        XCTAssertTrue(LongWait.isSuspectLost(rows[0], now: now))
        XCTAssertFalse(LongWait.isSuspectLost(rows[2], now: now))
    }

    func testMorningNotice() {
        let plan = NotificationPlanner.plan(rows: [row("a", late), row("b", delivered), row("c", coming), row("d", late, complaint: "Đang xử lý")],
                                            now: Date(timeIntervalSince1970: Double(ms("01/01/2027 07:00")) / 1000), calendar: cal)
        XCTAssertEqual(plan.first { $0.id == "claim-0" }?.body, "1 đơn chưa về, đang khiếu nại được, 1 đơn hết hạn HÔM NAY")   // 8 giờ: chỉ b (a mở lúc 9 giờ)
        XCTAssertEqual(plan.first { $0.id == "claim-1" }?.body, "1 đơn chưa về, đang khiếu nại được")
        XCTAssertEqual(plan.first { $0.id == "claim-3" }?.body, "2 đơn chưa về, đang khiếu nại được")
        XCTAssertEqual(plan.first { $0.id == "claim-0" }?.fire, Date(timeIntervalSince1970: Double(ms("01/01/2027 08:00")) / 1000))
        XCTAssertTrue(NotificationPlanner.plan(rows: [row("c", coming)], now: Date(timeIntervalSince1970: Double(ms("30/12/2026 07:00")) / 1000), calendar: cal).first { $0.id == "claim-0" } == nil)
    }

    func testDraftTellsWhatReallyHappened() {
        XCTAssertTrue(ComplaintDraft.text(row("a", late)).contains("khách đã gửi trả hàng lúc 18/12/2026 09:00 nhưng tới nay shop chưa nhận được kiện này"))
        XCTAssertTrue(ComplaintDraft.text(row("b", delivered)).contains("TikTok Shop báo kiện hoàn đã về shop lúc 27/12/2026 18:00 nhưng shop chưa nhận được"))
    }
}
