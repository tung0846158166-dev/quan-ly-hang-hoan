import SwiftUI
import UIKit
import ScannerCore

enum OrderFilter: String, CaseIterable {
    case main = "Tất cả"
    case pending = "Chưa nhận"
    case overdue = "Quá hạn"
    case soon = "Sắp hạn"
    case partialReturn = "Hoàn 1 phần"
    case watch = "Theo dõi"
    case complaint = "Khiếu nại"
    case complaintOpen = "KN đang xử lý"
    case complaintWon = "KN thành công"
    case complaintLost = "KN thất bại"
    case arrived = "Đã về shop"
    case notArrived = "Chưa về shop"
    case arrivedPending = "Về shop chưa nhận"
    case suspectLost = "Nghi thất lạc"
    case needClaim = "Cần khiếu nại"
    case received = "Đã nhận"
    case cancelled = "Đơn hủy"
    case archived = "Lưu trữ"
    case pre = "Đặt trước"
    case all = "Toàn bộ"

    var accentColor: Color {
        switch self {
        case .overdue, .suspectLost, .needClaim: return Theme.danger
        case .soon, .watch: return Theme.warning
        case .complaint, .complaintOpen: return Theme.warning
        case .complaintWon: return Theme.success
        case .complaintLost: return Theme.danger
        case .arrived: return Theme.teal
        case .notArrived: return Theme.info
        case .received: return Theme.success
        case .partialReturn: return Theme.purple
        default: return Theme.accent
        }
    }
}

struct OrdersView: View {
    @EnvironmentObject var engine: SyncEngine
    @EnvironmentObject var store: SnapshotStore
    @EnvironmentObject var router: NotificationRouter
    @State private var query = ""
    @State private var filter: OrderFilter = .main
    @State private var selected: OrderRow?
    @State private var platform = ""
    @State private var showScanner = false
    @State private var shown: [OrderRow] = []
    /// 26/12/2026: chỉ dựng 200 đơn đầu, cuộn tới cuối thì hiện thêm. Trước đây đưa cả ~12.000 đơn vào List một lần: lần dựng đầu tiên SwiftUI
    /// phải xử lý hết trên luồng chính nên mở tab Đơn phải chờ. Số đếm, tìm kiếm, "Chọn hết" vẫn tính trên TOÀN BỘ đơn (`shown`).
    @State private var visibleCount = OrdersView.pageSize
    private static let pageSize = 200
    private var visibleRows: [OrderRow] { shown.count <= visibleCount ? shown : Array(shown.prefix(visibleCount)) }
    @State private var replaced: [String: [String]] = [:]   // nghi sàn đổi mã vận đơn (29/11/2026)
    @State private var counts: [OrderFilter: Int] = [:]
    @State private var scanned: Set<String> = []
    @State private var platforms: [String] = []
    @State private var returnWatchActive = 0
    @State private var cancelledPending = 0
    @State private var firstListReady = false
    @State private var selecting = false            // chọn nhiều đơn (09/12/2026)
    @State private var picked: Set<String> = []
    @State private var askBulkComplaint = false
    @State private var claimRow: OrderRow?         // đang hỏi khiếu nại một đơn ở lọc "Cần khiếu nại"
    @State private var bulkReason = ""
    @State private var afterPrepPending = 0
    @State private var offPlatformPending = 0
    @State private var productCount = 0
    @State private var listNowMs = Int(Date().timeIntervalSince1970 * 1000)
    // lọc ngày (28/11/2026, giống máy tính): loại ngày + khoảng ngày
    @State private var dateField: DateField = .returnDate
    @State private var dateRange: DateRangeChoice = .all
    @State private var customFrom = Calendar.current.date(byAdding: .day, value: -6, to: Date()) ?? Date()
    @State private var customTo = Date()
    @State private var showDateSheet = false
    /// Dấu "đã tính xong cho dữ liệu này" – class nên đổi giá trị KHÔNG làm vẽ lại màn hình.
    private final class ComputeStamp { var summary = ""; var replaced = ""; var filter = ""; var filterAt = Date.distantPast }
    @State private var stamp = ComputeStamp()

    enum DateField: String, CaseIterable { case returnDate = "Ngày hoàn / hủy", arrived = "Giờ hàng về shop", received = "Ngày nhận kho" }
    enum DateRangeChoice: String, CaseIterable { case all = "Mọi ngày", today = "Hôm nay", yesterday = "Hôm qua", d7 = "7 ngày", d30 = "30 ngày", month = "Tháng này", custom = "Chọn ngày…" }

    /// Khoảng ngày [from, to] (đầu ngày) theo lựa chọn; nil = không lọc ngày.
    private static func bounds(_ c: DateRangeChoice, from: Date, to: Date) -> (Date, Date)? {
        let cal = CloudRowMapper.vietnamCalendar
        let today = cal.startOfDay(for: Date())
        func back(_ d: Int) -> Date { cal.date(byAdding: .day, value: -d, to: today) ?? today }
        switch c {
        case .all: return nil
        case .today: return (today, today)
        case .yesterday: return (back(1), back(1))
        case .d7: return (back(6), today)
        case .d30: return (back(29), today)
        case .month: return (cal.date(from: cal.dateComponents([.year, .month], from: today)) ?? today, today)
        case .custom:
            let a = cal.startOfDay(for: min(from, to)), b = cal.startOfDay(for: max(from, to))
            return (a, b)
        }
    }

    /// Ngày của đơn theo loại ngày đang lọc (đầu ngày, giờ Việt Nam); nil = đơn không có ngày đó.
    private static func day(of r: OrderRow, _ f: DateField) -> Date? {
        let cal = CloudRowMapper.vietnamCalendar
        let d: Date?
        switch f {
        case .returnDate: d = OrderStats.parseDate(r.rd, calendar: cal)
        case .arrived: d = r.ar > 0 ? Date(timeIntervalSince1970: Double(r.ar) / 1000) : nil
        case .received: d = r.rv ? OrderStats.parseDate(r.rcd, calendar: cal) : nil
        }
        return d.map { cal.startOfDay(for: $0) }
    }

    private struct FilterOutput {
        var shown: [OrderRow]
        var counts: [OrderFilter: Int]
        var nowMs: Int
    }

    private struct SummaryOutput {
        var platforms: [String]
        var returnWatchActive: Int
        var cancelledPending: Int
        var afterPrepPending: Int
        var offPlatformPending: Int
        var productCount: Int
    }

    private static func matches(_ r: OrderRow, _ q: String, _ qc: String) -> Bool {
        if q.isEmpty { return true }
        for f in [r.c, r.o, r.x, r.n, r.co, r.sz, r.wr, r.nt] {
            if f.localizedCaseInsensitiveContains(q) { return true }
            if !qc.isEmpty && f.localizedCaseInsensitiveContains(qc) { return true }
        }
        return false
    }

    private static func belongs(_ r: OrderRow, _ f: OrderFilter, now: Int) -> Bool {
        switch f {
        case .all: return true
        case .main: return r.k == "m"
        case .pending: return r.pd && r.k == "m"
        case .overdue: return r.pd && r.k == "m" && r.alertLevel(now: now) == .overdue
        case .soon: return r.pd && r.k == "m" && r.alertLevel(now: now) == .soon
        case .partialReturn: return DashboardMetrics.isPartialReturn(r)
        case .watch: return r.isWatchedActive
        case .complaint: return r.isComplaint
        case .complaintOpen: return r.kn == "Đang xử lý"
        case .complaintWon: return r.kn == "Thành công"
        case .complaintLost: return r.kn == "Thất bại"
        case .arrived: return r.k == "m" && r.ar > 0
        case .notArrived: return r.k == "m" && r.pd && r.ar == 0
        case .arrivedPending: return r.k == "m" && r.pd && r.ar > 0
        case .suspectLost: return LongWait.isSuspectLost(r, now: now)
        case .needClaim: return ClaimWindow.needs(r, now: now)
        case .received: return r.rv && r.k == "m"
        case .cancelled: return r.isCancelled
        case .pre: return r.pre
        case .archived: return r.isArchived
        }
    }

    private static func computeFilter(rows: [OrderRow], query: String, platform: String, filter: OrderFilter,
                                      dateField: DateField = .returnDate, range: (Date, Date)? = nil) -> FilterOutput {
        let now = Int(Date().timeIntervalSince1970 * 1000)
        let q = query.trimmingCharacters(in: .whitespacesAndNewlines)
        let qc = q.isEmpty ? "" : TrackingCode.clean(q)
        let targetPlat = platform.isEmpty ? "" : DashboardMetrics.normalizedPlatform(platform)
        var counts: [OrderFilter: Int] = [:]
        var shown: [OrderRow] = []
        shown.reserveCapacity(min(rows.count, 512))
        for r in rows {
            if !targetPlat.isEmpty && DashboardMetrics.normalizedPlatform(r.p) != targetPlat { continue }
            if !matches(r, q, qc) { continue }
            if let rg = range {
                guard let d = day(of: r, dateField), d >= rg.0, d <= rg.1 else { continue }
            }
            let isMain = r.k == "m"
            let alert: DeadlineLevel = (isMain && r.pd) ? r.alertLevel(now: now) : .unknown
            counts[.all, default: 0] += 1
            if isMain {
                counts[.main, default: 0] += 1
                if r.pd {
                    counts[.pending, default: 0] += 1
                    if alert == .overdue { counts[.overdue, default: 0] += 1 }
                    else if alert == .soon { counts[.soon, default: 0] += 1 }
                }
                if r.rv { counts[.received, default: 0] += 1 }
            }
            if DashboardMetrics.isPartialReturn(r) { counts[.partialReturn, default: 0] += 1 }
            if r.isWatchedActive { counts[.watch, default: 0] += 1 }
            if r.isCancelled { counts[.cancelled, default: 0] += 1 }
            if r.isArchived { counts[.archived, default: 0] += 1 }
            if r.isComplaint {
                counts[.complaint, default: 0] += 1
                switch r.kn { case "Đang xử lý": counts[.complaintOpen, default: 0] += 1; case "Thành công": counts[.complaintWon, default: 0] += 1; case "Thất bại": counts[.complaintLost, default: 0] += 1; default: break }
            }
            if isMain && r.ar > 0 { counts[.arrived, default: 0] += 1 }
            if isMain && r.pd && r.ar == 0 { counts[.notArrived, default: 0] += 1 }
            if isMain && r.pd && r.ar > 0 { counts[.arrivedPending, default: 0] += 1 }
            if LongWait.isSuspectLost(r, now: now) { counts[.suspectLost, default: 0] += 1 }
            if ClaimWindow.needs(r, now: now) { counts[.needClaim, default: 0] += 1 }
            if r.pre { counts[.pre, default: 0] += 1 }
            if belongs(r, filter, now: now) { shown.append(r) }
        }
        if filter == .needClaim { shown = ClaimWindow.sorted(shown, now: now) }   // sắp hết hạn lên đầu
        return FilterOutput(shown: shown, counts: counts, nowMs: now)
    }

    private static func computeSummaries(rows: [OrderRow]) -> SummaryOutput {
        var platSet = Set<String>()
        var rwActive = 0
        var cxlPending = 0
        var prepPending = 0
        var offPending = 0
        for r in rows {
            if r.k == "m" && !r.rv && OffPlatform.isOffPlatform(r) { offPending += 1 }
            let p = DashboardMetrics.normalizedPlatform(r.p)
            if !p.isEmpty && p != "Khác" { platSet.insert(p) }
            if r.inReturnWatch && r.returnWatchStage < 4 { rwActive += 1 }
            if r.k == "c" && r.pd { cxlPending += 1 }   // 27/12/2026: "Không cần nhận" không còn là việc phải làm
            if r.pd && r.isCancelAfterPacking { prepPending += 1 }   // 09/12/2026: đơn này thuộc loại Đơn hủy, trước lọc nhầm đơn hoàn -> bảng trống
        }
        let prodCount = ProductMetrics.compute(rows: rows).products.count
        return SummaryOutput(
            platforms: Array(platSet).sorted(),
            returnWatchActive: rwActive,
            cancelledPending: cxlPending,
            afterPrepPending: prepPending,
            offPlatformPending: offPending,
            productCount: prodCount
        )
    }

    private var dataToken: String {
        "\(store.revision)|\(store.isDemoMode ? 1 : 0)|\(store.updatedAt?.timeIntervalSince1970 ?? 0)|\(store.rows.count)"
    }

    private var filterToken: String {
        "\(dataToken)|\(filter.rawValue)|\(platform)|\(query)|\(engine.items.count)|\(dateField.rawValue)|\(dateRange.rawValue)|\(customFrom.timeIntervalSince1970)|\(customTo.timeIntervalSince1970)"
    }

    private func applyPendingNavigation() {
        if let f = router.pendingOrdersFilter {
            filter = f
            router.pendingOrdersFilter = nil
        }
        if let p = router.pendingOrdersPlatform {
            platform = p
            router.pendingOrdersPlatform = nil
        }
    }

    var body: some View {
        NavigationStack {
            VStack(spacing: 4) {
                shortcutRow
                if store.hasData {
                    filterBar
                    if hasExtraFilter {
                        activePlatformStrip
                    }
                }

                List(visibleRows) { r in
                    Button {
                        Haptics.tap()
                        if selecting { if picked.contains(r.id) { picked.remove(r.id) } else { picked.insert(r.id) } }
                        else { selected = r }
                    } label: {
                        HStack(spacing: 8) {
                            if selecting {
                                Image(systemName: picked.contains(r.id) ? "checkmark.circle.fill" : "circle")
                                    .font(.title3).foregroundColor(picked.contains(r.id) ? Theme.accent : .secondary)
                            }
                            orderCard(r, now: listNowMs)
                        }
                    }
                    .contextMenu {
                        Button { selecting = true; picked = [r.id] } label: { Label("Chọn nhiều đơn", systemImage: "checkmark.circle") }
                    }
                    .buttonStyle(.plain)
                    .overlay(alignment: .bottomTrailing) {
                        if filter == .needClaim && !selecting && engine.cloudActive {
                            Button { Haptics.tap(); claimRow = r } label: {
                                Text("Khiếu nại").font(.footnote.bold()).padding(.horizontal, 12).frame(minHeight: 32)
                                    .background(Theme.purple).foregroundColor(.white).clipShape(Capsule())
                            }
                            .buttonStyle(.borderless)
                            .padding(8)
                        }
                    }
                    .listRowSeparator(.hidden)
                    .listRowBackground(Color.clear)
                    .listRowInsets(EdgeInsets(top: 5, leading: Theme.screenPadding, bottom: 5, trailing: Theme.screenPadding))
                    .onAppear {
                        // tới dòng gần cuối thì hiện thêm một trang
                        if visibleCount < shown.count, let i = visibleRows.firstIndex(where: { $0.id == r.id }), i >= visibleRows.count - 20 {
                            visibleCount += OrdersView.pageSize
                        }
                    }
                }
                .listStyle(.plain)
                .scrollContentBackground(.hidden)
                .refreshable {
                    guard !store.isDemoMode else { return }
                    Haptics.tap()
                    engine.requestSnapshot()
                    try? await Task.sleep(nanoseconds: 1_500_000_000)
                }
                .overlay {
                    if !store.hasData {
                        emptyOrdersView
                    } else if !firstListReady {
                        ProgressView()
                    } else if shown.isEmpty {
                        VStack(spacing: 6) {
                            Image(systemName: "magnifyingglass")
                                .font(.title3)
                                .foregroundStyle(.secondary)
                            Text("Không có đơn phù hợp")
                                .font(Theme.Typography.secondary)
                                .foregroundStyle(.secondary)
                        }
                    }
                }
            }
            .background(Theme.pageBackground.ignoresSafeArea())
            .searchable(text: $query, prompt: "Tìm mã vận đơn, mã đơn, sản phẩm...")
            .navigationTitle("Đơn hàng")
            .navigationBarTitleDisplayMode(.inline)
            .onAppear { applyPendingNavigation() }
            // đổi bộ lọc / tìm kiếm thì quay về trang đầu (dữ liệu tự làm mới thì KHÔNG đặt lại, để khỏi nhảy vị trí cuộn)
            .onChange(of: query) { _ in visibleCount = OrdersView.pageSize }
            .onChange(of: filter) { _ in visibleCount = OrdersView.pageSize }
            .onChange(of: platform) { _ in visibleCount = OrdersView.pageSize }
            .onChange(of: dateField) { _ in visibleCount = OrdersView.pageSize }
            .onChange(of: dateRange) { _ in visibleCount = OrdersView.pageSize }
            .onChange(of: router.pendingOrdersFilter) { _ in applyPendingNavigation() }
            .onChange(of: router.pendingOrdersPlatform) { _ in applyPendingNavigation() }
            // Chỉ tính lại số liệu chip lối tắt + danh sách sàn + số mặt hàng khi dữ liệu đơn đổi (không tính lại khi gõ tìm kiếm).
            .task(id: dataToken) {
                // Mỗi lần chuyển tab về, SwiftUI chạy lại .task dù dữ liệu không đổi -> trước đây tính lại cả 5.000+ đơn và gán lại
                // danh sách khiến bảng đơ. Nay: dữ liệu y nguyên thì bỏ qua.
                if stamp.summary == dataToken { return }
                let rowsSnapshot = store.rows
                let tokenAtStart = dataToken
                let summary = await Task.detached(priority: .userInitiated) {
                    Self.computeSummaries(rows: rowsSnapshot)
                }.value
                guard !Task.isCancelled else { return }
                stamp.summary = tokenAtStart
                if platforms != summary.platforms { platforms = summary.platforms }
                if returnWatchActive != summary.returnWatchActive { returnWatchActive = summary.returnWatchActive }
                if cancelledPending != summary.cancelledPending { cancelledPending = summary.cancelledPending }
                if afterPrepPending != summary.afterPrepPending { afterPrepPending = summary.afterPrepPending }
                if offPlatformPending != summary.offPlatformPending { offPlatformPending = summary.offPlatformPending }
                if productCount != summary.productCount { productCount = summary.productCount }
            }
            // Cảnh báo "có thể sàn đã đổi mã": tính riêng, không bắt danh sách phải chờ.
            .task(id: dataToken) {
                if stamp.replaced == dataToken { return }
                let rowsSnapshot = store.rows
                let tokenAtStart = dataToken
                let rep = await Task.detached(priority: .utility) { ReplacedTrack.find(rowsSnapshot) }.value
                guard !Task.isCancelled else { return }
                stamp.replaced = tokenAtStart
                if replaced != rep { replaced = rep }
            }
            // Lọc 5.000 đơn trên luồng nền + debounce nhẹ khi gõ tìm kiếm để cuộn/gõ mượt 60fps.
            .task(id: filterToken) {
                let q = query
                // Quay lại tab mà bộ lọc + dữ liệu không đổi và mới tính dưới 60 giây (còn đúng mốc quá hạn): không tính lại.
                let tokenAtStart = filterToken
                if stamp.filter == tokenAtStart, Date().timeIntervalSince(stamp.filterAt) < 60 {
                    let sc = engine.scannedReturnCodes
                    if scanned != sc { scanned = sc }
                    return
                }
                if !q.isEmpty {
                    try? await Task.sleep(nanoseconds: 120_000_000)
                    guard !Task.isCancelled else { return }
                }
                let rowsSnapshot = store.rows
                let currentShown = shown
                let plat = platform
                let activeFilter = filter
                let field = dateField
                let rng = Self.bounds(dateRange, from: customFrom, to: customTo)
                let scannedNow = engine.scannedReturnCodes
                // So sánh danh sách cũ/mới ngay trên luồng nền: giống hệt thì không gán lại (gán lại 1.000+ dòng làm List dựng lại, gây đơ).
                let out = await Task.detached(priority: .userInitiated) { () -> (FilterOutput, Bool) in
                    let r = Self.computeFilter(rows: rowsSnapshot, query: q, platform: plat, filter: activeFilter, dateField: field, range: rng)
                    return (r, r.shown == currentShown)
                }.value
                guard !Task.isCancelled else { return }
                let result = out.0
                stamp.filter = tokenAtStart
                stamp.filterAt = Date()
                if !out.1 { shown = result.shown }
                if counts != result.counts { counts = result.counts }
                if !out.1 { listNowMs = result.nowMs }
                if scanned != scannedNow { scanned = scannedNow }
                firstListReady = firstListReady || !rowsSnapshot.isEmpty
            }
            .toolbar {
                ToolbarItem(placement: .navigationBarLeading) {
                    Button(selecting ? "Xong" : "Chọn") {
                        Haptics.tap()
                        if selecting { endSelecting() } else { selecting = true }
                    }
                    .disabled(shown.isEmpty && !selecting)
                }
                ToolbarItemGroup(placement: .navigationBarTrailing) {
                    Button {
                        Haptics.tap()
                        showScanner = true
                    } label: {
                        Image(systemName: "qrcode.viewfinder")
                    }
                    .accessibilityLabel("Quét mã để tìm đơn")

                    if !store.isDemoMode {
                        Button {
                            Haptics.tap()
                            engine.requestSnapshot()
                        } label: {
                            Image(systemName: "arrow.clockwise")
                        }
                        .accessibilityLabel("Cập nhật danh sách đơn")
                    }
                }
            }
            .safeAreaInset(edge: .bottom) { if selecting { bulkBar } }
            .alert("Lý do khiếu nại \(picked.count) đơn", isPresented: $askBulkComplaint) {
                TextField("Thiếu hàng, sai hàng, hàng hỏng, mất kiện…", text: $bulkReason)
                Button("Khiếu nại") { engine.sendComplaints(pickedRows, reason: bulkReason); endSelecting() }
                    .disabled(bulkReason.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty)
                Button("Hủy", role: .cancel) {}
            }
            .alert("Khiếu nại đơn này?", isPresented: Binding(get: { claimRow != nil }, set: { if !$0 { claimRow = nil } }), presenting: claimRow) { r in
                Button("Khiếu nại và chép nội dung") {
                    UIPasteboard.general.string = ComplaintDraft.text(r)
                    engine.sendComplaint(r, status: "Đang xử lý", reason: "Sàn báo đã về shop nhưng kho chưa nhận được")
                }
                Button("Hủy", role: .cancel) {}
            } message: { r in
                Text("\(r.o.isEmpty ? r.c : r.o)\nĐã tìm trong kho mà không thấy thì hãy khiếu nại. App chuyển đơn sang mục Khiếu nại và chép sẵn nội dung để bạn dán lên sàn.")
            }
            .sheet(item: $selected) { DetailView(row: $0) }
            .onAppear { if ScreenshotMode.openDetail, selected == nil { selected = store.rows.first(where: { !$0.n.isEmpty && $0.k == "m" }) ?? store.rows.first } }
            .sheet(isPresented: $showDateSheet) {
                NavigationStack {
                    Form {
                        Picker("Loại ngày", selection: $dateField) {
                            ForEach(DateField.allCases, id: \.self) { Text($0.rawValue).tag($0) }
                        }
                        DatePicker("Từ ngày", selection: $customFrom, displayedComponents: .date)
                        DatePicker("Đến ngày", selection: $customTo, displayedComponents: .date)
                    }
                    .navigationTitle("Chọn khoảng ngày")
                    .navigationBarTitleDisplayMode(.inline)
                    .toolbar {
                        ToolbarItem(placement: .confirmationAction) { Button("Lọc") { dateRange = .custom; showDateSheet = false } }
                        ToolbarItem(placement: .cancellationAction) { Button("Đóng") { showDateSheet = false } }
                    }
                }
                .presentationDetents([.medium])
            }
            .sheet(isPresented: $showScanner) {
                ScanSearchSheet { cleanedCode in
                    query = cleanedCode
                    filter = .all
                    let rowsSnapshot = store.rows
                    let res = Self.computeFilter(rows: rowsSnapshot, query: cleanedCode, platform: platform, filter: .all)
                    shown = res.shown
                    counts = res.counts
                    listNowMs = res.nowMs
                    if res.shown.count == 1, let only = res.shown.first {
                        selected = only
                    }
                }
            }
        }
    }

    // MARK: - Bảng phụ: 5 ô chia đều một hàng, không cuộn (chủ dự án 27/11/2026: gọn lại phần lựa chọn)
    private enum MoreTable: Hashable { case shelf, afterPrep, defects, products }
    @State private var moreTable: MoreTable?

    private var shortcutRow: some View {
        HStack(spacing: 8) {
            NavigationLink { ReturnWatchView() } label: {
                tableTile(icon: "arrow.uturn.backward", title: "Hoàn về", count: returnWatchActive, color: Theme.teal)
            }
            NavigationLink { CancelledTableView() } label: {
                tableTile(icon: "xmark.circle.fill", title: "Đơn hủy", count: cancelledPending, color: Theme.danger)
            }
            NavigationLink { OffPlatformView() } label: {
                tableTile(icon: "storefront.fill", title: "Ngoài sàn", count: offPlatformPending, color: Theme.success)
            }
            NavigationLink { ReceivedStockView() } label: {
                tableTile(icon: "archivebox.fill", title: "Sẵn kho", count: nil, color: Theme.teal)
            }
            // 3 bảng ít dùng gom vào một nút để hàng trên gọn (24/12/2026)
            Menu {
                Button { moreTable = .shelf } label: { Label("Chờ vào kệ", systemImage: "tray.and.arrow.down.fill") }
                Button { moreTable = .afterPrep } label: { Label(afterPrepPending > 0 ? "Hủy sau đóng gói (\(afterPrepPending))" : "Hủy sau đóng gói", systemImage: "shippingbox.fill") }
                Button { moreTable = .defects } label: { Label("Có vấn đề", systemImage: "exclamationmark.triangle.fill") }
                Button { moreTable = .products } label: { Label("Sản phẩm", systemImage: "tshirt.fill") }
            } label: {
                tableTile(icon: "ellipsis.circle.fill", title: "Khác", count: afterPrepPending > 0 ? afterPrepPending : nil, color: Theme.accent)
            }
        }
        .buttonStyle(.plain)
        .padding(.horizontal, Theme.screenPadding)
        .padding(.top, 2)
        .navigationDestination(isPresented: Binding(get: { moreTable != nil }, set: { if !$0 { moreTable = nil } })) {
            switch moreTable {
            case .shelf: WaitingShelfView()
            case .afterPrep: CancelAfterPrepView()
            case .defects: DefectsView()
            case .products: ProductStatsView()
            case nil: EmptyView()
            }
        }
    }

    /// Ô bảng: biểu tượng + số cần xử lý (góc), tên bên dưới; ô chia đều chiều ngang.
    private func tableTile(icon: String, title: String, count: Int?, color: Color) -> some View {
        let active = (count ?? 1) > 0
        return VStack(spacing: 3) {
            ZStack(alignment: .topTrailing) {
                Image(systemName: icon)
                    .font(.system(size: 19, weight: .semibold))
                    .foregroundColor(active ? color : .secondary)
                    .frame(width: 34, height: 28)
                if let c = count, c > 0 {
                    Text(c > 999 ? "999+" : "\(c)")
                        .font(.system(size: 9, weight: .bold, design: .rounded))
                        .monospacedDigit()
                        .foregroundColor(.white)
                        .padding(.horizontal, 4)
                        .padding(.vertical, 1)
                        .background(color)
                        .clipShape(Capsule())
                        .offset(x: 10, y: -5)
                }
            }
            Text(title)
                .font(Theme.Typography.captionBold)
                .foregroundColor(.primary)
                .lineLimit(1)
                .minimumScaleFactor(0.75)
        }
        .frame(maxWidth: .infinity, minHeight: 60)
        .background(Theme.cardBackground)
        .clipShape(RoundedRectangle(cornerRadius: 12, style: .continuous))
        .overlay(RoundedRectangle(cornerRadius: 12, style: .continuous).stroke(Color.primary.opacity(0.07), lineWidth: 0.7))
        .contentShape(Rectangle())
        .accessibilityLabel(count.map { "\(title), \($0) cần xử lý" } ?? title)
    }

    // MARK: - Lọc: 4 lựa chọn chính dạng thanh chia đều + nút "Lọc" gom phần còn lại và lọc sàn
    private static let primaryFilters: [OrderFilter] = [.main, .pending, .overdue, .received]
    private static let moreFilters: [OrderFilter] = [.needClaim, .arrivedPending, .suspectLost, .arrived, .notArrived, .soon, .watch, .complaintOpen, .complaintWon, .complaintLost, .complaint, .partialReturn, .pre, .cancelled, .archived, .all]

    private var filterBar: some View {
        HStack(spacing: 6) {
            HStack(spacing: 2) {
                ForEach(Self.primaryFilters, id: \.self) { f in
                    let on = filter == f
                    Button {
                        Haptics.tap()
                        filter = f
                    } label: {
                        VStack(spacing: 0) {
                            Text(f == .main ? "Tất cả" : f.rawValue)
                                .font(on ? Theme.Typography.captionBold : Theme.Typography.caption.weight(.medium))
                                .lineLimit(1)
                                .minimumScaleFactor(0.8)
                            Text("\(counts[f] ?? 0)")
                                .font(.system(.caption2, design: .rounded).bold())
                                .monospacedDigit()
                                .foregroundColor(on ? .white.opacity(0.9) : (f == .overdue && (counts[f] ?? 0) > 0 ? Theme.danger : .secondary))
                        }
                        .frame(maxWidth: .infinity, minHeight: 40)
                        .background(on ? f.accentColor : Color.clear)
                        .foregroundColor(on ? .white : .primary)
                        .clipShape(RoundedRectangle(cornerRadius: 9, style: .continuous))
                        .contentShape(Rectangle())
                    }
                    .buttonStyle(.plain)
                }
            }
            .padding(3)
            .background(Theme.cardBackground)
            .clipShape(RoundedRectangle(cornerRadius: 12, style: .continuous))
            .overlay(RoundedRectangle(cornerRadius: 12, style: .continuous).stroke(Color.primary.opacity(0.07), lineWidth: 0.7))

            moreFilterMenu
        }
        .padding(.horizontal, Theme.screenPadding)
    }

    private var hasExtraFilter: Bool { Self.moreFilters.contains(filter) || !platform.isEmpty || dateRange != .all }

    private var rangeLabel: String {
        guard let rg = Self.bounds(dateRange, from: customFrom, to: customTo) else { return "Mọi ngày" }
        let (a, b) = rg
        let f = DateFormatter(); f.dateFormat = "dd/MM"; f.timeZone = CloudRowMapper.vietnamCalendar.timeZone
        return a == b ? f.string(from: a) : "\(f.string(from: a)) – \(f.string(from: b))"
    }

    private var moreFilterMenu: some View {
        Menu {
            Section("Lọc thêm") {
                ForEach(Self.moreFilters, id: \.self) { f in
                    Button {
                        filter = f
                    } label: {
                        if filter == f { Label("\(f.rawValue) (\(counts[f] ?? 0))", systemImage: "checkmark") }
                        else { Text("\(f.rawValue) (\(counts[f] ?? 0))") }
                    }
                }
            }
            Section("Lọc ngày theo") {
                Picker("Loại ngày", selection: $dateField) {
                    ForEach(DateField.allCases, id: \.self) { Text($0.rawValue).tag($0) }
                }
                ForEach(DateRangeChoice.allCases, id: \.self) { c in
                    Button {
                        if c == .custom { showDateSheet = true } else { dateRange = c }
                    } label: {
                        if dateRange == c { Label(c == .custom ? rangeLabel : c.rawValue, systemImage: "checkmark") } else { Text(c.rawValue) }
                    }
                }
            }
            if !platforms.isEmpty {
                Section("Sàn") {
                    Button { platform = "" } label: {
                        if platform.isEmpty { Label("Tất cả sàn", systemImage: "checkmark") } else { Text("Tất cả sàn") }
                    }
                    ForEach(platforms, id: \.self) { p in
                        Button { platform = p } label: {
                            if platform == p { Label(p, systemImage: "checkmark") } else { Text(p) }
                        }
                    }
                }
            }
        } label: {
            VStack(spacing: 0) {
                Image(systemName: hasExtraFilter ? "line.3.horizontal.decrease.circle.fill" : "line.3.horizontal.decrease.circle")
                    .font(.system(size: 17, weight: .semibold))
                Text("Lọc").font(Theme.Typography.microBold)
            }
            .foregroundColor(hasExtraFilter ? .white : Theme.accent)
            .frame(width: 52, height: 46)
            .background(hasExtraFilter ? Theme.accent : Theme.cardBackground)
            .clipShape(RoundedRectangle(cornerRadius: 12, style: .continuous))
            .overlay(RoundedRectangle(cornerRadius: 12, style: .continuous).stroke(Color.primary.opacity(0.07), lineWidth: 0.7))
        }
        .accessibilityLabel("Lọc thêm và lọc theo sàn")
    }

    /// Dòng nhỏ báo đang lọc thêm (bấm ✕ để bỏ) — chỉ hiện khi có lọc phụ hoặc lọc sàn.
    private var activePlatformStrip: some View {
        HStack(spacing: 6) {
            Text("Đang lọc:")
                .font(Theme.Typography.caption)
                .foregroundStyle(.secondary)
            if Self.moreFilters.contains(filter) {
                removableChip(text: "\(filter.rawValue) (\(counts[filter] ?? 0))", color: filter.accentColor) { filter = .main }
            }
            if !platform.isEmpty {
                removableChip(text: platform, color: Theme.platformColor(platform)) { platform = "" }
            }
            if dateRange != .all {
                removableChip(text: "\(dateField == .returnDate ? "Hoàn" : dateField == .arrived ? "Về shop" : "Nhận kho"): \(rangeLabel)", color: Theme.accent) { dateRange = .all }
            }
            Spacer(minLength: 0)
        }
        .padding(.horizontal, Theme.screenPadding)
    }

    private func removableChip(text: String, color: Color, remove: @escaping () -> Void) -> some View {
        Button {
            Haptics.tap()
            remove()
        } label: {
            HStack(spacing: 4) {
                Text(text).font(Theme.Typography.captionBold).lineLimit(1)
                Image(systemName: "xmark").font(.system(size: 9, weight: .bold))
            }
            .padding(.horizontal, 9)
            .padding(.vertical, 4)
            .background(color.opacity(0.14))
            .foregroundColor(color == .secondary ? .primary : color)
            .clipShape(Capsule())
        }
        .buttonStyle(.plain)
    }

    // MARK: - Hàng đơn gọn 3 dòng
    // MARK: - Việc hôm nay (09/12/2026): chỉ hiện những lọc đang có đơn cần làm, bấm là lọc ngay
    private static let todayFilters: [OrderFilter] = [.needClaim, .overdue, .soon, .arrivedPending, .suspectLost, .complaintOpen, .watch]

    @ViewBuilder private var todayRow: some View {
        let items = Self.todayFilters.filter { (counts[$0] ?? 0) > 0 }
        if !items.isEmpty {
            ScrollView(.horizontal, showsIndicators: false) {
                HStack(spacing: 6) {
                    Text("Cần làm:").font(Theme.Typography.caption).foregroundStyle(.secondary)
                    ForEach(items, id: \.self) { f in
                        let on = filter == f
                        Button {
                            Haptics.tap()
                            filter = on ? .main : f
                        } label: {
                            Text("\(f.rawValue) \(counts[f] ?? 0)")
                                .font(Theme.Typography.captionBold)
                                .padding(.horizontal, 10).padding(.vertical, 6)
                                .background(on ? f.accentColor : f.accentColor.opacity(0.13))
                                .foregroundColor(on ? .white : f.accentColor)
                                .clipShape(Capsule())
                        }
                        .buttonStyle(.plain)
                    }
                }
                .padding(.horizontal, Theme.screenPadding)
            }
        }
    }

    // MARK: - Chọn nhiều đơn (09/12/2026): nhận / khiếu nại / bẩn / rách hàng loạt
    private var pickedRows: [OrderRow] { shown.filter { picked.contains($0.id) } }
    private func endSelecting() { selecting = false; picked = []; bulkReason = "" }

    private var bulkBar: some View {
        VStack(spacing: 8) {
            HStack {
                Text("Đã chọn \(picked.count) đơn").font(.subheadline.bold())
                Spacer()
                Button(picked.count == shown.count ? "Bỏ chọn hết" : "Chọn hết \(shown.count)") {
                    Haptics.tap()
                    if picked.count == shown.count { picked = [] } else { picked = Set(shown.map { $0.id }) }
                }
                .font(.subheadline)
            }
            HStack(spacing: 8) {
                bulkButton("Đã nhận", "checkmark.circle.fill", Theme.success) {
                    engine.sendOrderEdits(pickedRows.filter { $0.pd }, fields: ["st": "Hàng đã trả"]); endSelecting()
                }
                bulkButton("Khiếu nại", "exclamationmark.bubble.fill", Theme.purple) { bulkReason = ""; askBulkComplaint = true }
                bulkButton("Bẩn", "drop.fill", Theme.warning) { engine.sendDefects(pickedRows, value: "Bẩn"); endSelecting() }
                bulkButton("Rách", "scissors", Theme.danger) { engine.sendDefects(pickedRows, value: "Rách"); endSelecting() }
            }
            .disabled(picked.isEmpty)
        }
        .padding(12)
        .background(.regularMaterial)
    }

    private func bulkButton(_ title: String, _ icon: String, _ color: Color, action: @escaping () -> Void) -> some View {
        Button { Haptics.medium(); action() } label: {
            VStack(spacing: 2) {
                Image(systemName: icon).font(.system(size: 16, weight: .semibold))
                Text(title).font(.caption.bold())
            }
            .frame(maxWidth: .infinity, minHeight: 46)
        }
        .buttonStyle(.borderedProminent)
        .tint(color)
    }

    /// Mỗi đơn 2 dòng (24/12/2026, theo ý chủ dự án: bớt chữ, bớt biểu tượng, chữ to hơn):
    /// dòng 1 = chấm màu sàn + mã + hạn (màu chỉ khi sắp/quá hạn); dòng 2 = sản phẩm + trạng thái. Ghi chú xem trong chi tiết đơn.
    private func orderCard(_ r: OrderRow, now: Int) -> some View {
        let level = r.pd ? r.alertLevel(now: now) : .unknown
        let isPartial = DashboardMetrics.isPartialReturn(r)
        let variantText = [r.co, r.sz].filter { !$0.isEmpty }.joined(separator: " · ")

        return VStack(alignment: .leading, spacing: 7) {
            HStack(spacing: 8) {
                if !r.p.isEmpty {
                    Circle().fill(Theme.platformColor(r.p)).frame(width: 10, height: 10)
                }
                Text(r.c.isEmpty ? r.o : r.c)
                    .font(.system(.body, design: .monospaced).weight(.bold))
                    .foregroundColor(.primary)
                    .lineLimit(1)
                    .minimumScaleFactor(0.85)
                if r.wl {
                    Image(systemName: "star.fill").font(.system(size: 12)).foregroundColor(Theme.warning)
                }
                Spacer(minLength: 4)
                if filter == .needClaim {
                    Text(ClaimWindow.leftText(r, now: now))
                        .font(.subheadline.weight(.bold))
                        .foregroundColor(ClaimWindow.isOpen(r, now: now) ? Theme.danger : .secondary)
                        .lineLimit(1)
                } else if r.pd && r.due > 0 {
                    Text(Deadline.text(due: r.due, now: now))
                        .font(.subheadline.weight(.bold))
                        .foregroundColor(deadlineColor(level))
                        .lineLimit(1)
                } else if r.rv {
                    Text("Đã nhận").font(.subheadline.weight(.semibold)).foregroundColor(Theme.success)
                }
            }

            if let sib = replaced[r.c] {
                Text("⚠ Có thể sàn đã đổi mã: trùng yêu cầu hoàn với \(sib.joined(separator: ", ")). Chỉ 1 kiện thì xóa dòng này.")
                    .font(Theme.Typography.secondaryBold)
                    .foregroundColor(.orange)
                    .lineLimit(2)
            }

            HStack(spacing: 8) {
                Text(productLine(r, isPartial: isPartial, variantText: variantText))
                    .font(.subheadline)
                    .foregroundStyle(isPartial ? Theme.accent : Color.secondary)
                    .lineLimit(1)
                    .truncationMode(.tail)
                Spacer(minLength: 4)
                Text(statusLine(r))
                    .font(.footnote.weight(.semibold))
                    .foregroundStyle(statusColor(r))
                    .lineLimit(1)
                    .opacity(filter == .needClaim ? 0 : 1)   // chỗ này là nút Khiếu nại
            }
        }
        .frame(maxWidth: .infinity, alignment: .leading)
        .card(padding: 14, radius: Theme.cardRadius)
    }

    private func productLine(_ r: OrderRow, isPartial: Bool, variantText: String) -> String {
        if r.n.isEmpty { return r.p.isEmpty ? " " : DashboardMetrics.normalizedPlatform(r.p) }
        if isPartial {
            let lines = ProductMetrics.productLines(for: r)
            let names = lines.filter { $0.isReturned }.map { $0.name }
            let text = names.isEmpty ? r.rn : names.joined(separator: ", ")
            if !r.sb.isEmpty { return r.sb + " · " + text }   // món kia về ở kiện khác, không phải khách giữ lại
            return "Hoàn \(max(1, names.count))/\(max(1, lines.count)) · " + text
        }
        return (r.sb.isEmpty ? "" : r.sb + " · ") + (variantText.isEmpty ? r.n : r.n + " · " + variantText)
    }

    /// Trạng thái ngắn bằng chữ (không chấm tiến trình): một từ là đủ để quét mắt.
    private func statusLine(_ r: OrderRow) -> String {
        if r.isComplaint { return "Khiếu nại" }
        if r.inReturnWatch { return r.returnWatchStageName }
        if scanned.contains(r.c.uppercased()) { return "Đã quét" }
        if r.rv { return "Đã nhận kho" }
        if r.isCancelled { return "Đơn hủy" }
        if !r.st.isEmpty { return r.st }
        return r.pd ? "Chưa nhận" : "Đã xử lý"
    }

    private func statusColor(_ r: OrderRow) -> Color {
        if r.isComplaint { return Theme.complaintColor(r.kn) }
        if r.inReturnWatch { return stageColor(r.returnWatchStage) }
        if scanned.contains(r.c.uppercased()) || r.rv { return Theme.success }
        if r.isCancelled { return Theme.danger }
        return r.pd ? Theme.info : Color.secondary
    }

    @ViewBuilder
    private func statusProgressIndicator(_ r: OrderRow) -> some View {
        if r.inReturnWatch {
            let st = r.returnWatchStage
            let color = stageColor(st)
            HStack(spacing: 3) {
                ForEach(1...4, id: \.self) { k in
                    Circle()
                        .fill(k <= st ? color : Color.gray.opacity(0.25))
                        .frame(width: 5, height: 5)
                }
                Text(r.returnWatchStageName)
                    .font(Theme.Typography.microBold)
                    .foregroundColor(color)
                    .lineLimit(1)
            }
        } else if scanned.contains(r.c.uppercased()) {
            dotStatus("Đã quét", Theme.success)
        } else if r.rv {
            dotStatus("Đã nhận kho", Theme.success)
        } else if r.isCancelled {
            dotStatus("Đơn hủy", Theme.danger)
        } else if !r.st.isEmpty {
            dotStatus(r.st, r.pd ? Theme.info : .secondary)
        } else {
            dotStatus(r.pd ? "Chưa nhận" : "Đã xử lý", r.pd ? Theme.info : .secondary)
        }
    }

    private func dotStatus(_ text: String, _ color: Color) -> some View {
        HStack(spacing: 4) {
            Circle()
                .fill(color)
                .frame(width: 6, height: 6)
            Text(text)
                .font(Theme.Typography.microBold)
                .foregroundColor(color)
                .lineLimit(1)
        }
    }

    private var emptyOrdersView: some View {
        VStack(spacing: 12) {
            IconTile(systemName: "shippingbox.fill", color: Theme.accent, size: 46, cornerRadius: 13)
            Text("Chưa có dữ liệu đơn")
                .font(Theme.Typography.navTitle)
            Text("Đang mở dữ liệu. Chưa ghép thì vào Cài đặt → Cloud.")
                .font(Theme.Typography.caption)
                .foregroundStyle(.secondary)
                .multilineTextAlignment(.center)
                .padding(.horizontal, 24)
        }
        .padding(20)
    }

    private func deadlineColor(_ l: DeadlineLevel) -> Color {
        switch l {
        case .overdue: return Theme.danger
        case .soon: return Theme.warning
        case .normal: return Theme.success
        case .unknown: return .secondary
        }
    }

    private func stageColor(_ stage: Int) -> Color {
        switch stage {
        case 1: return Theme.info
        case 2: return Theme.teal
        case 3: return Theme.warning
        default: return Theme.success
        }
    }
}

/// Quét QR / mã vạch để điền vào ô tìm kiếm (lọc mã rác bằng `pickBest`, làm sạch URL/JSON, dừng khi vào nền).
struct ScanSearchSheet: View {
    let onCode: (String) -> Void
    var title: String = "Quét để tìm đơn"
    var hint: String = "Đưa mã vạch hoặc QR vào khung để tìm đơn"
    @EnvironmentObject var store: SnapshotStore
    @Environment(\.scenePhase) private var scenePhase
    @StateObject private var camera = CameraController()
    @Environment(\.dismiss) private var dismiss
    @State private var done = false

    var body: some View {
        NavigationStack {
            VStack(spacing: 10) {
                ZStack {
                    CameraPreview(controller: camera)
                    ScanGuide().stroke(Color.green.opacity(0.9), style: StrokeStyle(lineWidth: 3, lineCap: .round)).padding(14)
                }
                .frame(height: 300).background(Color.black)
                .clipShape(RoundedRectangle(cornerRadius: Theme.cardRadius, style: .continuous))
                .overlay(RoundedRectangle(cornerRadius: Theme.cardRadius, style: .continuous).stroke(Theme.accent, lineWidth: 2))
                Text(hint).font(Theme.Typography.caption).foregroundStyle(.secondary)
                Button { camera.setTorch(!camera.torchOn) } label: {
                    Label("Đèn", systemImage: camera.torchOn ? "flashlight.on.fill" : "flashlight.off.fill")
                        .frame(minHeight: Theme.minTapTarget)
                        .padding(.horizontal, 14)
                }
                .buttonStyle(.borderedProminent)
                .tint(Theme.accent)
                if camera.denied {
                    VStack(spacing: 6) {
                        Text("Chưa cho phép camera: vào Cài đặt iPhone để bật.")
                            .font(Theme.Typography.caption)
                            .foregroundColor(Theme.danger)
                            .multilineTextAlignment(.center)
                        Button("Mở Cài đặt iPhone") {
                            if let url = URL(string: UIApplication.openSettingsURLString) {
                                UIApplication.shared.open(url)
                            }
                        }
                        .font(Theme.Typography.captionBold)
                        .buttonStyle(.bordered)
                    }
                }
                Spacer()
            }
            .padding(Theme.screenPadding)
            .navigationTitle(title)
            .navigationBarTitleDisplayMode(.inline)
            .toolbar { ToolbarItem(placement: .navigationBarTrailing) { Button("Đóng") { dismiss() } } }
            .onAppear {
                camera.onCodes = { raws in
                    Task { @MainActor in
                        guard !done else { return }
                        guard let best = TrackingCode.pickBest(raws, isKnown: { code in store.lookup(TrackingCode.clean(code)) != nil }) else { return }
                        let cleaned = TrackingCode.clean(best)
                        guard !cleaned.isEmpty else { return }
                        done = true
                        Haptics.medium()
                        camera.stop()
                        onCode(cleaned)
                        dismiss()
                    }
                }
                if scenePhase == .active {
                    camera.start()
                }
            }
            .onChange(of: scenePhase) { phase in
                if phase == .active && !done {
                    camera.start()
                } else {
                    camera.stop()
                }
            }
            .onDisappear { camera.stop() }
        }
    }
}
