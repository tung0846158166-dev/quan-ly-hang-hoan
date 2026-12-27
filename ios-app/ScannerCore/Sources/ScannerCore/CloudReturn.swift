import Foundation

/// Hàng hoàn vừa nhận: cloud cho biết là mã gì, nằm kệ nào (GET /stock/return). Chạy được cả khi máy tính tắt.
public struct CloudReturnView: Equatable {
    public struct Line: Equatable {
        public let sub: String
        public let qty: Int
        public var shelf: String
        /// "" chưa xử lý, "clean" đã vào kệ, "dirty" hàng hỏng, "claim" sai/thiếu
        public var done: String
        /// vị trí món trên đơn, dùng khi "Đổi mã"
        public let indexes: [Int]
    }
    public struct Unknown: Equatable {
        public let index: Int
        public let product: String
        public let color: String
        public let size: String
        public let qty: Int
    }
    public let parcelId: String
    public let ready: Bool
    public let damaged: Bool
    public var lines: [Line]
    public let unknown: [Unknown]

    /// Chỉ hiện thẻ khi còn việc để làm.
    public var needsAttention: Bool { ready && (!unknown.isEmpty || lines.contains { $0.done.isEmpty }) }

    public init(json r: [String: Any]) {
        parcelId = r["parcelId"] as? String ?? ""
        ready = r["ready"] as? Bool ?? false
        damaged = r["damaged"] as? Bool ?? false
        lines = ((r["lines"] as? [[String: Any]]) ?? []).map {
            Line(sub: $0["sub"] as? String ?? "", qty: CloudAPI.int($0["qty"]), shelf: $0["shelf"] as? String ?? "",
                 done: $0["done"] as? String ?? "", indexes: (($0["indexes"] as? [Any]) ?? []).map { CloudAPI.int($0) })
        }
        unknown = ((r["unknown"] as? [[String: Any]]) ?? []).map {
            Unknown(index: CloudAPI.int($0["index"]), product: $0["product"] as? String ?? "", color: $0["color"] as? String ?? "",
                    size: $0["size"] as? String ?? "", qty: CloudAPI.int($0["qty"]))
        }
    }
}

/// Một mã phụ trong bảng mã kho.
public struct CloudSku: Equatable, Identifiable {
    public let sub: String
    public let main: String
    public let color: String
    public let size: String
    public let name: String
    public var id: String { sub }

    /// Gõ vài chữ (mã, màu, tên, không cần dấu) để tìm; mọi chữ đều phải khớp.
    public func matches(_ query: String) -> Bool {
        func plain(_ s: String) -> String {
            s.folding(options: [.diacriticInsensitive, .caseInsensitive], locale: Locale(identifier: "vi_VN")).replacingOccurrences(of: "đ", with: "d")
        }
        let hay = plain([sub, color, size, name].joined(separator: " "))
        return plain(query).split(separator: " ").allSatisfy { hay.contains($0) }
    }
}

public extension CloudAPI {
    func stockReturn(parcelId: String) async throws -> CloudReturnView {
        let q = parcelId.addingPercentEncoding(withAllowedCharacters: .alphanumerics) ?? parcelId
        return CloudReturnView(json: try await getJSON("/stock/return?parcelId=\(q)"))
    }

    func stockSkus() async throws -> [CloudSku] {
        let r = try await getJSON("/stock/skus")
        return ((r["skus"] as? [[String: Any]]) ?? []).map {
            CloudSku(sub: $0["sub"] as? String ?? "", main: $0["main"] as? String ?? "", color: $0["color"] as? String ?? "",
                     size: $0["size"] as? String ?? "", name: $0["name"] as? String ?? "")
        }
    }

    /// Một thao tác kho. Trả về số kệ (nếu vừa cho vào kệ); cloud từ chối thì ném lỗi kèm lý do.
    @discardableResult
    func stockOp(_ operation: [String: Any]) async throws -> String {
        var op = operation
        if op["opId"] == nil { op["opId"] = UUID().uuidString }
        let body: [String: Any] = ["ops": [op]]
        let r = try await retrying { try await self.postJSON("/stock/ops", body: body) }
        let first = (r["results"] as? [[String: Any]])?.first
        guard first?["ok"] as? Bool == true else {
            throw CloudAPIError(code: "invalid", message: first?["message"] as? String ?? "Cloud không ghi được.", status: 422)
        }
        return first?["shelf"] as? String ?? ""
    }
}
