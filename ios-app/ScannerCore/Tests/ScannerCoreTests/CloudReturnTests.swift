import XCTest
@testable import ScannerCore

final class CloudReturnTests: XCTestCase {
    private final class Transport: CloudHTTPTransport {
        var requests: [URLRequest] = []
        var bodies: [[String: Any]] = []
        let reply: (URLRequest) -> String
        init(_ reply: @escaping (URLRequest) -> String) { self.reply = reply }
        func send(_ request: URLRequest) async throws -> (Data, HTTPURLResponse) {
            requests.append(request)
            if let b = request.httpBody, let o = (try? JSONSerialization.jsonObject(with: b)) as? [String: Any] { bodies.append(o) }
            return (Data(reply(request).utf8), HTTPURLResponse(url: request.url!, statusCode: 200, httpVersion: nil, headerFields: nil)!)
        }
    }

    func testReadsReturnAndSendsDecision() async throws {
        let t = Transport { r in
            r.url!.path.hasSuffix("/ops")
                ? #"{"results":[{"ok":true,"shelf":"K-07"}]}"#
                : #"{"parcelId":"P 1","ready":true,"damaged":false,"lines":[{"sub":"ALFA_Nau_M","qty":2,"shelf":"","done":"","indexes":[0]}],"unknown":[]}"#
        }
        let api = try CloudAPI(baseURL: "https://x.example", token: "t", transport: t)
        let view = try await api.stockReturn(parcelId: "P 1")
        XCTAssertEqual(view.lines, [CloudReturnView.Line(sub: "ALFA_Nau_M", qty: 2, shelf: "", done: "", indexes: [0])])
        XCTAssertTrue(view.needsAttention)
        XCTAssertEqual(t.requests[0].url!.query, "parcelId=P%201")
        let shelf = try await api.stockOp(["type": "returnIn", "parcelId": "P 1", "sub": "ALFA_Nau_M"])
        XCTAssertEqual(shelf, "K-07")
        let op = (t.bodies.last?["ops"] as? [[String: Any]])?.first
        XCTAssertEqual(op?["type"] as? String, "returnIn")
        XCTAssertNotNil(op?["opId"])
    }

    func testRefusalThrowsAndDoneReturnNeedsNothing() async throws {
        let api = try CloudAPI(baseURL: "https://x.example", token: "t", transport: Transport { _ in #"{"results":[{"ok":false,"message":"Kiện chưa nhận."}]}"# })
        do { try await api.stockOp(["type": "returnIn"]); XCTFail("phải báo lỗi") }
        catch let e as CloudAPIError { XCTAssertEqual(e.message, "Kiện chưa nhận.") }
        XCTAssertFalse(CloudReturnView(json: ["ready": true, "lines": [["sub": "A", "qty": 1, "done": "clean"]]]).needsAttention)
        XCTAssertFalse(CloudReturnView(json: ["ready": false, "lines": [["sub": "A", "qty": 1, "done": ""]]]).needsAttention)
    }

    func testSearchIgnoresAccents() {
        let sku = CloudSku(sub: "ALFA_Nau_M", main: "ALFA", color: "Nâu", size: "M", name: "Áo Đẹp ALFA")
        XCTAssertTrue(sku.matches("nau m dep"))
        XCTAssertFalse(sku.matches("den"))
    }
}
