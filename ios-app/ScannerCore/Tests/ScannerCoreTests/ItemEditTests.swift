import XCTest
@testable import ScannerCore

/// Tự gõ tên hàng không có mã + sửa món trong chi tiết đơn. Dữ liệu GIẢ.
final class ItemEditTests: XCTestCase {
    func testOnlyNameIsRequired() {
        XCTAssertNil(ItemEdit.validate(ItemText(product: "Túi vải")))
        XCTAssertNotNil(ItemEdit.validate(ItemText(product: "  ", color: "Đen", size: "M")))
    }

    func testOpCarriesOldTextAndCleansNewText() {
        let op = ItemEdit.op(id: "p1", index: 1, was: ItemText(product: "Dh"), now: ItemText(product: " Túi   vải ", color: " Đỏ "))
        XCTAssertEqual(op["type"] as? String, "setItemInfo")
        XCTAssertEqual(op["id"] as? String, "p1")
        XCTAssertEqual(op["index"] as? Int, 1)
        XCTAssertEqual(op["edit"] as? Bool, true)
        XCTAssertEqual(op["was"] as? [String: String], ["product": "Dh", "color": "", "size": ""])
        XCTAssertEqual(op["product"] as? String, "Túi vải")
        XCTAssertEqual(op["color"] as? String, "Đỏ")
        XCTAssertEqual(op["size"] as? String, "")
    }

    func testRememberPutsNewestFirstWithoutDuplicates() {
        var list = ItemEdit.remember(ItemText(product: "Túi vải"), in: [])
        list = ItemEdit.remember(ItemText(product: "Mũ len", color: "Đen"), in: list)
        list = ItemEdit.remember(ItemText(product: "túi  vải"), in: list)
        XCTAssertEqual(list.map { $0.product }, ["túi vải", "Mũ len"])
        XCTAssertEqual(ItemEdit.remember(ItemText(), in: list), list)
        for i in 0..<80 { list = ItemEdit.remember(ItemText(product: "A\(i)"), in: list) }
        XCTAssertEqual(list.count, 60)
    }

    func testSuggestIgnoresTonesAndHidesExactMatch() {
        let list = [ItemText(product: "Túi vải", color: "Đỏ"), ItemText(product: "Mũ len")]
        XCTAssertEqual(ItemEdit.suggest(ItemText(product: "tui"), in: list), [list[0]])
        XCTAssertEqual(ItemEdit.suggest(ItemText(), in: list), list)
        XCTAssertEqual(ItemEdit.suggest(list[1], in: list), [])
        XCTAssertEqual(ItemEdit.suggest(ItemText(product: "giày"), in: list), [])
    }
}
