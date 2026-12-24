import Foundation

/// Một mã hàng trong sổ kho (cloud /stock): số trên kệ, lẻ, trong bao, hỏng, cần lấy cho đơn.
public struct CloudStockSku: Equatable, Identifiable {
    public let sub: String
    public let main: String
    public let color: String
    public let size: String
    public let name: String
    public let shelfCode: String
    public let shelf: Int
    public let loose: Int
    public let bagged: Int
    public let damaged: Int
    public let toPick: Int
    public var id: String { sub }

    /// Tổng hàng tốt đang giữ (kệ + lẻ + trong bao).
    public var total: Int { shelf + loose + bagged }
    /// Trên kệ ít hơn số đơn đang cần lấy.
    public var short: Bool { toPick > shelf }

    /// Gõ vài chữ (mã, màu, size, tên, số kệ; không cần dấu); mọi chữ đều phải khớp.
    public func matches(_ query: String) -> Bool {
        func plain(_ s: String) -> String {
            s.folding(options: [.diacriticInsensitive, .caseInsensitive], locale: Locale(identifier: "vi_VN")).replacingOccurrences(of: "đ", with: "d")
        }
        let hay = plain([sub, main, color, size, name, shelfCode].joined(separator: " "))
        return plain(query).split(separator: " ").allSatisfy { hay.contains($0) }
    }
}

public struct CloudStockBagLine: Equatable { public let sub: String; public let qty: Int }

public struct CloudStockBag: Equatable, Identifiable {
    public let no: Int
    public let location: String
    public let lines: [CloudStockBagLine]
    public var id: Int { no }
    public var total: Int { lines.reduce(0) { $0 + $1.qty } }
}

public struct CloudStockSnapshot: Equatable {
    public let skus: [CloudStockSku]
    public let bags: [CloudStockBag]

    public init(skus: [CloudStockSku] = [], bags: [CloudStockBag] = []) { self.skus = skus; self.bags = bags }

    public init(json: [String: Any]) {
        func int(_ v: Any?) -> Int { (v as? Int) ?? Int((v as? Double) ?? 0) }
        skus = ((json["skus"] as? [[String: Any]]) ?? []).map {
            CloudStockSku(sub: $0["sub"] as? String ?? "", main: $0["main"] as? String ?? "", color: $0["color"] as? String ?? "",
                          size: $0["size"] as? String ?? "", name: $0["name"] as? String ?? "", shelfCode: $0["shelfCode"] as? String ?? "",
                          shelf: int($0["shelf"]), loose: int($0["loose"]), bagged: int($0["bagged"]), damaged: int($0["damaged"]), toPick: int($0["toPick"]))
        }
        bags = ((json["bags"] as? [[String: Any]]) ?? []).map { b in
            CloudStockBag(no: int(b["no"]), location: b["location"] as? String ?? "",
                          lines: ((b["lines"] as? [[String: Any]]) ?? []).map { CloudStockBagLine(sub: $0["sub"] as? String ?? "", qty: int($0["qty"])) })
        }
    }

    /// Quét / gõ mã: khớp đúng số kệ hoặc mã hàng trước.
    public func find(code: String) -> CloudStockSku? {
        let c = code.trimmingCharacters(in: .whitespaces).uppercased()
        guard !c.isEmpty else { return nil }
        return skus.first { $0.shelfCode.uppercased() == c } ?? skus.first { $0.sub.uppercased() == c }
    }
}

public extension CloudAPI {
    func stockSnapshot() async throws -> CloudStockSnapshot {
        CloudStockSnapshot(json: try await getJSON("/stock"))
    }
}
// build-trigger 24/12 AI kho
