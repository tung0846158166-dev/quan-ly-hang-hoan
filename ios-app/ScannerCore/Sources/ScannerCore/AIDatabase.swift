import Foundation
import SQLite3

/// Bản sao trong BỘ NHỚ của toàn bộ đơn để AI tự viết câu tra cứu (chủ dự án 01/01/2027: "hỏi gì cũng trả lời được").
/// Chỉ có các cột ghi trong `AIShared.rules`: KHÔNG có tên/SĐT/địa chỉ khách, ghi chú bị che số điện thoại.
/// Chỉ nhận một câu SELECT; dữ liệu thật không bao giờ được nối vào đây. Cùng lược đồ với máy tính `AiDatabase.cs` (sửa một bên phải sửa bên kia).
public final class AIDatabase {
    public static let maxRows = 40
    private static let maxCell = 160
    private static let maxStatements = 5
    /// Từ bao nhiêu cột thì trả từng giá trị kèm tên.
    private static let wideColumns = 9
    private static let maxTicks = 3_000

    private static let cols = [
        "id", "ma_don", "ma_van_don", "ma_van_don_tra", "ma_khac", "san", "nhom", "loai", "trang_thai", "trang_thai_san", "van_chuyen", "ngay_hoan", "ve_shop", "ngay_nhan", "ngay_nap",
        "tien", "so_luong", "ly_do", "ghi_chu", "theo_doi", "canh_bao", "nghi_that_lac", "nen_khieu_nai", "han_khieu_nai", "khieu_nai", "khieu_nai_luc", "khieu_nai_xong",
        "khieu_nai_ghi_chu", "hang_loi", "nguoi_dong_goi", "dong_goi_luc", "huy_sau_dong_goi", "san_hoan_tien_luc", "hoan_mot_phan", "chap_nhan_tra_luc", "khach_gui_luc", "luu_tru",
    ]
    private static let numeric: Set<String> = ["tien", "so_luong", "theo_doi", "nghi_that_lac", "nen_khieu_nai", "huy_sau_dong_goi", "hoan_mot_phan", "luu_tru"]
    private static let transient = unsafeBitCast(-1, to: sqlite3_destructor_type.self)

    private enum Value { case text(String), int(Int) }

    private var db: OpaquePointer?
    private var byCode: [String: String] = [:]   // mã -> id kiện
    private var ticks = 0
    private let calendar: Calendar

    public init?(parcels: [CloudParcel], scans: [[String: Any]] = [], now: Date, calendar: Calendar = CloudRowMapper.vietnamCalendar) {
        self.calendar = calendar
        guard sqlite3_open(":memory:", &db) == SQLITE_OK else { return nil }   // deinit tự đóng
        // LIKE không phân biệt hoa/thường tiếng Việt
        sqlite3_create_function(db, "like", 2, SQLITE_UTF8 | SQLITE_DETERMINISTIC, nil, { ctx, _, args in
            guard let args, let p = args[0].flatMap({ sqlite3_value_text($0) }), let t = args[1].flatMap({ sqlite3_value_text($0) }) else {
                sqlite3_result_int(ctx, 0); return
            }
            sqlite3_result_int(ctx, AIDatabase.like(String(cString: p), String(cString: t)) ? 1 : 0)
        }, nil, nil)
        let defs = Self.cols.map { $0 + (Self.numeric.contains($0) ? " INTEGER" : " TEXT") }.joined(separator: ",")
        exec("CREATE TABLE kien(\(defs)); CREATE TABLE da_xoa(\(defs)); CREATE TABLE mon(kien_id TEXT, mau_ma TEXT, ten TEXT, premium INTEGER, mau TEXT, size TEXT, sl_mua INTEGER, sl_hoan INTEGER, tien INTEGER, sku TEXT); CREATE TABLE nhat_ky(luc TEXT, loai TEXT, chi_tiet TEXT); BEGIN")
        fill(parcels, now: now)
        insert("nhat_ky", 3) { run in
            for s in scans {
                let at = (s["time"] as? String) ?? ""
                let detail = s.filter { $0.key != "time" }.sorted { $0.key < $1.key }.map { "\($0.value)" }.filter { !$0.isEmpty }.joined(separator: " · ")
                run([.text(day(at)), .text("Quét"), .text(AIOrderTools.maskPhones(detail))])
            }
        }
        exec("COMMIT; CREATE INDEX mon_kien ON mon(kien_id); CREATE INDEX kien_id ON kien(id); PRAGMA query_only=ON")
    }

    deinit { sqlite3_close(db) }

    private func fill(_ parcels: [CloudParcel], now: Date) {
        let nowMs = Int(now.timeIntervalSince1970 * 1000)
        // tên mẫu đã gộp (Premium và tên ngắn về cùng một mẫu), như phần thống kê sản phẩm
        var names = Set<String>()
        for p in parcels { for i in p.items { names.insert(ProductMetrics.stripPremium(i.product)) } }
        let families = ProductFamilies.build(rows: names.sorted().map { OrderRow(k: "m", c: "x", o: "", p: "", n: $0, co: "", sz: "", q: 1, rd: "", due: 0, st: "") })
        var shown: [String: String] = [:]
        for n in names { let d = families.display(families.key(n)); shown[n] = d.isEmpty ? n : d }

        insert("da_xoa", Self.cols.count) { gone in
            insert("kien", Self.cols.count) { live in
                for p in parcels {
                    let v = line(p, now: now, nowMs: nowMs)
                    if p.isDeleted { gone(v) } else { live(v) }
                }
            }
        }
        insert("mon", 10) { run in
            for p in parcels where !p.isDeleted {
                for c in [p.id, p.returnTrack, p.track, p.orderId] where !c.isEmpty && byCode[c.uppercased()] == nil { byCode[c.uppercased()] = p.id }
                let partial = p.items.contains { $0.returnedQty > 0 }
                func returned(_ i: CloudParcelItem) -> Int { partial ? i.returnedQty : max(1, i.qty) }
                let units = p.items.reduce(0) { $0 + returned($1) }, price = Int(p.price)
                var before = 0
                for i in p.items {
                    let plain = ProductMetrics.stripPremium(i.product), back = returned(i)
                    let share = units == 0 ? 0 : price * (before + back) / units - price * before / units   // chia hết tiền của kiện, cộng lại đúng bằng kiện
                    before += back
                    run([.text(p.id), .text(shown[plain] ?? plain), .text(i.product), .int(ProductMetrics.isPremium(name: i.product, color: i.color, size: i.size) ? 1 : 0),
                         .text(ReceivedStock.stripPremiumWords(i.color)), .text(ReceivedStock.stripPremiumWords(i.size)), .int(max(1, i.qty)), .int(back), .int(share), .text(i.sku ?? "")])
                }
            }
        }
    }

    private func line(_ p: CloudParcel, now: Date, nowMs: Int) -> [Value] {
        let type = p.orderType.trimmingCharacters(in: .whitespacesAndNewlines)
        let cancelled = type == "Đơn hủy" || type == "Đơn huỷ"
        let received = CloudRowMapper.isReceived(p), pending = CloudRowMapper.isPending(p)
        let arrived = CloudRowMapper.arrivedAt(p, calendar: calendar)
        let wait = pending ? arrived.map { now.timeIntervalSince($0) / 3600 } ?? 0 : 0
        let row = CloudRowMapper.row(p, now: now, calendar: calendar)
        let claim = row.map { ClaimWindow.needs($0, now: nowMs) } ?? false
        let track = p.track.isEmpty ? p.returnTrack : p.track
        var seen: Set<String> = [track]
        let others = ([p.returnTrack, p.altTrack, p.forwardTrack, p.returnOrderId] + p.trackingCodes + p.scanAliases)
            .filter { !$0.trimmingCharacters(in: .whitespaces).isEmpty && seen.insert($0).inserted }
        var said = Set<String>()
        let notes = [p.note, p.userNote, p.watchlistReason].filter { !$0.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty && said.insert($0).inserted }
        let partial = p.items.contains { $0.returnedQty > 0 } && p.items.contains { $0.returnedQty < max(1, $0.qty) }
        func flag(_ b: Bool) -> Value { .int(b ? 1 : 0) }
        var v: [Value] = [.text(p.id), .text(p.orderId), .text(track), .text(p.returnTrack == track ? "" : p.returnTrack), .text(others.joined(separator: " ")),
                          .text(p.platform), .text(cancelled ? "hủy" : "hoàn"), .text(p.orderType), .text(received ? "Đã nhận" : pending ? "Đang chờ" : p.status)]
        v += [.text(p.platformStatusText), .text(p.carrier), .text(day(p.returnDate)), .text(cancelled ? "" : stamp(arrived)), .text(day(p.recvDate)), .text(day(p.importedAt))]
        v += [.int(Int(p.price)), .int(p.items.reduce(0) { $0 + max(1, $1.qty) }), .text(Self.reason(p.note)), .text(AIOrderTools.maskPhones(notes.joined(separator: " · ")))]
        v += [flag(p.isWatchlist), .text(wait >= 24 ? "đỏ" : wait >= 12 ? "vàng" : "")]
        v += [flag(row.map { LongWait.isSuspectLost($0, now: nowMs) && !OffPlatform.isOffPlatform($0) } ?? false), flag(claim)]
        v += [.text(claim ? stamp(row.map { Date(timeIntervalSince1970: Double($0.ct > 0 ? ReturnProgress.lastDay($0.ct) + 86_340_000 : ClaimWindow.due($0)) / 1000) }) : ""), .text(p.complaintStatus), .text(day(p.complaintAt)), .text(day(p.complaintDoneAt))]
        v += [.text(AIOrderTools.maskPhones(p.complaintNote)), .text(p.extra["defect"] ?? ""), .text(p.packedBy), .text(day(p.packedAt)), flag(cancelled && !p.packedBy.isEmpty)]
        v += [.text(pending ? day(p.extra["refundedAt"] ?? p.extra["rtRefunded"] ?? "") : ""), flag(partial), .text(day(p.extra["rtAccepted"] ?? "")), .text(day(p.extra["rtShipped"] ?? "")), flag(p.isArchived)]
        return v
    }

    // MARK: tra cứu

    /// Chạy một câu SELECT. Trả JSON {cot, dong, tong_dong} hoặc {error}, kèm id các kiện có trong kết quả.
    public func query(_ sql: String?) -> (json: String, ids: [String]) {
        // mô hình hay gửi vài câu SELECT một lượt: chạy lần lượt cho đỡ một vòng hỏi; có câu nào không phải SELECT thì từ chối hết
        let parts = Self.split(sql ?? "")
        if parts.isEmpty { return (Self.error("Thiếu câu SQL."), []) }
        if parts.count > Self.maxStatements { return (Self.error("Mỗi lượt tối đa \(Self.maxStatements) câu SELECT."), []) }
        for p in parts { if let why = Self.reject(p) { return (Self.error(why), []) } }
        if parts.count == 1 { return runOne(parts[0]) }
        var all: [String] = [], ids: [String] = []
        for p in parts {
            let r = runOne(p)
            all.append(r.json)
            for id in r.ids where !ids.contains(id) { ids.append(id) }
        }
        return ("{\"ket_qua\":[" + all.joined(separator: ",") + "]}", ids)
    }

    /// Tách các câu bằng dấu ; nằm ngoài dấu nháy.
    static func split(_ sql: String) -> [String] {
        var parts: [String] = [], cur = "", quoted = false
        for ch in sql {
            if ch == "'" { quoted.toggle() }
            if ch == ";" && !quoted { parts.append(cur); cur = "" } else { cur.append(ch) }
        }
        parts.append(cur)
        return parts.map { $0.trimmingCharacters(in: .whitespacesAndNewlines) }.filter { !$0.isEmpty }
    }

    private func runOne(_ q: String) -> (json: String, ids: [String]) {
        ticks = 0
        sqlite3_progress_handler(db, 100_000, { p in
            let me = Unmanaged<AIDatabase>.fromOpaque(p!).takeUnretainedValue()
            me.ticks += 1
            return me.ticks > AIDatabase.maxTicks ? 1 : 0   // câu chạy quá lâu (vd lặp vô tận): dừng
        }, Unmanaged.passUnretained(self).toOpaque())
        defer { sqlite3_progress_handler(db, 0, nil, nil) }

        var st: OpaquePointer?
        guard sqlite3_prepare_v2(db, q, -1, &st, nil) == SQLITE_OK else { sqlite3_finalize(st); return (failure(), []) }
        let n = Int(sqlite3_column_count(st))
        let head = (0..<n).map { String(cString: sqlite3_column_name(st, Int32($0))) }
        let codeCols = (0..<n).filter { ["id", "kien_id", "ma_van_don_tra", "ma_van_don", "ma_don"].contains(head[$0].lowercased()) }
        var rows: [[Any]] = [], ids: [String] = [], total = 0
        var rc = sqlite3_step(st)
        while rc == SQLITE_ROW {
            total += 1
            if total <= Self.maxRows {
                rows.append((0..<n).map { cell(st, Int32($0)) })
                for c in codeCols {
                    guard let t = sqlite3_column_text(st, Int32(c)), let id = byCode[String(cString: t).uppercased()] else { continue }
                    if !ids.contains(id) { ids.append(id) }
                    break
                }
            } else if total >= 20_000 { rc = SQLITE_DONE; break }
            rc = sqlite3_step(st)
        }
        let message = rc == SQLITE_DONE ? "" : failure()
        sqlite3_finalize(st)
        if !message.isEmpty { return (message, []) }
        // câu có LIMIT mà đầy dòng: đếm lại không giới hạn để AI không lấy số dòng hiện làm tổng
        if total > 1, let r = q.range(of: #"\s+limit\s+\d+$"#, options: [.regularExpression, .caseInsensitive]),
           Int(q[r].filter { $0.isNumber }) == total, let all = count("SELECT COUNT(*) FROM (\(q[..<r.lowerBound]))") { total = all }
        var res: [String: Any] = ["cot": head, "dong": rows, "tong_dong": total]
        // tổng từng cột số nguyên, tính sẵn vì mô hình cộng nhẩm hay sai
        if rows.count > 1, total == rows.count, n < Self.wideColumns {
            var sums: [String: Int] = [:]
            for i in 0..<n {
                let nums = rows.compactMap { $0[i] as? Int }
                if nums.count == rows.count { sums[head[i]] = nums.reduce(0, +) }
            }
            if !sums.isEmpty { res["cong_cot"] = sums }
        }
        if n >= Self.wideColumns {   // hàng dài nhiều cột: mô hình đọc lệch cột rồi nói sai (01/01/2027), nên ghi kèm tên từng giá trị và bỏ mục trống
            res["cot"] = ["mỗi dòng ghi kèm tên; mục không có tên = trống"]
            let few = rows.count <= 3
            res["dong"] = rows.map { row in
                var o: [String: Any] = [:]
                for (i, v) in row.enumerated() where !(v is NSNull) && (v as? String) != "" {
                    let key = head[i], label = AIShared.labels[key] ?? key
                    if Self.numeric.contains(key), key != "tien", key != "so_luong" {   // cột 0/1: chỉ ghi khi có
                        if (v as? Int) == 1 { o[label] = "có" }
                    } else { o[label] = v }
                }
                if few, let id = o["id"] as? String { o["sản phẩm trong kiện"] = itemsOf(id) }   // xem chi tiết một mã: kèm luôn sản phẩm, đỡ một lượt hỏi AI
                return o
            } as [[String: Any]]
        }
        if total > rows.count { res["luu_y"] = "Chỉ hiện \(rows.count) dòng đầu trong \(total). Cần tổng thì dùng COUNT/SUM, đừng cộng tay." }
        return (Self.json(res), ids)
    }

    private func itemsOf(_ parcelId: String) -> String {
        var st: OpaquePointer?
        defer { sqlite3_finalize(st) }
        let sql = "SELECT group_concat(ten || ', màu ' || mau || ', size ' || size || ', mua ' || sl_mua || ', hoàn ' || sl_hoan, ' ; ') FROM mon WHERE kien_id=?"
        guard sqlite3_prepare_v2(db, sql, -1, &st, nil) == SQLITE_OK else { return "" }
        sqlite3_bind_text(st, 1, parcelId, -1, Self.transient)
        guard sqlite3_step(st) == SQLITE_ROW, let t = sqlite3_column_text(st, 0) else { return "" }
        return String(cString: t)
    }

    private func count(_ sql: String) -> Int? {
        var st: OpaquePointer?
        defer { sqlite3_finalize(st) }
        guard sqlite3_prepare_v2(db, sql, -1, &st, nil) == SQLITE_OK, sqlite3_step(st) == SQLITE_ROW else { return nil }
        return Int(sqlite3_column_int64(st, 0))
    }

    private func failure() -> String {
        Self.error(ticks > Self.maxTicks ? "Câu tra cứu chạy quá lâu, hãy viết gọn hơn." : String(cString: sqlite3_errmsg(db)) + ". Xem lại tên cột trong lược đồ rồi gọi lại.")
    }

    private func cell(_ st: OpaquePointer?, _ i: Int32) -> Any {
        switch sqlite3_column_type(st, i) {
        case SQLITE_NULL: return NSNull()
        case SQLITE_INTEGER: return Int(sqlite3_column_int64(st, i))
        case SQLITE_FLOAT:
            let d = sqlite3_column_double(st, i)
            return d.isFinite ? (d * 100).rounded() / 100 : 0
        default:
            let s = sqlite3_column_text(st, i).map { String(cString: $0) } ?? ""
            return s.count > Self.maxCell ? String(s.prefix(Self.maxCell)) + "…" : s
        }
    }

    static func reject(_ q: String) -> String? {
        let bare = q.replacingOccurrences(of: "'(?:[^']|'')*'", with: "''", options: .regularExpression)
        func has(_ p: String) -> Bool { bare.range(of: p, options: [.regularExpression, .caseInsensitive]) != nil }
        if !has(#"^(select|with)\b"#) { return "Chỉ được dùng câu SELECT (chỉ đọc)." }
        return has(#"\b(insert|update|delete|drop|alter|create|attach|detach|pragma|vacuum)\b"#) ? "Chỉ được đọc, không được sửa dữ liệu." : nil
    }

    private static func error(_ m: String) -> String { json(["error": m]) }
    private static func json(_ o: [String: Any]) -> String {
        guard let d = try? JSONSerialization.data(withJSONObject: o, options: [.withoutEscapingSlashes, .sortedKeys]) else { return "{}" }
        return String(data: d, encoding: .utf8) ?? "{}"
    }

    // MARK: chuẩn hóa

    private func stamp(_ d: Date?, time: Bool = true) -> String {
        guard let d else { return "" }
        let c = calendar.dateComponents([.year, .month, .day, .hour, .minute], from: d)
        let date = String(format: "%04d-%02d-%02d", c.year ?? 0, c.month ?? 0, c.day ?? 0)
        return time ? date + String(format: " %02d:%02d", c.hour ?? 0, c.minute ?? 0) : date
    }

    /// Ngày giờ về dạng so sánh được: "yyyy-MM-dd HH:mm", nguồn chỉ có ngày thì "yyyy-MM-dd"; không đọc được thì trống.
    func day(_ raw: String) -> String {
        var s = raw.trimmingCharacters(in: .whitespacesAndNewlines)
        if s.isEmpty { return "" }
        let hasTime = s.contains(":")
        if hasTime, s.prefix(3).contains(":"), let sp = s.firstIndex(of: " ") {   // "giờ trước ngày" của bản cũ và Salework
            let time = String(s[..<sp]), date = String(s[s.index(after: sp)...]).trimmingCharacters(in: .whitespaces)
            s = date + " " + time
        }
        return stamp(OrderStats.parseDate(s, calendar: calendar), time: hasTime)
    }

    /// Lý do của khách: bỏ tiền tố hệ thống; dòng do app/hãng vận chuyển ghi không phải lý do thì để trống; cùng nghĩa khác chữ thì gộp.
    static func reason(_ note: String) -> String {
        var s = note.trimmingCharacters(in: .whitespacesAndNewlines)
        for p in [#"^THẤT THOÁT\s*(\|\s*|\(Trạng thái Salework\)\s*)"#, #"^Hủy bởi người mua\s+lí do là:\s*"#] {
            s = s.replacingOccurrences(of: p, with: "", options: .regularExpression).trimmingCharacters(in: .whitespacesAndNewlines)
        }
        if s.hasPrefix("Đơn đổi hàng Viettel") || s.hasPrefix("Đơn ngoài sàn") || s.contains("Viettel Post ·") || s.hasPrefix("Khách gửi trả thành nhiều kiện") { return "" }
        let k = ProductMetrics.removeTones(s)
        if k.hasPrefix("doi y") || k.contains("khong con nhu cau") || k == "khac / doi y" { return "Đổi ý" }
        if k.contains("mo ta") { return "Khác mô tả" }
        if k.contains("giao") && k.contains("that bai") { return "Giao thất bại" }
        if k.contains("nham size") { return "Đặt nhầm size" }
        return AIOrderTools.maskPhones(s)
    }

    /// LIKE không phân biệt hoa/thường tiếng Việt; mẫu gõ KHÔNG dấu thì so không dấu ("ao den" khớp "Áo Đen").
    static func like(_ pattern: String, _ text: String) -> Bool {
        let p = pattern.precomposedStringWithCanonicalMapping.lowercased()
        var t = text.precomposedStringWithCanonicalMapping.lowercased()
        if ProductMetrics.removeTones(p) == p { t = ProductMetrics.removeTones(t) }
        let a = Array(p.unicodeScalars), b = Array(t.unicodeScalars)
        var i = 0, j = 0, star = -1, mark = 0
        while j < b.count {
            if i < a.count, a[i] == "%" { star = i; i += 1; mark = j }
            else if i < a.count, a[i] == "_" || a[i] == b[j] { i += 1; j += 1 }
            else if star >= 0 { i = star + 1; mark += 1; j = mark }
            else { return false }
        }
        while i < a.count, a[i] == "%" { i += 1 }
        return i == a.count
    }

    // MARK: SQLite

    private func exec(_ sql: String) { sqlite3_exec(db, sql, nil, nil, nil) }

    private func insert(_ table: String, _ n: Int, _ body: (([Value]) -> Void) -> Void) {
        var st: OpaquePointer?
        let marks = Array(repeating: "?", count: n).joined(separator: ",")
        guard sqlite3_prepare_v2(db, "INSERT INTO \(table) VALUES (\(marks))", -1, &st, nil) == SQLITE_OK else { return }
        defer { sqlite3_finalize(st) }
        body { values in
            for (i, v) in values.enumerated() {
                switch v {
                case .int(let x): sqlite3_bind_int64(st, Int32(i + 1), Int64(x))
                case .text(let s): sqlite3_bind_text(st, Int32(i + 1), s, -1, Self.transient)
                }
            }
            sqlite3_step(st)
            sqlite3_reset(st)
        }
    }
}
