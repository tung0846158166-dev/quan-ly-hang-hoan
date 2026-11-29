import Foundation

/// Cảnh báo "có thể sàn đã đổi mã vận đơn" (29/11/2026, ảnh 33) — giống máy tính (ReplacedTrackDetector).
/// Kiện CHƯA nhận có kiện anh em cùng sàn + cùng mã đơn + cùng lúc yêu cầu hoàn + cùng sản phẩm/màu/size nhưng khác mã vận đơn.
/// Không tự gộp / xóa: chỉ để người dùng kiểm tra.
public enum ReplacedTrack {
    /// mã dòng (`c`) cần cảnh báo -> các mã vận đơn anh em
    public static func find(_ rows: [OrderRow]) -> [String: [String]] {
        func norm(_ s: String) -> String { s.split(whereSeparator: { $0.isWhitespace }).joined(separator: " ").uppercased() }
        var groups: [String: [OrderRow]] = [:]
        for r in rows where !r.o.isEmpty && !r.rd.isEmpty && !r.c.isEmpty && !r.n.isEmpty {
            let key = [norm(r.p), norm(r.o), r.rd.trimmingCharacters(in: .whitespaces), norm(r.n), norm(r.co), norm(r.sz)].joined(separator: "#")
            groups[key, default: []].append(r)
        }
        var out: [String: [String]] = [:]
        for g in groups.values where g.count > 1 && Set(g.map { norm($0.c) }).count > 1 {
            for r in g where !r.rv && r.rcd.isEmpty {
                out[r.c] = g.filter { norm($0.c) != norm(r.c) }.map { $0.c }
            }
        }
        return out
    }
}
