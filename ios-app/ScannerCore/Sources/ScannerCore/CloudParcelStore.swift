import Foundation

/// Bản sao cục bộ các kiện lấy từ cloud + mốc đồng bộ (`rev`). Dùng để XEM khi mất mạng (chỉ đọc) và dựng danh sách dòng cho giao diện.
/// Có thể lưu ra tệp JSON (ghi nguyên tử). Không bao giờ xóa kiện (cloud cũng không xóa cứng).
public final class CloudParcelStore {
    private struct Disk: Codable {
        var rev: Int
        var parcels: [CloudParcel]
        var watch: [CloudWatchChange]?     // bản lưu cũ chưa có trường này
        var fields: Int?                   // phiên bản các trường của CloudParcel lúc lưu (bản cũ: không có)
    }

    /// TĂNG số này mỗi khi CloudParcel đọc thêm trường mới từ cloud. Bộ nhớ đệm lưu bằng phiên bản khác sẽ được tải lại toàn bộ một lần
    /// (đơn đã lưu từ bản app chưa biết trường mới thì thiếu dữ liệu đó, mà đồng bộ theo mốc không bao giờ tải lại chúng — lỗi 27/11/2026:
    /// bảng Khiếu nại trên điện thoại chỉ có đơn vừa sửa gần đây). 3 = có khiếu nại + ngày khiếu nại xong.
    public static let fieldsVersion = 3

    private let lock = NSLock()
    private var map: [String: CloudParcel] = [:]
    private var order: [String] = []        // thứ tự ổn định theo lần xuất hiện đầu tiên
    private var revValue = 0
    private var watchMap: [String: CloudWatchChange] = [:]   // id kiện -> tư cách thành viên Bảng Hàng Hoàn Về
    private let fileURL: URL?

    /// 01/12/2026: đọc tệp (~6.000 kiện, nhiều MB) KHÔNG còn chạy ngay trong init (init chạy trên luồng giao diện lúc mở app -> đứng màn hình).
    /// `deferLoad: true`: chỉ đọc khi cần lần đầu (`ensureLoaded`) hoặc khi gọi `preload()` từ luồng nền.
    public init(fileURL: URL? = nil, deferLoad: Bool = false) {
        self.fileURL = fileURL
        if !deferLoad { ensureLoaded() }
    }

    private let loadLock = NSLock()
    private var loaded = false
    /// Đọc tệp một lần (an toàn đa luồng). Gọi từ luồng nền lúc mở app để sẵn dữ liệu cũ.
    public func preload() { ensureLoaded() }
    private func ensureLoaded() {
        loadLock.lock(); defer { loadLock.unlock() }
        if loaded { return }
        load()
        loaded = true
    }

    public var rev: Int { ensureLoaded(); lock.lock(); defer { lock.unlock() }; return revValue }
    public var count: Int { ensureLoaded(); lock.lock(); defer { lock.unlock() }; return map.count }
    public func parcel(id: String) -> CloudParcel? { ensureLoaded(); lock.lock(); defer { lock.unlock() }; return map[id] }
    public var all: [CloudParcel] { ensureLoaded(); lock.lock(); defer { lock.unlock() }; return order.compactMap { map[$0] } }

    /// Áp một lô thay đổi từ cloud và nhớ mốc mới. Gọi `save()` sau khi bắt kịp.
    public func apply(_ parcels: [CloudParcel], rev newRev: Int, watch: [CloudWatchChange] = []) {
        ensureLoaded()
        lock.lock(); defer { lock.unlock() }
        for p in parcels { put(p) }
        for w in watch { watchMap[w.key] = w }
        revValue = max(revValue, newRev)
    }

    /// Tư cách thành viên Bảng Hàng Hoàn Về của một kiện (nil nếu chưa có dấu).
    public func watch(id: String) -> CloudWatchChange? { ensureLoaded(); lock.lock(); defer { lock.unlock() }; return watchMap[id] }

    /// Áp ngay kiện trả về từ thao tác ghi (không đổi mốc đồng bộ; lần `/sync` kế tiếp áp lại cũng không sao).
    public func upsertLocal(_ p: CloudParcel) {
        ensureLoaded()
        lock.lock(); defer { lock.unlock() }
        put(p)
    }

    private func put(_ p: CloudParcel) {
        // hai lần kéo chạy song song: bản về sau mà CŨ hơn thì bỏ, không đè trạng thái mới (rà lỗi 26/11/2026)
        if let old = map[p.id], p.rev > 0, old.rev > p.rev { return }
        if map[p.id] == nil { order.append(p.id) }
        map[p.id] = p
    }

    /// Quên toàn bộ (khi ghép sang cloud khác hoặc bỏ ghép).
    public func reset() {
        loadLock.lock(); loaded = true; loadLock.unlock()
        lock.lock(); defer { lock.unlock() }
        map = [:]; order = []; revValue = 0; watchMap = [:]
        if let u = fileURL { try? FileManager.default.removeItem(at: u) }
        if let u = rowsURL { try? FileManager.default.removeItem(at: u) }
    }

    // ---- danh sách dựng sẵn (mở app hiện ngay, không chờ giải mã toàn bộ kiện)
    private var rowsURL: URL? { fileURL?.appendingPathExtension("rows") }

    /// KHÔNG gọi `ensureLoaded`: đọc được ngay trong lúc tệp kiện còn đang giải mã ở luồng khác.
    public func cachedRows(now: Date) -> [OrderRow]? {
        guard let u = rowsURL, let d = try? Data(contentsOf: u) else { return nil }
        return RowsCache.decode(d, now: now)
    }

    /// Ghi danh sách vừa dựng. Đã bỏ ghép (kho trống) thì không ghi, tránh để lại dữ liệu cửa hàng cũ.
    public func saveRows(_ rows: [OrderRow]) {
        guard let u = rowsURL else { return }
        let d = RowsCache.encode(rows)
        lock.lock(); defer { lock.unlock() }
        guard !map.isEmpty else { return }
        try? d.write(to: u, options: .atomic)
    }

    /// Dòng cho giao diện (bỏ kiện đã xóa), đã sắp: đang chờ lên trước, hạn gần trước.
    public func rows(now: Date, calendar: Calendar = CloudRowMapper.vietnamCalendar) -> [OrderRow] {
        ensureLoaded()
        lock.lock()
        let marks = watchMap
        lock.unlock()
        return CloudRowMapper.rows(all, now: now, calendar: calendar, watch: marks)
    }

    // ---- lưu/đọc
    public func save() {
        guard let url = fileURL else { return }
        ensureLoaded()
        lock.lock()
        let disk = Disk(rev: revValue, parcels: order.compactMap { map[$0] }, watch: Array(watchMap.values), fields: Self.fieldsVersion)
        lock.unlock()
        guard let data = try? JSONEncoder().encode(disk) else { return }
        try? FileManager.default.createDirectory(at: url.deletingLastPathComponent(), withIntermediateDirectories: true)
        let tmp = url.appendingPathExtension("tmp")
        do {
            try data.write(to: tmp, options: .atomic)
            if FileManager.default.fileExists(atPath: url.path) {
                _ = try FileManager.default.replaceItemAt(url, withItemAt: tmp)
            } else {
                try FileManager.default.moveItem(at: tmp, to: url)
            }
        } catch {
            try? FileManager.default.removeItem(at: tmp)
        }
    }

    private func load() {
        guard let url = fileURL, let data = try? Data(contentsOf: url), let disk = try? JSONDecoder().decode(Disk.self, from: data) else { return }
        for p in disk.parcels { put(p) }
        for w in disk.watch ?? [] { watchMap[w.key] = w }
        // lưu từ bản app cũ hơn (thiếu trường): giữ đơn để xem khi mất mạng, nhưng mốc = 0 để lần đồng bộ tới tải lại toàn bộ và ghi đè
        revValue = disk.fields == Self.fieldsVersion ? disk.rev : 0
    }
}
