import Foundation

/// Hạn khiếu nại (chủ dự án 27/12/2026): sàn cho 2 NGÀY kể từ lúc hàng về shop. Khác mốc nhắc quét vàng 12 giờ / đỏ 24 giờ (`due`, giữ nguyên).
/// Cùng quy tắc với máy tính `ClaimWindow`.
public enum ClaimWindow {
    public static let lengthMs = 2 * 86_400_000

    /// Kiện TikTok khách trả có hạn riêng theo quy định của sàn (01/01/2027, `ReturnProgress`); còn lại là 2 ngày từ lúc hàng về.
    public static func due(_ r: OrderRow) -> Int { r.ct > 0 ? r.ct : r.ar + lengthMs }

    /// Đơn "Cần khiếu nại": kho chưa quét nhận, chưa khiếu nại, sàn báo hàng hoàn đã về (hoặc kiện TikTok đã tới hạn khiếu nại). Không gồm đơn hủy và đơn ngoài sàn.
    public static func needs(_ r: OrderRow, now: Int) -> Bool {
        r.pd && r.k == "m" && !r.isCancelled && !r.isComplaint && !OffPlatform.isOffPlatform(r) && (r.ct > 0 ? ReturnProgress.claimReached(r, now: now) : r.ar > 0)
    }

    public static func isOpen(_ r: OrderRow, now: Int) -> Bool { now < due(r) }

    /// "Còn 9 giờ" / "Còn 1 ngày 3 giờ" / "Còn 40 phút" / "Hết hạn 3 ngày".
    public static func leftText(_ r: OrderRow, now: Int) -> String {
        if r.ct > 0 { return ReturnProgress.dueText(r.ct, now: now) }   // TikTok: hạn dự kiến, không đếm giờ
        let left = due(r) - now
        return left > 0 ? "Còn " + words(left) : "Hết hạn " + words(-left)
    }

    static func words(_ ms: Int) -> String {
        let h = ms / 3_600_000
        if h == 0 { return "\(max(1, ms / 60_000)) phút" }
        let d = h / 24
        if d == 0 { return "\(h) giờ" }
        return h % 24 == 0 ? "\(d) ngày" : "\(d) ngày \(h % 24) giờ"
    }

    /// Còn hạn lên trước (gấp nhất trên cùng), rồi tới hết hạn (vừa hết hạn trước).
    public static func sorted(_ rows: [OrderRow], now: Int) -> [OrderRow] {
        rows.sorted { a, b in
            let oa = isOpen(a, now: now), ob = isOpen(b, now: now)
            if oa != ob { return oa }
            return oa ? due(a) < due(b) : due(a) > due(b)
        }
    }
}

/// Soạn sẵn nội dung khiếu nại gửi sàn theo mẫu của chủ dự án (29/12/2026): một đoạn, DƯỚI 500 ký tự.
/// Chỉ dùng mã đơn, sản phẩm, giờ; KHÔNG có thông tin khách. Cùng câu chữ với máy tính `ComplaintDraft`.
public enum ComplaintDraft {
    public static let maxLength = 499
    /// Đã nhận kiện nhưng chưa chọn loại lỗi.
    public static let unspecified = "Có vấn đề"

    /// `problem` rỗng = kho chưa nhận được kiện.
    public static func build(orderId: String, track: String, platform: String, products: String, problem: String, note: String, arrivedAt: String, shippedAt: String = "") -> String {
        let trim = { (s: String) in s.trimmingCharacters(in: .whitespacesAndNewlines) }
        let orderId = trim(orderId), track = trim(track), arrived = trim(arrivedAt), name = trim(platform)
        var products = trim(products), note = trim(note)
        while note.hasSuffix(".") { note.removeLast() }
        let market = name.isEmpty || name == OffPlatform.name ? "bên vận chuyển" : name
        let head = orderId.isEmpty ? "Đơn mã hoàn \(track)" : "Đơn \(orderId)" + (track.isEmpty || track == orderId ? "" : " (mã hoàn \(track))")
        let what: String
        switch problem {
        case "" where !trim(shippedAt).isEmpty: what = "khách đã gửi trả hàng lúc \(trim(shippedAt)) nhưng tới nay shop chưa nhận được kiện này"   // sàn CHƯA giao tới shop
        case "": what = "\(market) báo kiện hoàn đã về shop" + (arrived.isEmpty ? "" : " lúc " + arrived) + " nhưng shop chưa nhận được kiện này"
        case "Sai hàng": what = "kiện hoàn nguyên niêm phong bị tráo thành 1 sản phẩm khác"
        case "Thiếu hàng": what = "kiện hoàn bị thiếu hàng so với đơn"
        case "Rách": what = "sản phẩm hoàn về bị rách, không bán lại được"
        case "Bẩn": what = "sản phẩm hoàn về bị bẩn, không bán lại được"
        case "Túi rỗng": what = "kiện hoàn là túi rỗng, không có sản phẩm bên trong"
        case ClaimReasons.used: what = "sản phẩm hoàn về đã qua sử dụng, không bán lại được"
        case ClaimReasons.refunded:
            what = (trim(shippedAt).isEmpty ? "" : "khách đã gửi trả hàng lúc \(trim(shippedAt)), ") + "\(market) đã hoàn tiền cho khách nhưng tới nay shop chưa nhận được hàng trả"
        case ClaimReasons.delivered: what = "\(market) báo kiện hoàn đã về shop" + (arrived.isEmpty ? "" : " lúc " + arrived) + " nhưng shop chưa nhận được kiện này"
        case ClaimReasons.lost: what = "kiện hoàn bị thất lạc, tới nay shop chưa nhận được"
        default: what = "kiện hoàn về có vấn đề"
        }
        let missing = problem.isEmpty || ClaimReasons.notReceived.contains(problem)
        let ask = missing ? "Đề nghị \(market) kiểm tra hành trình kiện hàng và bồi hoàn cho shop." : "Đề nghị \(market) kiểm tra và bồi hoàn cho shop."
        func text(_ p: String, _ n: String) -> String {
            let goods = p.isEmpty ? "hàng" : p, link = missing ? ", " : " nhưng ", extra = n.isEmpty ? "" : n + ". "
            return "\(head): Khách đặt \(goods)\(link)\(what). \(extra)\(ask)".precomposedStringWithCanonicalMapping
        }
        // dài quá: rút tên sản phẩm trước (đơn nhiều món), rồi mới rút phần ghi thêm
        var over = text(products, note).count - maxLength
        if over > 0 { products = shorten(products, max(120, products.count - over)) }
        over = text(products, note).count - maxLength
        if over > 0 { note = shorten(note, note.count - over) }
        return shorten(text(products, note), maxLength)
    }

    private static func shorten(_ s: String, _ limit: Int) -> String {
        if s.count <= limit { return s }
        if limit < 2 { return "" }
        var part = String(s.prefix(limit - 1))
        if let space = part.lastIndex(of: " "), part.distance(from: part.startIndex, to: space) > limit / 2 { part = String(part[..<space]) }
        while let last = part.last, " ,;".contains(last) { part.removeLast() }
        return part + "…"
    }

    /// Nội dung cho một đơn. `problem` / `note` để trống thì lấy lỗi đã đánh dấu và lý do khiếu nại đầu tiên của đơn.
    public static func text(_ r: OrderRow, problem: String = "", note: String = "", reason: String = "") -> String {
        var kind = problem.isEmpty ? r.df : problem
        if kind.isEmpty && r.rv { kind = unspecified }
        var detail = note
        // lý do chọn nhanh lúc khiếu nại (02/01/2027)
        let line = r.knn.split(separator: "\n").first.map(String.init) ?? ""
        let picked = ClaimReasons.split(reason.isEmpty ? line.range(of: ": ").map { String(line[$0.upperBound...]) } ?? line : reason)
        let usePicked = problem.isEmpty && note.isEmpty && r.df.isEmpty && !picked.reason.isEmpty
        if usePicked {
            detail = picked.extra
            if !r.rv || !ClaimReasons.notReceived.contains(picked.reason) { kind = picked.reason }   // kho đã nhận thì không viết "chưa nhận được"
        }
        if !usePicked, detail.isEmpty, !kind.isEmpty, let first = r.knn.split(separator: "\n").first {   // chưa nhận kiện: câu mẫu đã nói đủ
            // "ngày giờ · trạng thái: lý do" -> chỉ lấy lý do
            detail = first.range(of: ": ").map { String(first[$0.upperBound...]) } ?? String(first)
            if detail == kind { detail = "" }
            else if detail.hasPrefix(kind + ": ") { detail = String(detail.dropFirst(kind.count + 2)) }
        }
        var lines = ProductMetrics.productLines(for: r)
        if lines.contains(where: { $0.isPartialContext }) { lines = lines.filter { $0.isReturned } }
        let products = lines.map { l in
            [l.name, l.color, l.size, lines.count == 1 && r.q > 1 ? "x\(r.q)" : ""].filter { !$0.isEmpty }.joined(separator: " ")
        }.joined(separator: ", ")
        return build(orderId: r.o, track: r.c == r.o ? "" : r.c, platform: r.p, products: products, problem: kind, note: detail,
                     arrivedAt: r.rs > 0 ? (r.cw == "delivered" ? stamp(r.cf) : "") : r.ar > 0 && !r.isCancelled ? stamp(r.ar) : "",
                     shippedAt: r.rs > 0 && r.cw != "delivered" ? stamp(r.rs) : "")
    }

    private static func stamp(_ ms: Int) -> String {
        let f = DateFormatter()
        f.locale = Locale(identifier: "en_US_POSIX")
        f.timeZone = TimeZone(identifier: "Asia/Ho_Chi_Minh")
        f.dateFormat = "dd/MM/yyyy HH:mm"
        return f.string(from: Date(timeIntervalSince1970: Double(ms) / 1000))
    }
}
