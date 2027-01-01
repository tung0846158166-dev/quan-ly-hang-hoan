import XCTest
@testable import ScannerCore

/// 01/01/2027: AI tự viết câu tra cứu trên bản sao chỉ đọc (dữ liệu giả). Cùng ca kiểm tra với máy tính `AiDatabaseTests`.
final class AIDatabaseTests: XCTestCase {
    private let cal = CloudRowMapper.vietnamCalendar
    private var now: Date { cal.date(from: DateComponents(year: 2027, month: 1, day: 1, hour: 12))! }

    private func item(_ product: String, _ color: String, _ size: String, qty: Int = 1, returned: Int = 0) -> CloudParcelItem {
        CloudParcelItem(product: product, color: color, size: size, qty: qty, returnedQty: returned, sku: nil, skuId: nil)
    }

    private func parcel(_ id: String, _ type: String, _ status: String, _ edit: (inout CloudParcel) -> Void = { _ in }) -> CloudParcel {
        var p = CloudParcel(id: id)
        p.orderId = "DON" + id; p.track = "VD" + id; p.platform = "Shopee"; p.orderType = type; p.status = status
        p.carrier = "SPX Express"; p.price = 100_000; p.returnDate = "20/12/2026 08:30:00"
        p.items = [item("Áo Polo STRIPES", "Đen", "L")]
        edit(&p)
        return p
    }

    private var data: [CloudParcel] {
        [
            parcel("1", "Đơn hủy", "Chưa trả") { $0.extra = ["packedBy": "goi1", "packedAt": "19/12/2026 09:00"]; $0.platformStatus = "Huỷ sau chuẩn bị · Đã huỷ" },
            parcel("2", "Trả hàng/Hoàn tiền", "Hàng đã trả") { $0.recvDate = "15:10:00 05/11/2026"; $0.note = "THẤT THOÁT | Đặt nhầm size"; $0.isArchived = true },
            parcel("3", "Trả hàng/Hoàn tiền", "Chưa trả") { $0.returnedAt = "31/12/2026 20:00"; $0.note = "Gọi 0912345678 giúp"; $0.returnTrack = "TRA3" },
            parcel("4", "Trả hàng/Hoàn tiền", "Hàng đã trả") {
                $0.recvDate = "31/12/2026"; $0.complaintStatus = "Thành công"
                $0.items = [self.item("Áo Polo STRIPES", "Đen", "L", returned: 1), self.item("Áo Polo STRIPES - Premium Cao Cấp", "Nâu", "M")]
            },
            parcel("5", "Đơn hủy", "Chưa trả") { $0.isDeleted = true },
        ]
    }

    private func tools() -> AIOrderTools {
        let d = data, n = now
        let rows = d.compactMap { CloudRowMapper.row($0, now: n, calendar: cal) }
        return AIOrderTools(rows: { rows }, now: { n }, calendar: cal, scanHistory: { [["time": "01/01/2027 08:00:00", "detail": "VD3 0912345678"]] }, parcels: { d })
    }

    private func ask(_ t: AIOrderTools, _ sql: String) -> [String: Any] {
        let args = String(data: try! JSONSerialization.data(withJSONObject: ["sql": sql]), encoding: .utf8)!
        return (try? JSONSerialization.jsonObject(with: Data(t.execute(name: "tra_cuu", argsJSON: args).json.utf8)) as? [String: Any]) ?? [:]
    }

    private func one(_ sql: String) -> String {
        let r = ask(tools(), sql)
        guard let v = (r["dong"] as? [[Any]])?.first?.first else { return "lỗi: \(r)" }
        return "\(v)"
    }

    func testAnswersAnySelect() {
        let cases: [(String, String)] = [
            ("SELECT COUNT(*) FROM kien", "4"),                                       // gồm lưu trữ, không gồm đã xóa
            ("SELECT COUNT(*) FROM da_xoa", "1"),
            ("SELECT nguoi_dong_goi FROM kien WHERE huy_sau_dong_goi=1", "goi1"),
            ("SELECT trang_thai_san FROM kien WHERE id='1'", "Huỷ sau đóng gói · Đã huỷ"),
            ("SELECT ngay_nhan FROM kien WHERE id='2'", "2026-11-05 15:10"),           // "giờ trước ngày" vẫn đọc đúng
            ("SELECT ngay_nhan FROM kien WHERE id='4'", "2026-12-31"),                 // chỉ có ngày: không bịa giờ
            ("SELECT ly_do FROM kien WHERE id='2'", "Đặt nhầm size"),
            ("SELECT han_khieu_nai FROM kien WHERE nen_khieu_nai=1", "2027-01-02 20:00"),
            ("SELECT canh_bao FROM kien WHERE id='3'", "vàng"),
            ("SELECT ma_van_don_tra FROM kien WHERE id='3'", "TRA3"),
            ("SELECT COUNT(*) FROM mon WHERE mau LIKE '%ĐEN%'", "4"),                  // không phân biệt hoa thường tiếng Việt
            ("SELECT COUNT(*) FROM mon WHERE ten LIKE '%ao polo%'", "5"),              // gõ không dấu
            ("SELECT SUM(sl_hoan) FROM mon WHERE kien_id='4'", "1"),                   // mua 2 hoàn 1
            ("SELECT SUM(mon.tien) FROM mon JOIN kien ON kien.id=mon.kien_id", "400000"),   // tiền theo món cộng lại đúng bằng tiền các kiện
            ("SELECT COUNT(DISTINCT mau_ma) FROM mon", "1"),                           // bản Premium cùng mẫu
            ("SELECT chi_tiet FROM nhat_ky", "VD3 [ẩn SĐT]"),
            ("WITH x AS (SELECT 1 a) SELECT a FROM x;", "1"),
        ]
        for (sql, expected) in cases { XCTAssertEqual(one(sql), expected, sql) }
    }

    func testNeverExposesPhoneNumbers() {
        XCTAssertFalse("\(ask(tools(), "SELECT * FROM kien"))".contains("0912345678"))
    }

    func testRejectsEverythingButOneRead() {
        let t = tools()
        for sql in ["DELETE FROM kien", "SELECT 1; DROP TABLE kien", "ATTACH DATABASE 'x.db' AS x", "WITH a AS (SELECT 1) INSERT INTO kien(id) SELECT 'x'",
                    "PRAGMA query_only=OFF", "SELECT cot_khong_co FROM kien", ""] {
            XCTAssertNotNil(ask(t, sql)["error"], sql)
        }
        XCTAssertEqual((ask(t, "SELECT COUNT(*) FROM kien")["dong"] as? [[Int]])?.first?.first, 4)
    }

    func testSeveralSelectsInOneCallAreAnsweredInOrder() {
        let r = ask(tools(), "SELECT COUNT(*) FROM kien; SELECT 'a;b' x; SELECT COUNT(*) FROM da_xoa;")["ket_qua"] as? [[String: Any]] ?? []
        XCTAssertEqual(r.map { "\(($0["dong"] as? [[Any]])?.first?.first ?? "")" }, ["4", "a;b", "1"])
    }

    func testColumnTotalsAreComputed() {
        XCTAssertEqual(ask(tools(), "SELECT nhom, COUNT(*) c FROM kien GROUP BY 1")["cong_cot"] as? [String: Int], ["c": 4])
        XCTAssertNil(ask(tools(), "SELECT id, tien FROM kien LIMIT 2")["cong_cot"])   // danh sách bị cắt: không cộng nửa vời
    }

    func testRunawayQueryIsStopped() {
        let r = ask(tools(), "WITH RECURSIVE c(x) AS (SELECT 1 UNION ALL SELECT x+1 FROM c) SELECT SUM(x) FROM c")
        XCTAssertTrue(((r["error"] as? String) ?? "").contains("quá lâu"))
    }

    func testLimitReportsRealTotalAndRowsAreTappable() {
        let t = tools()
        let r = t.execute(name: "tra_cuu", argsJSON: #"{"sql":"SELECT ma_van_don FROM kien ORDER BY id LIMIT 2"}"#)
        XCTAssertTrue(r.json.contains(#""tong_dong":4"#), r.json)
        XCTAssertEqual(r.refs.map { $0.track }, ["VD1", "VD2"])
        XCTAssertNotNil(t.row(forId: r.refs.first?.id ?? ""))
    }

    func testReasonsWithTheSameMeaningAreGrouped() {
        for (note, expected) in [("THẤT THOÁT | Đổi ý / Không còn nhu cầu", "Đổi ý"), ("Hàng không đúng mô tả", "Khác mô tả"), ("Giao gói hàng thất bại", "Giao thất bại"),
                                 ("THẤT THOÁT (Trạng thái Salework)", ""), ("Đơn đổi hàng Viettel Post · Giao thành công · 25/12/2026", ""), ("Khách gửi trả thành nhiều kiện, đây là kiện riêng", ""), ("Sai thông tin đơn", "Sai thông tin đơn")] {
            XCTAssertEqual(AIDatabase.reason(note), expected, note)
        }
    }

    func testAnswerTextHidesColumnNamesButKeepsOrderCodes() {
        XCTAssertEqual(AIChatService.hideColumnNames("**4 đơn** nghi thất lạc (`nghi_that_lac=1`), mã `2612ABC`."), "**4 đơn** nghi thất lạc, mã `2612ABC`.")
        XCTAssertEqual(AIChatService.hideColumnNames("Dữ liệu theo `ngay_nhan` của kiện."), "Dữ liệu theo ngày nhận của kiện.")
        XCTAssertEqual(AIChatService.hideColumnNames("Sàn đã hoàn tiền (san_hoan_tien_luc = 1)"), "Sàn đã hoàn tiền")
        XCTAssertEqual(AIChatService.hideColumnNames("theo han_khieu_nai, người gói ten_nhan_vien"), "theo hạn khiếu nại, người gói ten_nhan_vien")
    }

    func testWideRowsCarryNamesAndSkipBlanks() {
        let row = (ask(tools(), "SELECT * FROM kien WHERE id='1'")["dong"] as? [[String: Any]])?.first
        XCTAssertEqual(row?["người đóng gói"] as? String, "goi1")
        XCTAssertEqual(row?["hủy sau đóng gói"] as? String, "có")
        XCTAssertNotNil(row)
        XCTAssertNil(row?["lúc sàn hoàn tiền"])
        XCTAssertNil(row?["lưu trữ"])
        XCTAssertEqual(row?["sản phẩm trong kiện"] as? String, "Áo Polo STRIPES, màu Đen, size L, mua 1, hoàn 1")
    }

    func testThirteenThousandParcelsLoadFast() {
        let many = (0..<13_000).map { i in parcel("p\(i)", "Trả hàng/Hoàn tiền", i % 3 == 0 ? "Chưa trả" : "Hàng đã trả") { $0.recvDate = "20/12/2026 10:00:00" } }
        let start = Date()
        let db = AIDatabase(parcels: many, now: now, calendar: cal)
        XCTAssertTrue(db?.query("SELECT COUNT(*) FROM kien").json.contains("13000") ?? false)
        let sec = Date().timeIntervalSince(start)
        print("AI_DB_13000 \(sec) giây")
        XCTAssertLessThan(sec, 20)
    }
}
