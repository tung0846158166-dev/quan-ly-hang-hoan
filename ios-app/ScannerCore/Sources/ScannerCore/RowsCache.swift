import Foundation
// Bộ nhớ đệm dòng phiên bản 3 (29/12/2026): thêm số trả của từng món.

/// Danh sách dòng ĐÃ DỰNG SẴN để mở app là hiện ngay (chỉ để xem tới khi dựng lại xong từ bản sao cloud).
/// Văn bản phân cách bằng ký tự điều khiển: đọc nhanh hơn nhiều so với giải mã JSON từng trường.
public enum RowsCache {
    private static let header = "QLHH-ROWS-6"
    private static let strings: [WritableKeyPath<OrderRow, String>] = [
        \.k, \.c, \.o, \.p, \.n, \.co, \.sz, \.rd, \.st, \.ty, \.wr, \.nt, \.rcd, \.ci, \.ps, \.x, \.rn, \.cr, \.kn, \.kna, \.knn, \.knd, \.df, \.dfa, \.ri, \.sb, \.rf, \.cw]
    private static let ints: [WritableKeyPath<OrderRow, Int>] = [\.q, \.due, \.lv, \.rw, \.rws, \.ar, \.pr, \.ra, \.rs, \.rr, \.cf, \.ct]
    private static let bools: [WritableKeyPath<OrderRow, Bool>] = [\.pre, \.pd, \.rv, \.wl]
    private static var fieldCount: Int { strings.count + ints.count + bools.count + 1 }

    private static func clean(_ s: String) -> String {
        guard s.utf8.contains(where: { $0 == 0x1E || $0 == 0x1F }) else { return s }
        return String(s.map { $0 == "\u{1E}" || $0 == "\u{1F}" ? " " : $0 })
    }

    public static func encode(_ rows: [OrderRow]) -> Data {
        var out = header
        for r in rows {
            var f: [String] = []
            f.reserveCapacity(fieldCount)
            for k in strings { f.append(clean(r[keyPath: k])) }
            for k in ints { f.append(String(r[keyPath: k])) }
            for k in bools { f.append(r[keyPath: k] ? "1" : "0") }
            f.append(clean(r.pid ?? ""))
            out += "\u{1E}"
            out += f.joined(separator: "\u{1F}")
        }
        return Data(out.utf8)
    }

    private static func text(_ s: ArraySlice<UInt8>) -> String { s.isEmpty ? "" : String(decoding: s, as: UTF8.self) }

    /// nil nếu tệp khác phiên bản hoặc hỏng BẤT KỲ dòng nào (không đoán, chờ dựng lại từ đầu).
    /// Mức cảnh báo tính lại theo `now` vì bản lưu có thể đã cũ nhiều giờ.
    public static func decode(_ data: Data, now: Date) -> [OrderRow]? {
        let nowMs = Int(now.timeIntervalSince1970 * 1000)
        let lines = [UInt8](data).split(separator: 0x1E, omittingEmptySubsequences: false)
        guard let h = lines.first, String(decoding: h, as: UTF8.self) == header else { return nil }
        var rows: [OrderRow] = []
        rows.reserveCapacity(lines.count)
        let blank = OrderRow(k: "", c: "", o: "", p: "", n: "", co: "", sz: "", q: 1, rd: "", due: 0, st: "")
        for line in lines.dropFirst() {
            let f = line.split(separator: 0x1F, omittingEmptySubsequences: false)
            guard f.count == fieldCount else { return nil }
            var r = blank
            var i = 0
            // gán thẳng (không qua key path) cho nhanh; CÙNG THỨ TỰ với `strings`
            r.k = text(f[0])
            r.c = text(f[1])
            r.o = text(f[2])
            r.p = text(f[3])
            r.n = text(f[4])
            r.co = text(f[5])
            r.sz = text(f[6])
            r.rd = text(f[7])
            r.st = text(f[8])
            r.ty = text(f[9])
            r.wr = text(f[10])
            r.nt = text(f[11])
            r.rcd = text(f[12])
            r.ci = text(f[13])
            r.ps = text(f[14])
            r.x = text(f[15])
            r.rn = text(f[16])
            r.cr = text(f[17])
            r.kn = text(f[18])
            r.kna = text(f[19])
            r.knn = text(f[20])
            r.knd = text(f[21])
            r.df = text(f[22])
            r.dfa = text(f[23])
            r.ri = text(f[24])
            r.sb = text(f[25])
            r.rf = text(f[26])
            r.cw = text(f[27])
            i = strings.count
            for k in ints {
                guard let v = Int(String(decoding: f[i], as: UTF8.self)) else { return nil }
                r[keyPath: k] = v; i += 1
            }
            for k in bools { r[keyPath: k] = f[i].first == 0x31; i += 1 }
            let pid = String(decoding: f[i], as: UTF8.self)
            r.pid = pid.isEmpty ? nil : pid
            if r.pd && r.due > 0 { r.lv = nowMs >= r.due ? 2 : (nowMs >= r.due - 12 * 3_600_000 ? 1 : 0) }
            rows.append(r)
        }
        return rows
    }
}

/// Khoảng thời gian quét (ngày + giờ, tính cả hai đầu; đầu cuối tính hết phút đã chọn).
public struct ScanTimeRange: Equatable, Sendable {
    public let fromMs: Int
    public let toMs: Int
    public init(from: Date, to: Date) {
        let a = min(from, to), b = max(from, to)
        fromMs = Int(a.timeIntervalSince1970 / 60) * 60_000
        toMs = Int(b.timeIntervalSince1970 / 60) * 60_000 + 59_999
    }
    public func contains(_ ms: Int) -> Bool { ms >= fromMs && ms <= toMs }
}
