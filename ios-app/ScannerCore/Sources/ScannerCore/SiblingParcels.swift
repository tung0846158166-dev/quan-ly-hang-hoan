import Foundation

/// Khách TikTok gửi trả một đơn thành nhiều kiện, mỗi kiện một mã vận đơn hoàn (chủ dự án 31/12/2026).
/// CHỈ để hiển thị: kiện nào vẫn nhận riêng kiện đó. Cùng quy tắc và câu chữ với máy tính `SiblingParcels`.
public enum SiblingParcels {
    private static func trim(_ s: String) -> String { s.trimmingCharacters(in: .whitespacesAndNewlines) }

    /// Các kiện KHÁC của cùng đơn. Thiếu mã vận đơn hoàn hoặc trùng mã thì không tính là kiện riêng.
    public static func of(_ p: CloudParcel, in all: [CloudParcel]) -> [CloudParcel] {
        let code = trim(p.orderId), mine = trim(p.returnTrack).uppercased()
        guard p.platform == "TikTok", !code.isEmpty, !mine.isEmpty else { return [] }
        var seen: Set<String> = [mine]
        return all.filter { o in
            guard o.id != p.id, !o.isDeleted, o.platform == "TikTok", trim(o.orderId) == code else { return false }
            let track = trim(o.returnTrack).uppercased()
            return !track.isEmpty && seen.insert(track).inserted
        }
    }

    /// "Khách gửi 2 kiện, đã nhận 1/2"; rỗng khi chỉ có một kiện.
    public static func summary(_ p: CloudParcel, _ siblings: [CloudParcel]) -> String {
        guard !siblings.isEmpty else { return "" }
        let done = ([p] + siblings).filter { CloudRowMapper.isReceived($0) }.count
        return "Khách gửi \(siblings.count + 1) kiện, đã nhận \(done)/\(siblings.count + 1)"
    }

    /// id kiện -> "Gửi 2 kiện, nhận 1/2" cho mọi đơn TikTok về nhiều kiện (dòng ngắn ở danh sách).
    public static func shortTexts(_ all: [CloudParcel]) -> [String: String] {
        var groups: [String: [CloudParcel]] = [:]
        for p in all where p.platform == "TikTok" && !p.isDeleted {
            let code = trim(p.orderId)
            if code.isEmpty || trim(p.returnTrack).isEmpty { continue }
            groups[code, default: []].append(p)
        }
        var out: [String: String] = [:]
        for g in groups.values where g.count > 1 {
            for p in g {
                let others = of(p, in: g)
                if others.isEmpty { continue }
                let done = ([p] + others).filter { CloudRowMapper.isReceived($0) }.count
                out[p.id] = "Gửi \(others.count + 1) kiện, nhận \(done)/\(others.count + 1)"
            }
        }
        return out
    }

    /// "854180172575 · đã nhận 31/12" / "854180172575 · chưa nhận".
    public static func label(_ s: CloudParcel) -> String {
        let track = trim(s.returnTrack), day = Array(trim(s.recvDate))
        guard CloudRowMapper.isReceived(s) else { return track + " · chưa nhận" }
        return track + " · đã nhận" + (day.count >= 5 && day[2] == "/" ? " " + String(day[0..<5]) : "")
    }

    /// Món không có trong kiện này về ở kiện nào; nil khi không rõ (khi đó mới ghi "Không hoàn").
    public static func holder(_ item: CloudParcelItem, _ siblings: [CloudParcel]) -> CloudParcel? {
        guard item.returnedQty <= 0 else { return nil }
        return siblings.first { s in
            s.items.contains { $0.returnedQty > 0 && $0.product == item.product && $0.color == item.color && $0.size == item.size }
        }
    }
}
