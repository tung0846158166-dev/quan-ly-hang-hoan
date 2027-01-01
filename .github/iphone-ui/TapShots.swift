import XCTest

/// Chỉ dùng để chụp ảnh giao diện sau khi BẤM nút (máy giả lập, dữ liệu mẫu). Không nằm trong app.
final class TapShots: XCTestCase {
    private func open() -> XCUIApplication {
        let app = XCUIApplication()
        app.launchArguments = ["-screenshotDemo", "-tab", "2"]
        app.launch()
        XCTAssertTrue(button(app, "Khác").waitForExistence(timeout: 60))
        sleep(3)
        return app
    }
    private func button(_ app: XCUIApplication, _ start: String) -> XCUIElement {
        app.buttons.matching(NSPredicate(format: "label BEGINSWITH %@", start)).firstMatch
    }
    private func shot(_ name: String) {
        sleep(2)
        try? FileManager.default.createDirectory(atPath: "/tmp/tapshots", withIntermediateDirectories: true)
        try! XCUIScreen.main.screenshot().pngRepresentation.write(to: URL(fileURLWithPath: "/tmp/tapshots/\(name).png"))
    }

    func testMoreButton() {
        var app = open()
        button(app, "Khác").tap()
        shot("khac-0-danh-sach")
        for (i, name) in ["Chờ vào kệ", "Hủy sau đóng gói", "Có vấn đề", "Sản phẩm"].enumerated() {
            if i > 0 { app = open(); button(app, "Khác").tap(); sleep(1) }
            button(app, name).tap()
            shot("khac-\(i + 1)")
        }
    }

    func testCancelDateFilter() {
        let app = open()
        button(app, "Khác").tap()
        button(app, "Hủy sau đóng gói").tap()
        app.buttons["ngay-huy"].firstMatch.tap()
        sleep(1)
        shot("ngay-huy-1-menu")
        app.buttons["Tự chọn ngày"].firstMatch.tap()
        XCTAssertTrue(app.staticTexts["Từ ngày"].waitForExistence(timeout: 10))
        shot("ngay-huy-2-tu-chon")
    }

    func testQuickClaimReasons() {
        let app = open()
        app.buttons["Chọn"].firstMatch.tap()
        button(app, "Chọn hết").tap()
        app.buttons["Khiếu nại"].firstMatch.tap()
        XCTAssertTrue(app.buttons["Hoàn tiền chưa trả hàng"].waitForExistence(timeout: 10))
        shot("ly-do-1")
        app.buttons["Sai hàng"].firstMatch.tap()
        shot("ly-do-2-da-chon")
    }

    func testAIButton() {
        let app = open()
        app.buttons["Hỏi trợ lý AI"].firstMatch.tap()
        XCTAssertTrue(app.staticTexts["Trợ lý AI"].waitForExistence(timeout: 10))
        shot("ai-mo-ra")
    }

    func testFilterButton() {
        let app = open()
        app.buttons["Lọc đơn"].tap()
        shot("loc-1-tren")
        app.swipeUp()
        shot("loc-2-duoi")
        app.swipeDown(velocity: .slow)
        button(app, "Cần khiếu nại").tap()
        shot("loc-3-da-chon")
        button(app, "Xem ").tap()
        shot("loc-4-ket-qua")
    }
}
