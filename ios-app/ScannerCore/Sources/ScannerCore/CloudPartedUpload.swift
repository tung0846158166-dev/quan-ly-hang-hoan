import Foundation
#if canImport(FoundationNetworking)
import FoundationNetworking
#endif

/// Cách cắt tệp khi gửi lên cloud (31/12/2026): nhà mạng chỉ cho khoảng 110 KB/giây MỖI kết nối tới workers.dev, nên gửi nhiều kết nối cùng lúc.
/// Giống hệt PartedUpload trên máy tính.
public enum CloudPartedUpload {
    /// Số kết nối cùng lúc.
    public static let lanes = 12
    /// Tệp nhỏ hơn mức này gửi một lần cho gọn.
    public static let threshold = 200_000

    /// Đủ nhỏ để ảnh cũng chia được cho mọi kết nối, đủ lớn để video 40 MB không quá 200 phần.
    public static func partSize(_ size: Int) -> Int { min(256_000, max(64_000, size / lanes + 1)) }

    /// Khoảng byte của từng phần, nối lại đúng bằng cả tệp.
    public static func ranges(_ size: Int) -> [Range<Int>] {
        let step = partSize(size)
        return stride(from: 0, to: size, by: step).map { $0..<min(size, $0 + step) }
    }
}

/// Mỗi làn một URLSession riêng: chung một URLSession thì iPhone dồn hết vào MỘT kết nối, chia nhỏ cũng không nhanh hơn.
enum CloudUploadLanes {
    static let shared: [CloudHTTPTransport] = (0..<CloudPartedUpload.lanes).map { _ in
        let config = URLSessionConfiguration.ephemeral
        config.httpMaximumConnectionsPerHost = 1
        config.waitsForConnectivity = false
        return URLSessionCloudTransport(session: URLSession(configuration: config))
    }
}

/// Phát số thứ tự phần cho các làn và đếm phần đã xong.
private actor PartCounter {
    private var next = 0, done = 0
    private let count: Int
    init(count: Int) { self.count = count }
    func take() -> Int? { guard next < count else { return nil }; defer { next += 1 }; return next }
    func finish() -> Double { done += 1; return Double(done) / Double(count) }
}

extension CloudAPI {
    /// Gửi từng phần qua nhiều kết nối rồi bảo cloud ghép. Phần nào rớt mạng thì gửi lại riêng phần đó.
    /// `path`: "/photos/<mã>", `query`: tham số như khi gửi một lần.
    func putParted(path: String, query: String, data: Data, progress: (@Sendable (Double) -> Void)?) async throws {
        let ranges = CloudPartedUpload.ranges(data.count)
        let counter = PartCounter(count: ranges.count)
        try await withThrowingTaskGroup(of: Void.self) { group in
            for lane in uploadLanes.prefix(ranges.count) {
                group.addTask {
                    while let n = await counter.take() {
                        try Task.checkCancellation()
                        let part = data.subdata(in: (data.startIndex + ranges[n].lowerBound)..<(data.startIndex + ranges[n].upperBound))
                        _ = try await self.retrying {
                            try await self.perform("PUT", "\(path)/parts/\(n)", body: part, contentType: "application/octet-stream", timeout: 60, via: lane)
                        }
                        let done = await counter.finish()
                        progress?(done)
                    }
                }
            }
            try await group.waitForAll()
        }
        _ = try await retrying { try await self.perform("PUT", "\(path)?\(query)&parts=\(ranges.count)&size=\(data.count)", timeout: 120) }
    }
}
