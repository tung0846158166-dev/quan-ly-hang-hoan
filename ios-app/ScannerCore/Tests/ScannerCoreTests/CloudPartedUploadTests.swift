import XCTest
@testable import ScannerCore

/// Gửi tệp lớn theo phần (31/12/2026). Dữ liệu GIẢ.
final class CloudPartedUploadTests: XCTestCase {
    /// Cloud giả: nhận từng phần, có thể rớt mạng lần đầu của mỗi phần.
    private final class PartCloud: CloudHTTPTransport, @unchecked Sendable {
        private let lock = NSLock()
        private var parts: [Int: Data] = [:], seen: Set<String> = [], busy = 0
        private(set) var finish: [String] = [], tries = 0, busiest = 0
        let dropFirst: Bool, refuse: String?
        init(dropFirst: Bool = false, refuse: String? = nil) { self.dropFirst = dropFirst; self.refuse = refuse }
        var whole: Data { parts.sorted { $0.key < $1.key }.reduce(into: Data()) { $0.append($1.value) } }
        var count: Int { parts.count }

        private func enter(_ url: String) -> Bool {
            lock.lock(); defer { lock.unlock() }
            tries += 1; busy += 1; busiest = max(busiest, busy)
            return dropFirst && seen.insert(url).inserted
        }
        private func leave(_ request: URLRequest, _ url: String, dropped: Bool) -> Int {
            lock.lock(); defer { lock.unlock() }
            busy -= 1
            if dropped { return 0 }
            if let r = url.range(of: "/parts/") { parts[Int(url[r.upperBound...])!] = request.httpBody ?? Data(); return 200 }
            finish.append(url)
            return refuse == nil ? 200 : 409
        }
        func send(_ request: URLRequest) async throws -> (Data, HTTPURLResponse) {
            let url = request.url!.absoluteString
            let drop = enter(url)
            try? await Task.sleep(nanoseconds: 5_000_000)
            let code = leave(request, url, dropped: drop)
            if drop { throw URLError(.networkConnectionLost) }
            let body = code == 409 ? #"{"error":{"code":"conflict","message":"\#(refuse ?? "")"}}"# : #"{"ok":true}"#
            return (Data(body.utf8), HTTPURLResponse(url: request.url!, statusCode: code, httpVersion: nil, headerFields: nil)!)
        }
    }

    private final class Percents: @unchecked Sendable {
        private let lock = NSLock()
        private var list: [Double] = []
        func add(_ v: Double) { lock.lock(); list.append(v); lock.unlock() }
        var all: [Double] { lock.lock(); defer { lock.unlock() }; return list }
    }

    private func bytes(_ n: Int) -> Data { Data((0..<n).map { UInt8(truncatingIfNeeded: $0 &* 31 &+ ($0 >> 9)) }) }
    private func api(_ t: PartCloud) throws -> CloudAPI {
        let a = try CloudAPI(baseURL: "https://x.workers.dev", token: "t", transport: t)
        a.retryDelay = 0
        return a
    }

    func testRangesCoverTheWholeFileWithinCloudLimits() {
        for size in [200_001, 900_000, 12_000_000, 40_000_000] {
            let r = CloudPartedUpload.ranges(size)
            XCTAssertEqual(r.first?.lowerBound, 0); XCTAssertEqual(r.last?.upperBound, size)
            for (a, b) in zip(r, r.dropFirst()) { XCTAssertEqual(a.upperBound, b.lowerBound) }
            XCTAssertLessThanOrEqual(r.count, 200)
            XCTAssertLessThanOrEqual(r.map(\.count).max() ?? 0, 1_000_000)
        }
    }

    func testBigVideoGoesUpInParallelPartsAndOnlyDroppedPartsAreResent() async throws {
        let data = bytes(5_000_001)
        for drop in [false, true] {
            let t = PartCloud(dropFirst: drop), seen = Percents()
            try await api(t).putVideo(photoId: "kn-video-9", parcelId: "p1", data: data) { seen.add($0) }
            XCTAssertEqual(t.whole, data)
            XCTAssertEqual(t.count, 20)
            XCTAssertEqual(t.finish, ["https://x.workers.dev/v1/photos/kn-video-9?parcelId=p1&mime=video/mp4&purpose=complaint&parts=20&size=5000001"])
            XCTAssertEqual(t.tries, drop ? 42 : 21)
            XCTAssertGreaterThan(t.busiest, 1); XCTAssertLessThanOrEqual(t.busiest, CloudPartedUpload.lanes)
            XCTAssertEqual(seen.all.count, 20); XCTAssertEqual(seen.all.max(), 1)
        }
    }

    func testBigPhotoInPartsSmallPhotoAtOnceAndRefusalIsNotResent() async throws {
        let data = bytes(900_000), t = PartCloud()
        try await api(t).putPhoto(photoId: "kn-1", parcelId: "p1", data: data, complaint: true)
        XCTAssertEqual(t.whole, data); XCTAssertEqual(t.count, CloudPartedUpload.lanes)

        let small = PartCloud()
        try await api(small).putPhoto(photoId: "kn-2", parcelId: "p1", data: bytes(1000), complaint: true)
        XCTAssertEqual(small.count, 0); XCTAssertEqual(small.finish.count, 1)

        let no = PartCloud(refuse: "Đơn này chưa khiếu nại")
        do { try await api(no).putPhoto(photoId: "kn-3", parcelId: "p1", data: data, complaint: true); XCTFail("phải lỗi") }
        catch let e as CloudAPIError { XCTAssertEqual(e.message, "Đơn này chưa khiếu nại") }
        XCTAssertEqual(no.finish.count, 1)
    }
}
