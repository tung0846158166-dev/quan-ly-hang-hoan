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
        XCTAssertEqual(ClaimWindow.sorted(rows.filter { ClaimWindow.needs($0, now: now) }, now: now).map { $0.cloudId }, ["h40", "h5", "h60", "h90"])
    }

    func testDraftSameWordsAsPc() {
        XCTAssertEqual(ComplaintDraft.build(orderId: "DH1", track: "VD1", platform: "Shopee", products: "Áo thử Đen M", problem: "Sai hàng", note: "", arrivedAt: "26/12/2026 08:00"),
                       "Đơn DH1 (mã hoàn VD1): Khách đặt Áo thử Đen M nhưng kiện hoàn nguyên niêm phong bị tráo thành 1 sản phẩm khác. Đề nghị Shopee kiểm tra và bồi hoàn cho shop.")
        XCTAssertEqual(ComplaintDraft.build(orderId: "DH1", track: "VD1", platform: "TikTok", products: "Áo thử", problem: "Rách", note: "Rách ở tay áo.", arrivedAt: ""),
                       "Đơn DH1 (mã hoàn VD1): Khách đặt Áo thử nhưng sản phẩm hoàn về bị rách, không bán lại được. Rách ở tay áo. Đề nghị TikTok kiểm tra và bồi hoàn cho shop.")
        XCTAssertEqual(ComplaintDraft.build(orderId: "DH1", track: "", platform: "Shopee", products: "Áo thử", problem: "", note: "", arrivedAt: "26/12/2026 08:00"),
                       "Đơn DH1: Khách đặt Áo thử, Shopee báo kiện hoàn đã về shop lúc 26/12/2026 08:00 nhưng shop chưa nhận được kiện này. Đề nghị Shopee kiểm tra hành trình kiện hàng và bồi hoàn cho shop.")
    }

    func testQuickReasonsSameAsPc() {
        let all = ClaimReasons.forClaim(received: false)
        XCTAssertEqual(all.first, ClaimReasons.refunded)
        XCTAssertEqual(ClaimReasons.forClaim(received: true).first, "Sai hàng")
        XCTAssertEqual(ClaimReasons.pick("", "Rách", options: all), "Rách")
        XCTAssertEqual(ClaimReasons.pick("Rách: ở tay áo", "Bẩn", options: all), "Bẩn: ở tay áo")
        XCTAssertEqual(ClaimReasons.pick("dính sơn", "Bẩn", options: all), "Bẩn: dính sơn")
        XCTAssertEqual(ClaimReasons.pick("Bẩn: ở tay áo", "Bẩn", options: all), "ở tay áo")
        XCTAssertEqual(ClaimReasons.split("Rách tay áo").reason, "")
        XCTAssertTrue(ClaimReasons.forStatus("Thất bại", received: true).contains("Sàn từ chối"))
        var r = row("a", hoursAgo: 60)
        XCTAssertEqual(ClaimReasons.suggest(r), ClaimReasons.delivered)
        XCTAssertTrue(ComplaintDraft.text(r, reason: ClaimReasons.refunded).contains("Khách đặt Áo thử Đen M, Shopee đã hoàn tiền cho khách nhưng tới nay shop chưa nhận được hàng trả. Đề nghị Shopee kiểm tra hành trình"))
        r.knn = "27/12/2026 09:01 · Đang xử lý: Mất kiện: đã hỏi bưu cục\n28/12/2026 10:00 · Thất bại: Sàn từ chối"
        XCTAssertTrue(ComplaintDraft.text(r).contains("M, kiện hoàn bị thất lạc, tới nay shop chưa nhận được. đã hỏi bưu cục. Đề nghị"))
        r.rs = 1; r.rr = 1; r.cw = "late"
        XCTAssertEqual(ClaimReasons.suggest(r), ClaimReasons.refunded)
        var got = row("b", hoursAgo: 5, pd: false)
        got.rcd = "27/12/2026 09:00:00"; got.rv = true
        got.knn = "27/12/2026 09:01 · Đang xử lý: Rách: ở tay áo"
        XCTAssertTrue(ComplaintDraft.text(got).contains("M nhưng sản phẩm hoàn về bị rách, không bán lại được. ở tay áo. Đề nghị Shopee kiểm tra và bồi hoàn"))
        got.knn = "27/12/2026 09:01 · Đang xử lý: " + ClaimReasons.refunded
        XCTAssertFalse(ComplaintDraft.text(got).contains("chưa nhận được"))
    }

    func testDraftIsAlwaysUnder500Characters() {
        let many = Array(repeating: "Áo thử rất dài Xanh Nâu L", count: 40).joined(separator: ", ")
        let talk = Array(repeating: "dán lại băng keo", count: 60).joined(separator: " ")
        for kind in ClaimReasons.forClaim(received: true) + ["", ComplaintDraft.unspecified] {
            for (p, n) in [(many, ""), ("Áo thử", talk), (many, talk)] {
                let t = ComplaintDraft.build(orderId: "261220AAAAAAAA", track: "SPXVN00000000000C", platform: "Shopee", products: p, problem: kind, note: n, arrivedAt: "26/12/2026 08:00")
                XCTAssertLessThan(t.count, 500, kind)
                XCTAssertTrue(t.hasSuffix("bồi hoàn cho shop."), kind)
            }
        }
    }

    func testDraftForRowUsesMarkedProblemAndFirstReason() {
        var r = row("a", hoursAgo: 5, pd: false)
        r.df = "Túi rỗng"; r.rcd = "27/12/2026 09:00:00"
        r.knn = "27/12/2026 09:01 · Đang xử lý: Túi rỗng: dán lại băng keo\n28/12/2026 10:00 · Thất bại: sàn từ chối"
        let t = ComplaintDraft.text(r)
        XCTAssertTrue(t.contains("túi rỗng"))
        XCTAssertTrue(t.contains("Khách đặt Áo thử Đen M nhưng"))
        XCTAssertTrue(t.contains(". dán lại băng keo. Đề nghị"))
        XCTAssertFalse(t.contains("sàn từ chối"))
        r.knn = "27/12/2026 09:01 · Đang xử lý: Túi rỗng"
        XCTAssertTrue(ComplaintDraft.text(r).contains("bên trong. Đề nghị"))
        XCTAssertTrue(ComplaintDraft.text(row("b", hoursAgo: 60)).contains("Shopee báo kiện hoàn đã về shop"))
    }

    func testProblemCounts() {
        var a = row("1", hoursAgo: 5), b = row("2", hoursAgo: 5), c = row("3", hoursAgo: 5)
        a.df = "Bẩn"; b.df = "Sai hàng"; c.df = "Sai hàng"
        XCTAssertEqual(DefectReport.countsText([a, b, c]), "3 đơn • Sai hàng 2 • Bẩn 1")
    }
}
