import XCTest
@testable import ScannerCore

/// 27/12/2026: hạn khiếu nại 2 ngày, danh sách Cần khiếu nại, soạn nội dung khiếu nại. Dữ liệu GIẢ, cùng ca với máy tính (ClaimAndProblemTests).
final class ClaimWindowTests: XCTestCase {
    private let hour = 3_600_000
    private let now = 1_798_340_400_000

    private func row(_ id: String, hoursAgo: Int, k: String = "m", p: String = "Shopee", pd: Bool = true, kn: String = "") -> OrderRow {
        var r = OrderRow(k: k, c: "T-" + id, o: "O-" + id, p: p, n: "Áo thử", co: "Đen", sz: "M", q: 1, rd: "", due: 0, st: "")
        r.ar = now - hoursAgo * hour; r.pd = pd; r.rv = !pd; r.kn = kn; r.pid = id
        return r
    }

    func testWords() {
        XCTAssertEqual(ClaimWindow.leftText(row("a", hoursAgo: 39), now: now), "Còn 9 giờ")
        XCTAssertEqual(ClaimWindow.leftText(row("a", hoursAgo: 21), now: now), "Còn 1 ngày 3 giờ")
        XCTAssertEqual(ClaimWindow.leftText(row("a", hoursAgo: 48), now: now - 40 * 60_000), "Còn 40 phút")
        XCTAssertEqual(ClaimWindow.leftText(row("a", hoursAgo: 120), now: now), "Hết hạn 3 ngày")
    }

    func testNeedsAndOrder() {
        let rows = [row("h90", hoursAgo: 90), row("h5", hoursAgo: 5), row("h40", hoursAgo: 40), row("h60", hoursAgo: 60),
                    row("kn", hoursAgo: 40, kn: "Đang xử lý"), row("done", hoursAgo: 40, pd: false), row("huy", hoursAgo: 40, k: "c"), row("ngoai", hoursAgo: 40, p: OffPlatform.name)]
        XCTAssertEqual(ClaimWindow.sorted(rows.filter(ClaimWindow.needs), now: now).map { $0.cloudId }, ["h40", "h5", "h60", "h90"])
    }

    func testDraftSameWordsAsPc() {
        XCTAssertEqual(ComplaintDraft.build(orderId: "DH1", track: "VD1", products: "Áo thử · Đen, M × 1", problem: "Sai hàng", note: "khách trả áo khác", arrivedAt: "26/12/2026 08:00", receivedAt: "26/12/2026 15:00"),
                       "Shop mở kiện hàng hoàn và thấy sai hàng: sản phẩm trong kiện không đúng với đơn.\n- Mã đơn hàng: DH1\n- Mã vận đơn: VD1\n- Sản phẩm trên đơn: Áo thử · Đen, M × 1\n- Sàn báo hàng về lúc: 26/12/2026 08:00\n- Shop nhận kiện lúc: 26/12/2026 15:00\n- Chi tiết: khách trả áo khác\nShop gửi kèm ảnh chụp kiện hàng. Nhờ sàn kiểm tra và bồi thường cho shop.")
        XCTAssertEqual(ComplaintDraft.build(orderId: "DH1", track: "", products: "", problem: "", note: "", arrivedAt: "", receivedAt: "26/12/2026 15:00"),
                       "Sàn báo kiện hàng hoàn đã về shop nhưng shop chưa nhận được kiện này.\n- Mã đơn hàng: DH1\nNhờ sàn kiểm tra hành trình kiện hàng và bồi thường cho shop nếu kiện thất lạc.")
    }

    func testDraftForRowUsesMarkedProblemAndFirstReason() {
        var r = row("a", hoursAgo: 5, pd: false)
        r.df = "Túi rỗng"; r.rcd = "27/12/2026 09:00:00"
        r.knn = "27/12/2026 09:01 · Đang xử lý: Túi rỗng: dán lại băng keo\n28/12/2026 10:00 · Thất bại: sàn từ chối"
        let t = ComplaintDraft.text(r)
        XCTAssertTrue(t.contains("túi rỗng"))
        XCTAssertTrue(t.contains("- Sản phẩm trên đơn: Áo thử · Đen, M × 1"))
        XCTAssertTrue(t.contains("- Chi tiết: dán lại băng keo"))
        XCTAssertFalse(t.contains("sàn từ chối"))
        r.knn = "27/12/2026 09:01 · Đang xử lý: Túi rỗng"
        XCTAssertFalse(ComplaintDraft.text(r).contains("Chi tiết"))
        XCTAssertTrue(ComplaintDraft.text(row("b", hoursAgo: 60)).hasPrefix("Sàn báo kiện hàng hoàn đã về shop"))
    }

    func testProblemCounts() {
        var a = row("1", hoursAgo: 5), b = row("2", hoursAgo: 5), c = row("3", hoursAgo: 5)
        a.df = "Bẩn"; b.df = "Sai hàng"; c.df = "Sai hàng"
        XCTAssertEqual(DefectReport.countsText([a, b, c]), "3 đơn • Sai hàng 2 • Bẩn 1")
    }
}
