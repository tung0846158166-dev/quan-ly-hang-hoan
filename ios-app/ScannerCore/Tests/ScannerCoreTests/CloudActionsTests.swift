import XCTest
@testable import ScannerCore

/// T042: logic để app iPhone chạy theo luồng cloud (thao tác sửa, hiển thị kết quả quét, trạng thái, mã QR ghép). Dữ liệu GIẢ.
final class CloudActionsTests: XCTestCase {
    private final class Transport: CloudHTTPTransport {
        var requests: [URLRequest] = []
        var bodies: [[String: Any]] = []
        let reply: (URLRequest) throws -> (Int, String)
        init(_ reply: @escaping (URLRequest) throws -> (Int, String)) { self.reply = reply }
        func send(_ request: URLRequest) async throws -> (Data, HTTPURLResponse) {
            requests.append(request)
            if let b = request.httpBody, let o = (try? JSONSerialization.jsonObject(with: b)) as? [String: Any] { bodies.append(o) }
            let (code, body) = try reply(request)
            return (Data(body.utf8), HTTPURLResponse(url: request.url!, statusCode: code, httpVersion: nil, headerFields: nil)!)
        }
    }

    private func result(_ o: CloudScanResult.Outcome, message: String = "", by: String? = nil, at: String? = nil) -> CloudScanResult {
        CloudScanResult(outcome: o, ack: o == .received, message: message, parcel: nil, receivedBy: by, receivedAt: at)
    }

    // MARK: thao tác ghi

    func testOpsBuildTheCloudOperations() {
        XCTAssertEqual(CloudOps.setStatus(id: "p1", status: "Hàng đã trả")["type"] as? String, "setStatus")
        let w = CloudOps.setWatch(id: "p1", on: true, reason: "khách khiếu nại")
        XCTAssertEqual(w["on"] as? Bool, true); XCTAssertEqual(w["reason"] as? String, "khách khiếu nại")
        XCTAssertEqual(CloudOps.delete(id: "p9")["id"] as? String, "p9")
        XCTAssertEqual(CloudOps.cancelReceive(id: "c1", received: true)["status"] as? String, "Hàng đã trả")
        XCTAssertEqual(CloudOps.cancelReceive(id: "c1", received: false)["status"] as? String, "Chưa trả")
    }

    func testPerformSendsOneOpWithAnIdAndRefreshesOnlyOnSuccess() async throws {
        let t = Transport { _ in (200, #"{"results":[{"opId":"x","ok":true,"rev":5,"result":{}}]}"#) }
        let api = try CloudAPI(baseURL: "https://a.workers.dev", token: "tok", transport: t)
        var refreshed = 0
        let ok = await CloudSyncClient.perform(CloudOps.setStatus(id: "p1", status: "Hàng đã trả"), api: api, refresh: { refreshed += 1 })
        XCTAssertNil(ok)
        XCTAssertEqual(refreshed, 1)
        let op = (t.bodies.first?["ops"] as? [[String: Any]])?.first
        XCTAssertEqual(op?["type"] as? String, "setStatus")
        XCTAssertFalse((op?["opId"] as? String ?? "").isEmpty)

        let bad = Transport { _ in (200, #"{"results":[{"opId":"x","ok":false,"error":{"code":"conflict","message":"Trạng thái đã đổi"}}]}"#) }
        let api2 = try CloudAPI(baseURL: "https://a.workers.dev", token: "tok", transport: bad)
        let msg = await CloudSyncClient.perform(CloudOps.delete(id: "p1"), api: api2, refresh: { refreshed += 1 })
        XCTAssertEqual(msg, "Trạng thái đã đổi")
        XCTAssertEqual(refreshed, 1)
    }

    func testMutateIsRefusedWhenNotConnectedWithoutTouchingTheNetwork() async {
        let t = Transport { _ in XCTFail("không được gọi mạng"); return (200, "{}") }
        let client = CloudSyncClient(store: CloudParcelStore(), sessions: InMemoryCloudSessionStore(), transport: t)
        let msg = await client.mutate(CloudOps.setStatus(id: "p1", status: "Hàng đã trả"))
        XCTAssertTrue(msg?.contains("Mất kết nối") ?? false)
        XCTAssertTrue(t.requests.isEmpty)
    }

    // MARK: tự gửi lại + ghi hàng loạt

    func testADroppedConnectionIsRetriedWithTheSameOpId() async throws {
        var n = 0
        let t = Transport { _ in
            n += 1
            if n < 3 { throw URLError(.networkConnectionLost) }
            return (200, #"{"results":[{"opId":"x","ok":true,"rev":5,"result":{"outcome":"received","ack":true,"message":""}}]}"#)
        }
        let api = try CloudAPI(baseURL: "https://a.workers.dev", token: "t", transport: t)
        api.retryDelay = 0
        let r = try await api.scan(code: "SPXTHU1")
        XCTAssertEqual(r.outcome, .received)
        XCTAssertEqual(t.requests.count, 3)
        let ids = Set(t.bodies.compactMap { ($0["ops"] as? [[String: Any]])?.first?["opId"] as? String })
        XCTAssertEqual(ids.count, 1)                              // cùng mã thao tác: cloud không nhận hai lần
    }

    func testRetryGivesUpAndNeverRepeatsAClearAnswer() async throws {
        let dead = Transport { _ in throw URLError(.notConnectedToInternet) }
        let api = try CloudAPI(baseURL: "https://a.workers.dev", token: "t", transport: dead)
        api.retryDelay = 0
        do { _ = try await api.scan(code: "SPXTHU1"); XCTFail("phải lỗi") } catch let e as CloudAPIError { XCTAssertTrue(e.isNetwork) }
        XCTAssertEqual(dead.requests.count, 3)

        let slow = Transport { _ in throw URLError(.timedOut) }
        let api2 = try CloudAPI(baseURL: "https://a.workers.dev", token: "t", transport: slow)
        api2.retryDelay = 0
        do { _ = try await api2.scan(code: "SPXTHU1"); XCTFail("phải lỗi") } catch {}
        XCTAssertEqual(slow.requests.count, 2)

        let full = Transport { _ in (429, "{}") }
        let api3 = try CloudAPI(baseURL: "https://a.workers.dev", token: "t", transport: full)
        do { _ = try await api3.scan(code: "SPXTHU1"); XCTFail("phải lỗi") } catch {}
        XCTAssertEqual(full.requests.count, 1)
    }

    func testBatchReportsExactlyWhichOrdersWereSaved() async throws {
        let ops = (0..<60).map { CloudOps.setStatus(id: "p\($0)", status: "Hàng đã trả") }
        // lô đầu 50 đơn: đơn thứ 2 bị từ chối; lô sau: hết hạn mức
        var call = 0
        let t = Transport { _ in
            call += 1
            if call > 1 { return (429, #"{"error":{"code":"quota_exceeded","message":"Hết hạn mức"}}"#) }
            let items = (0..<50).map { $0 == 1 ? #"{"opId":"x","ok":false,"error":{"code":"conflict","message":"Trạng thái đã đổi"}}"# : #"{"opId":"x","ok":true,"rev":5,"result":{}}"# }
            return (200, "{\"results\":[" + items.joined(separator: ",") + "]}")
        }
        var refreshed = 0
        let r = await CloudSyncClient.performAll(ops, api: try CloudAPI(baseURL: "https://a.workers.dev", token: "t", transport: t), refresh: { refreshed += 1 })
        XCTAssertEqual(r.saved.count, 60)
        XCTAssertEqual(r.savedCount, 49)
        XCTAssertFalse(r.saved[1]); XCTAssertTrue(r.saved[2]); XCTAssertFalse(r.saved[50])
        XCTAssertEqual(r.error, "Hết hạn mức")
        XCTAssertEqual(r.summary(done: "xong"), "Đã lưu 49/60 đơn, còn 11 đơn chưa lưu")
        XCTAssertEqual(refreshed, 1)
        XCTAssertEqual(t.requests.count, 2)
        XCTAssertEqual(CloudBatchResult(saved: [true], error: nil).summary(done: "xong"), "xong")
    }

    // MARK: tạo đơn mới qua cloud

    func testNewOrderSendsTheCodeAndMapsOutcomes() async throws {
        let ok = Transport { _ in (200, #"{"results":[{"opId":"x","ok":true,"rev":5,"result":{"outcome":"success","message":"ĐÃ TẠO ĐƠN MỚI Ở BẢNG CHÍNH (Shopee)","platform":"Shopee","orderId":"SPXVN01"}}]}"#) }
        var refreshed = 0
        let r = await CloudSyncClient.performNewOrder(code: "SPXVN01", api: try CloudAPI(baseURL: "https://a.workers.dev", token: "t", transport: ok), refresh: { refreshed += 1 })
        XCTAssertEqual(r.status, .success); XCTAssertEqual(r.platform, "Shopee"); XCTAssertEqual(refreshed, 1)
        let op = (ok.bodies.first?["ops"] as? [[String: Any]])?.first
        XCTAssertEqual(op?["type"] as? String, "newOrder"); XCTAssertEqual(op?["code"] as? String, "SPXVN01"); XCTAssertEqual(op?["origin"] as? String, "phone")

        let dup = Transport { _ in (200, #"{"results":[{"opId":"x","ok":true,"rev":5,"result":{"outcome":"duplicate","message":"ĐƠN ĐÃ CÓ Ở KHO LƯU TRỮ, KHÔNG TẠO LẠI"}}]}"#) }
        let d = await CloudSyncClient.performNewOrder(code: "A", api: try CloudAPI(baseURL: "https://a.workers.dev", token: "t", transport: dup), refresh: { refreshed += 1 })
        XCTAssertEqual(d.status, .duplicate); XCTAssertTrue(d.message.contains("KHO LƯU TRỮ")); XCTAssertEqual(refreshed, 1)
    }

    func testNewOrderIsRefusedOfflineWithoutNetwork() async {
        let t = Transport { _ in XCTFail("không được gọi mạng"); return (200, "{}") }
        let client = CloudSyncClient(store: CloudParcelStore(), sessions: InMemoryCloudSessionStore(), transport: t)
        let r = await client.newOrder(code: "SPXVN01")
        XCTAssertEqual(r.status, .error); XCTAssertTrue(r.message.contains("Mất kết nối")); XCTAssertTrue(t.requests.isEmpty)
    }

    // MARK: gợi ý AI theo khung giờ

    func testDigestsParseAndOnlyTheNewestUnseenIsNotified() async throws {
        let t = Transport { r in
            XCTAssertTrue(r.url!.absoluteString.contains("/v1/ai/digests"))
            return (200, #"[{"id":5,"at":1795000000000,"slot":"13:30","text":"• Nhận 3 đơn đỏ","byAi":true},{"id":4,"at":1,"slot":"10:30","text":"• a","byAi":false},{"id":3,"text":""}]"#)
        }
        let list = try await CloudAPI(baseURL: "https://a.workers.dev", token: "t", transport: t).aiDigests()
        XCTAssertEqual(list.map { $0.id }, [5, 4])
        XCTAssertNil(CloudAIDigest.toNotify(list, lastSeen: nil))      // lần đầu: chỉ ghi nhớ
        XCTAssertEqual(CloudAIDigest.toNotify(list, lastSeen: 4)?.id, 5)
        XCTAssertNil(CloudAIDigest.toNotify(list, lastSeen: 5))
    }

    // MARK: kết quả quét

    func testScanOutcomesMapToStatusesAndOnlyReceivedIsAConfirmedSuccess() {
        XCTAssertEqual(CloudScanPresentation.map(result(.received)).status, .success)
        let dup = CloudScanPresentation.map(result(.alreadyReceived, by: "Điện thoại A", at: "10:05"))
        XCTAssertEqual(dup.status, .duplicate)
        XCTAssertTrue(dup.text.contains("Điện thoại A"))
        let amb = CloudScanPresentation.map(result(.ambiguous, message: "2 kiện cùng khớp mã này"))
        XCTAssertEqual(amb.status, .ambiguous); XCTAssertTrue(amb.reviewRequired); XCTAssertEqual(amb.text, "2 kiện cùng khớp mã này")
        // ảnh 29: giờ đầy đủ làm câu quá dài -> rút gọn
        XCTAssertEqual(CloudScanPresentation.map(result(.alreadyReceived, by: "Tùng", at: "26/11/2026 13:58:07")).text, "Quét trùng: đã nhận bởi Tùng lúc 13:58 26/11")
        XCTAssertEqual(CloudScanPresentation.shortTime("10:05"), "10:05")
        XCTAssertEqual(CloudScanPresentation.map(result(.notFound)).status, .notFound)
        let err = CloudScanPresentation.map(result(.error, message: "Mất kết nối cloud giữa chừng"))
        XCTAssertEqual(err.status, .error)
        XCTAssertFalse(err.confirmed)                              // không chắc cloud đã nhận: không xác nhận
        XCTAssertEqual(err.tone, .danger)
    }

    // MARK: trạng thái + khóa

    func testStatusLabelsTonesAndLockReasons() {
        XCTAssertEqual(CloudStatusText.label(.disconnected), "MẤT KẾT NỐI")
        XCTAssertEqual(CloudStatusText.tone(.disconnected), .danger)
        XCTAssertEqual(CloudStatusText.tone(.connected), .success)
        XCTAssertNil(CloudStatusText.lockReason(.connected))
        XCTAssertNil(CloudStatusText.lockReason(.syncing))
        for s in [CloudState.connecting, .disconnected, .unpaired, .revoked] { XCTAssertNotNil(CloudStatusText.lockReason(s), s.rawValue) }
    }

    func testQuotaNotes() {
        func q(_ level: String, _ used: Int, read: Int = 0) -> CloudQuota {
            CloudQuota(day: "2026-11-26", requestsUsed: 0, requestsLimit: 100_000, rowsWrittenUsed: used, rowsWrittenLimit: 100_000,
                       rowsReadUsed: read, rowsReadLimit: 5_000_000, level: level)
        }
        XCTAssertTrue(CloudStatusText.quotaNote(q("stop", 19_000, read: 4_775_763))?.contains("96% lượt đọc") ?? false)
        XCTAssertNil(CloudStatusText.quotaNote(nil))
        XCTAssertNil(CloudStatusText.quotaNote(q("ok", 1000)))
        XCTAssertEqual(CloudStatusText.quotaNote(q("warn", 55_000)), "Sắp hết hạn mức hôm nay (55% lượt ghi).")
        XCTAssertTrue(CloudStatusText.quotaNote(q("stop", 80_000))?.contains("07:00") ?? false)
    }

    // MARK: ảnh trên cloud (xem ảnh máy khác chụp)

    func testParcelPhotosListParsesAndSkipsBadEntries() async throws {
        let t = Transport { r in
            XCTAssertTrue(r.url!.path.hasSuffix("/parcels/p1/photos"))
            return (200, #"[{"photoId":"photo_a","takenAt":1764000000000,"deviceName":"Điện thoại A","expired":false},{"photoId":""},{"takenAt":5}]"#)
        }
        let api = try CloudAPI(baseURL: "https://a.workers.dev", token: "tok", transport: t)
        let list = try await api.parcelPhotos(parcelId: "p1")
        XCTAssertEqual(list, [CloudPhotoInfo(photoId: "photo_a", takenAt: 1_764_000_000_000, deviceName: "Điện thoại A", expired: false)])
    }

    func testPhotoFilesDownloadOnceThenReadFromDisk() async throws {
        let dir = FileManager.default.temporaryDirectory.appendingPathComponent("qlhh-cloudphoto-\(UUID().uuidString)")
        defer { try? FileManager.default.removeItem(at: dir) }
        let t = Transport { _ in (200, "JPEGDATA") }
        let api = try CloudAPI(baseURL: "https://a.workers.dev", token: "tok", transport: t)
        let u1 = try await CloudPhotoFiles.fetch(api: api, dir: dir, photoId: "photo_a", thumb: true)
        let u2 = try await CloudPhotoFiles.fetch(api: api, dir: dir, photoId: "photo_a", thumb: true)
        XCTAssertEqual(u1, u2)
        XCTAssertEqual(t.requests.count, 1)
        XCTAssertEqual(try Data(contentsOf: u1), Data("JPEGDATA".utf8))
        XCTAssertNotEqual(CloudPhotoFiles.url(dir: dir, photoId: "photo_a", thumb: false), u1)
        XCTAssertFalse(CloudPhotoFiles.url(dir: dir, photoId: "../x", thumb: false).lastPathComponent.contains("/"))
        XCTAssertEqual(CloudPhotoFiles.prune(dir: dir, olderThanDays: 90), 0)
        XCTAssertEqual(CloudPhotoFiles.prune(dir: dir, olderThanDays: 90, now: Date().addingTimeInterval(100 * 86_400)), 1)
    }

    // MARK: AI qua cổng cloud (khóa chỉ nằm trên cloud)

    func testAIGoesThroughTheCloudGatewayWithTheDeviceToken() async throws {
        let t = Transport { r in
            XCTAssertTrue(r.url!.path.hasSuffix("/v1/ai/status"))
            XCTAssertEqual(r.value(forHTTPHeaderField: "Authorization"), "Bearer tok")
            return (200, #"{"groq":false,"gemini":true,"nvidia":true,"cloudflare":true,"usedToday":3,"dailyLimit":3000}"#)
        }
        let api = try CloudAPI(baseURL: "https://a.workers.dev", token: "tok", transport: t)
        let st = try await api.aiStatus()
        XCTAssertFalse(st.groq); XCTAssertTrue(st.gemini); XCTAssertTrue(st.nvidia); XCTAssertTrue(st.cloudflare)
        let eps = api.aiEndpoints(st, groqModels: "m1", geminiModels: "g1, g2", nvidiaModels: "n1", cloudflareModels: "c1")
        XCTAssertEqual(eps.map { $0.label }, ["gemini/g1", "gemini/g2", "nvidia/n1", "cloudflare/c1"])   // Google -> NVIDIA -> Cloudflare
        XCTAssertEqual(eps[2].baseURL, "https://a.workers.dev/v1/ai/nvidia")
        XCTAssertEqual(eps[3].baseURL, "https://a.workers.dev/v1/ai/cloudflare")
        XCTAssertTrue(eps.allSatisfy { $0.apiKey == "tok" })
        XCTAssertTrue(try CloudAPI(baseURL: "https://a.workers.dev", token: nil).aiEndpoints(st, groqModels: "m", geminiModels: "g").isEmpty)
    }

    func testCloudAIConfigDecidesOrderAndModels() async throws {
        let t = Transport { _ in (200, #"{"groq":true,"gemini":true,"nvidia":true,"cloudflare":true,"order":["nvidia","groq","cloudflare","gemini"],"models":{"nvidia":"nv/a","groq":"gq/b","cloudflare":"@cf/c","gemini":"gm/d"},"timeoutSec":25}"#) }
        let api = try CloudAPI(baseURL: "https://a.workers.dev", token: "tok", transport: t)
        let st = try await api.aiStatus()
        XCTAssertEqual(st.order, ["nvidia", "groq", "cloudflare", "gemini"]); XCTAssertEqual(st.timeoutSec, 25)
        let eps = api.aiEndpoints(st, groqModels: "local-groq", geminiModels: "local-gem")
        XCTAssertEqual(eps.map { $0.label }, ["nvidia/nv/a", "groq/gq/b", "cloudflare/@cf/c", "gemini/gm/d"])   // cloud thắng cài đặt trên máy
        // cloud cũ chưa có cấu hình: giữ thứ tự cũ
        let old = CloudAIStatus(groq: true, gemini: true)
        XCTAssertEqual(api.aiEndpoints(old, groqModels: "g1", geminiModels: "m1").map { $0.provider }, ["groq", "gemini"])
    }

    /// 06/12/2026: cloud thêm nhà cung cấp mới (xkiro) -> iPhone dùng luôn theo thứ tự cloud, không cần cập nhật app.
    func testNewCloudProviderIsUsedWithoutAppUpdate() async throws {
        let t = Transport { _ in (200, #"{"xkiro":true,"groq":true,"gemini":false,"nvidia":false,"cloudflare":false,"order":["xkiro","groq","newx"],"models":{"xkiro":"qwen/a:free, qwen/b:free","groq":"gq/b"},"timeoutSec":25}"#) }
        let api = try CloudAPI(baseURL: "https://a.workers.dev", token: "tok", transport: t)
        let st = try await api.aiStatus()
        XCTAssertTrue(st.any)
        let eps = api.aiEndpoints(st, groqModels: "g", geminiModels: "m")
        XCTAssertEqual(eps.map { $0.label }, ["xkiro/qwen/a:free", "xkiro/qwen/b:free", "groq/gq/b"])
    }

    func testRetiredNvidiaAndCloudflareModelsAreDropped() {
        XCTAssertEqual(AIEndpoint.cleanModels(provider: "nvidia", "meta/llama-3.3-70b-instruct"), AIEndpoint.defaultNvidiaModels)
        XCTAssertEqual(AIEndpoint.cleanModels(provider: "cloudflare", "@cf/meta/llama-3.3-70b-instruct-fp8-fast, @cf/openai/gpt-oss-120b"), "@cf/openai/gpt-oss-120b")
        XCTAssertFalse(AIEndpoint.defaultNvidiaModels.contains("meta/llama-3"))
    }

    func testRetiredGeminiModelsAreDropped() {
        XCTAssertEqual(AIEndpoint.cleanGeminiModels("gemini-2.5-flash, gemini-4-hydrogen, gemini-3.5-flash-lite"), "gemini-4-hydrogen, gemini-3.5-flash-lite")
        XCTAssertEqual(AIEndpoint.cleanGeminiModels("gemini-2.5-flash, gemini-2.5-flash-lite"), AIEndpoint.defaultGeminiModels)
        XCTAssertFalse(AIEndpoint.defaultGeminiModels.contains("gemini-2."))
    }

    // MARK: mã QR ghép

    func testPairLinkParsesAndRoundTrips() {
        let s = CloudPairLink.make(url: "https://qlhh.example.workers.dev", code: "123456")
        let p = CloudPairLink.parse(s)
        XCTAssertEqual(p?.url, "https://qlhh.example.workers.dev")
        XCTAssertEqual(p?.code, "123456")
        XCTAssertNil(CloudPairLink.parse("qlhh://pair?u=https://a.workers.dev"))              // thiếu mã
        XCTAssertNil(CloudPairLink.parse("qlhh://pair?u=https://a.workers.dev&c=12ab56"))     // mã không phải số
        XCTAssertNil(CloudPairLink.parse("https://pair?u=https://a.workers.dev&c=123456"))    // sai scheme
        XCTAssertNil(CloudPairLink.parse("qlhh://pair?u=http://khong-an-toan.com&c=123456"))  // không https
        XCTAssertNil(CloudPairLink.parse("SPXVN000000101"))                                    // mã vận đơn thường
    }
}
