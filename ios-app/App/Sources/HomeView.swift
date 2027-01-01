import SwiftUI
import ScannerCore

/// Màn hình mở đầu "Tổng quan" (T036 - gọn & hiện đại):
/// Thanh trên inline với 1 dòng chào + ngày và nút Quét gọn; Hero vòng 84pt + dải 4 số liệu ngang;
/// Các thẻ xếp dọc gọn (Sản phẩm hoàn nhiều nhất, Hàng hoàn về, Cần xử lý ngay, Theo sàn, 7 ngày).
struct HomeView: View {
    @EnvironmentObject var engine: SyncEngine
    @EnvironmentObject var store: SnapshotStore
    @EnvironmentObject var router: NotificationRouter
    @Environment(\.accessibilityReduceMotion) private var reduceMotion
    @Environment(\.colorScheme) private var scheme

    @State private var summary = DashboardSummary()
    @State private var showMore = false
    private final class ComputeStamp { var token = "" }
    @State private var stamp = ComputeStamp()
    // tính ở nền khi danh sách đơn đổi: trước đây duyệt cả nghìn đơn mỗi lần màn hình vẽ lại
    @State private var recentComplaints: [OrderRow] = []
    @State private var processingComplaints = 0
    @State private var tiktokClaims = 0
    @State private var productStats = ProductStatsSummary()
    @State private var productDateRange: ProductDateRange = .all
    @State private var productFilteredRows: [OrderRow] = []
    @State private var hasProductDates = false
    @State private var selectedRow: OrderRow?
    @State private var showAllProductStats = false
    @State private var selectedProductStat: ProductStatItem?
    @State private var showSelectedProductStat = false

    private static let homeProductRanges: [ProductDateRange] = [.today, .days7, .days30, .thisMonth, .all]

    private static let todayFormatter: DateFormatter = {
        let f = DateFormatter()
        f.locale = Locale(identifier: "vi_VN")
        f.dateFormat = "EEE, dd/MM"
        return f
    }()

    private var recomputeToken: String {
        "\(productDateRange.rawValue)|\(store.revision)|\(store.isDemoMode ? 1 : 0)|\(store.updatedAt?.timeIntervalSince1970 ?? 0)|\(store.rows.count)"
    }

    @MainActor
    private func runRecompute() async {
        let rowsSnapshot = store.rows
        let statsSnapshot = store.stats
        let selectedRange = productDateRange
        let now = Date()
        // số liệu chính hiện trước, bảng sản phẩm (nặng hơn) tính sau
        let next = await Task.detached(priority: .userInitiated) {
            DashboardMetrics.compute(rows: rowsSnapshot, stats: statsSnapshot, now: now, urgentLimit: 3)
        }.value
        guard !Task.isCancelled else { return }
        summary = next
        let complaints = await Task.detached(priority: .userInitiated) {
            (CloudOps.recentComplaints(rowsSnapshot, limit: 3), rowsSnapshot.filter { $0.kn == "Đang xử lý" }.count)
        }.value
        guard !Task.isCancelled else { return }
        recentComplaints = complaints.0
        processingComplaints = complaints.1
        let claimNow = Int(now.timeIntervalSince1970 * 1000)
        tiktokClaims = rowsSnapshot.filter { ReturnProgress.isOpen($0, now: claimNow) }.count
        let result = await Task.detached(priority: .userInitiated) { () -> (DashboardSummary, ProductStatsSummary, [OrderRow], Bool) in
            let datesAvailable = ProductMetrics.hasAnyDate(rows: rowsSnapshot)
            let activeRange: ProductDateRange = datesAvailable ? selectedRange : .all
            let filteredProducts = ProductMetrics.filter(
                rows: rowsSnapshot,
                platform: .all,
                dateRange: activeRange,
                dateBasis: .returnDate,
                now: now
            )
            let nextProducts = ProductMetrics.compute(rows: filteredProducts)
            return (next, nextProducts, filteredProducts, datesAvailable)
        }.value
        guard !Task.isCancelled else { return }
        if reduceMotion {
            summary = result.0
            productStats = result.1
            productFilteredRows = result.2
            hasProductDates = result.3
        } else {
            withAnimation(.easeOut(duration: 0.20)) {
                summary = result.0
                productStats = result.1
                productFilteredRows = result.2
                hasProductDates = result.3
            }
        }
    }

    private var connectionStatus: (text: String, color: Color) {
        if store.isDemoMode {
            return ("Mẫu", Theme.accent)
        }
        if engine.cloudActive {
            return (CloudStatusText.label(engine.cloudState), CloudStatusText.tone(engine.cloudState).color)
        }
        return ("Chưa ghép cloud", .secondary)
    }

    private var formattedToday: String {
        let s = Self.todayFormatter.string(from: Date())
        return s.prefix(1).uppercased() + s.dropFirst()
    }

    private var greetingLine: String {
        "\(DashboardMetrics.greeting(for: Date())) · \(formattedToday)"
    }

    var body: some View {
        NavigationStack {
            List {
                if !store.hasData {
                    emptyStateSection
                        .listRowInsets(EdgeInsets(top: 8, leading: Theme.screenPadding, bottom: 6, trailing: Theme.screenPadding))
                        .listRowBackground(Color.clear)
                        .listRowSeparator(.hidden)

                    topProductsCard
                        .listRowInsets(EdgeInsets(top: 4, leading: Theme.screenPadding, bottom: 16, trailing: Theme.screenPadding))
                        .listRowBackground(Color.clear)
                        .listRowSeparator(.hidden)
                } else {
                    heroCard
                        .listRowInsets(EdgeInsets(top: 6, leading: Theme.screenPadding, bottom: 4, trailing: Theme.screenPadding))
                        .listRowBackground(Color.clear)
                        .listRowSeparator(.hidden)

                    metricsStrip
                        .listRowInsets(EdgeInsets(top: 4, leading: Theme.screenPadding, bottom: 4, trailing: Theme.screenPadding))
                        .listRowBackground(Color.clear)
                        .listRowSeparator(.hidden)

                    if summary.discrepancyCount > 0 && !engine.cloudActive {
                        discrepancyCard.plainRow()
                    }

                    // Việc cần làm trước: đơn gấp ngay dưới số liệu chính.
                    urgentHeader.plainRow(top: 6)

                    if tiktokClaims > 0 {
                        Button {
                            Haptics.tap()
                            router.openOrders(filter: .needClaim)
                        } label: {
                            HStack(spacing: 10) {
                                IconTile(systemName: "exclamationmark.bubble.fill", color: Theme.danger, size: 26, cornerRadius: 8)
                                Text("\(tiktokClaims) đơn TikTok chưa về, cần khiếu nại")
                                    .font(Theme.Typography.secondaryBold)
                                    .foregroundColor(.primary)
                                Spacer(minLength: 4)
                                Image(systemName: "chevron.right").font(.caption.bold()).foregroundStyle(.secondary)
                            }
                            .card(padding: Theme.cardPadding, radius: Theme.cardRadius)
                        }
                        .buttonStyle(.plain)
                        .plainRow(top: 2)
                    }

                    if summary.urgentOrders.isEmpty {
                        urgentEmptyCard.plainRow(top: 2)
                    } else {
                        ForEach(summary.urgentOrders) { item in
                            urgentRow(item)
                                .plainRow(top: 3, bottom: 3)
                                .swipeActions(edge: .leading, allowsFullSwipe: true) {
                                    Button {
                                        Haptics.tap()
                                        selectedRow = item.row
                                    } label: {
                                        Label("Ghi chú", systemImage: "note.text")
                                    }
                                    .tint(Theme.info)
                                }
                                .swipeActions(edge: .trailing, allowsFullSwipe: true) {
                                    Button {
                                        Haptics.medium()
                                        engine.sendOrderNote(item.row, note: item.row.wr, watch: !item.row.wl)
                                    } label: {
                                        Label(item.row.wl ? "Bỏ theo dõi" : "Theo dõi", systemImage: item.row.wl ? "star.slash" : "star.fill")
                                    }
                                    .tint(Theme.warning)
                                }
                        }
                    }

                    // Các thẻ thống kê gập lại cho màn đầu gọn; bấm để mở.
                    Button {
                        Haptics.tap()
                        withAnimation(.easeOut(duration: 0.2)) { showMore.toggle() }
                    } label: {
                        HStack {
                            Text(showMore ? "Ẩn bớt thống kê" : "Xem thêm thống kê")
                                .font(Theme.Typography.primaryBold)
                            Spacer()
                            Image(systemName: showMore ? "chevron.up" : "chevron.down")
                                .font(.footnote.weight(.semibold))
                        }
                        .foregroundColor(Theme.accent)
                        .padding(.horizontal, 14)
                        .frame(minHeight: Theme.minTapTarget + 4)
                        .background(Theme.accentSoft)
                        .clipShape(RoundedRectangle(cornerRadius: Theme.cardRadius))
                    }
                    .buttonStyle(.plain)
                    .plainRow(top: 8)

                    if showMore {
                        topProductsCard.plainRow()
                        returnWatchCard.plainRow()
                        complaintsCard.plainRow()
                        platformsCard.plainRow()
                        if summary.has7DayData {
                            last7DaysCard.plainRow()
                        }
                        statsShortcutCard.plainRow(bottom: 16)
                    }
                }
            }
            .listStyle(.plain)
            .scrollContentBackground(.hidden)
            .background(Theme.pageBackground.ignoresSafeArea())
            .refreshable {
                guard !store.isDemoMode else { return }
                Haptics.tap()
                engine.requestSnapshot()
                try? await Task.sleep(nanoseconds: 1_500_000_000)
            }
            .navigationTitle("")
            .navigationBarTitleDisplayMode(.inline)
            .toolbar {
                ToolbarItem(placement: .navigationBarLeading) {
                    Text(greetingLine)
                        .font(Theme.Typography.secondaryBold)
                        .foregroundColor(.primary)
                        .lineLimit(1)
                        .minimumScaleFactor(0.75)
                        .fixedSize()   // 02/12: thanh tiêu đề co chữ thành "Chào..." -> giữ đủ câu chào
                }

                ToolbarItemGroup(placement: .navigationBarTrailing) {

                    if !store.isDemoMode {
                        Button {
                            Haptics.tap()
                            Task { await engine.cloud.syncNow() }
                        } label: {
                            Image(systemName: "arrow.clockwise")
                                .font(.subheadline.weight(.semibold))
                        }
                        .accessibilityLabel("Đồng bộ lại từ cloud")
                    }

                    Button {
                        Haptics.tap()
                        router.showNotifications = true
                    } label: {
                        Image(systemName: store.alertCount > 0 ? "bell.badge.fill" : "bell")
                            .font(.subheadline.weight(.semibold))
                            .foregroundColor(store.alertCount > 0 ? Theme.accent : .primary)
                    }
                    .accessibilityLabel("Thông báo (\(store.alertCount))")
                }
                AIToolbarButton()
            }
            .navigationDestination(isPresented: $router.showNotifications) {
                NotificationsView()
            }
            .navigationDestination(isPresented: $showAllProductStats) {
                ProductStatsView(initialDateRange: productDateRange)
            }
            .navigationDestination(isPresented: $showSelectedProductStat) {
                if let stat = selectedProductStat {
                    ProductStatDetailView(stat: stat, sourceRows: productFilteredRows)
                }
            }
            .sheet(item: $selectedRow) { DetailView(row: $0) }
            .onAppear { if summary == DashboardSummary(), let s = store.launchSummary { summary = s } }
            .task(id: recomputeToken) {
                // chuyển tab về mà dữ liệu y nguyên thì không tính lại
                let tk = recomputeToken
                if stamp.token == tk { return }
                await runRecompute()
                if !Task.isCancelled { stamp.token = tk }
            }
        }
        .sheet(item: $router.openRow) { DetailView(row: $0) }
    }

    // MARK: - 1. Khối Hero gọn (vòng 84pt + quá hạn / sắp hạn bên phải)
    private var heroCard: some View {
        let st = connectionStatus
        let ringSize: CGFloat = 84
        return HStack(spacing: 14) {
            Button {
                Haptics.tap()
                router.openOrders(filter: .received)
            } label: {
                ZStack {
                    Circle()
                        .stroke(Theme.accent.opacity(scheme == .dark ? 0.22 : 0.16), lineWidth: 8)
                    Circle()
                        .trim(from: 0, to: CGFloat(max(summary.todayProgress, summary.receivedTodayCount > 0 ? 0.05 : 0)))
                        .stroke(
                            LinearGradient(
                                colors: [Theme.accent, Theme.warning],
                                startPoint: .topLeading,
                                endPoint: .bottomTrailing
                            ),
                            style: StrokeStyle(lineWidth: 8, lineCap: .round)
                        )
                        .rotationEffect(.degrees(-90))

                    VStack(spacing: 0) {
                        AnimatedCounter(
                            value: summary.receivedTodayCount,
                            font: Theme.Typography.heroNumber,
                            color: .primary
                        )
                        Text("/ \(summary.todayTargetCount)")
                            .font(.system(.caption2, design: .rounded).bold())
                            .foregroundStyle(.secondary)
                    }
                }
                .frame(width: ringSize, height: ringSize)
            }
            .buttonStyle(.plain)
            .accessibilityLabel("Đã nhận \(summary.receivedTodayCount) trên \(summary.todayTargetCount) đơn hôm nay")

            VStack(alignment: .leading, spacing: 6) {
                HStack(spacing: 6) {
                    Text("Tiến độ hôm nay")
                        .font(Theme.Typography.sectionTitle)
                        .foregroundColor(.primary)
                        .lineLimit(1)
                    Spacer(minLength: 4)
                    HStack(spacing: 4) {
                        Circle().fill(st.color).frame(width: 6, height: 6)
                        Text(st.text)
                            .font(Theme.Typography.microBold)
                            .foregroundColor(st.color)
                    }
                    .padding(.horizontal, 7)
                    .padding(.vertical, 2.5)
                    .background(st.color.opacity(0.14))
                    .clipShape(Capsule())
                }

                heroSubMetric(
                    title: "Quá hạn",
                    value: summary.overdueCount,
                    color: Theme.danger
                ) {
                    router.openOrders(filter: .overdue)
                }

                heroSubMetric(
                    title: "Sắp đến hạn",
                    value: summary.soonCount,
                    color: Theme.warning
                ) {
                    router.openOrders(filter: .soon)
                }
            }
            .frame(maxWidth: .infinity, alignment: .leading)
        }
        .padding(Theme.cardPadding)
        .background {
            RoundedRectangle(cornerRadius: Theme.cardRadius, style: .continuous)
                .fill(Theme.cardBackground)
                .overlay(
                    RoundedRectangle(cornerRadius: Theme.cardRadius, style: .continuous)
                        .fill(
                            LinearGradient(
                                colors: [
                                    Theme.accent.opacity(scheme == .dark ? 0.20 : 0.12),
                                    Theme.accent.opacity(scheme == .dark ? 0.03 : 0.01)
                                ],
                                startPoint: .topLeading,
                                endPoint: .bottomTrailing
                            )
                        )
                )
        }
        .clipShape(RoundedRectangle(cornerRadius: Theme.cardRadius, style: .continuous))
        .overlay(
            RoundedRectangle(cornerRadius: Theme.cardRadius, style: .continuous)
                .stroke(Theme.accent.opacity(scheme == .dark ? 0.28 : 0.18), lineWidth: 0.8)
        )
    }

    private func heroSubMetric(title: String, value: Int, color: Color, action: @escaping () -> Void) -> some View {
        Button {
            Haptics.tap()
            action()
        } label: {
            HStack(spacing: 6) {
                Circle()
                    .fill(color)
                    .frame(width: 7, height: 7)
                Text(title)
                    .font(Theme.Typography.secondary)
                    .foregroundColor(.primary)
                Spacer(minLength: 4)
                AnimatedCounter(
                    value: value,
                    font: Theme.Typography.metricNumber,
                    color: value > 0 ? color : .secondary
                )
            }
            .padding(.horizontal, 10)
            .padding(.vertical, 5)
            .frame(minHeight: 32)
            .background(Theme.subtleFill)
            .clipShape(RoundedRectangle(cornerRadius: Theme.smallRadius, style: .continuous))
        }
        .buttonStyle(.plain)
    }

    // MARK: - 2. Dải 4 số liệu ngang gọn (Chờ về / Nhận hôm nay / Quá hạn / Sắp hạn)
    private var metricsStrip: some View {
        HStack(spacing: 0) {
            stripMetricCell("Chờ về", summary.pendingCount, Theme.accent) {
                router.openOrders(filter: .pending)
            }
            Divider().frame(height: 28)
            stripMetricCell("Nhận hôm nay", summary.receivedTodayCount, Theme.success) {
                router.openOrders(filter: .received)
            }
            Divider().frame(height: 28)
            stripMetricCell("Quá hạn", summary.overdueCount, Theme.danger) {
                router.openOrders(filter: .overdue)
            }
            Divider().frame(height: 28)
            stripMetricCell("Sắp hạn", summary.soonCount, Theme.warning) {
                router.openOrders(filter: .soon)
            }
        }
        .card(padding: 8, radius: Theme.cardRadius)
    }

    private func stripMetricCell(_ title: String, _ value: Int, _ color: Color, action: @escaping () -> Void) -> some View {
        Button {
            Haptics.tap()
            action()
        } label: {
            VStack(spacing: 2) {
                AnimatedCounter(
                    value: value,
                    font: Theme.Typography.metricNumber,
                    color: value > 0 ? color : .secondary
                )
                Text(title)
                    .font(Theme.Typography.micro)
                    .foregroundStyle(.secondary)
                    .multilineTextAlignment(.center)
                    .lineLimit(2)
                    .minimumScaleFactor(0.75)
            }
            .frame(maxWidth: .infinity, minHeight: Theme.minTapTarget)
            .contentShape(Rectangle())
        }
        .buttonStyle(.plain)
    }

    // MARK: - 3. Sản phẩm hoàn nhiều nhất (xếp dọc gọn, luôn hiển thị, không ẩn khi trống)
    private var topProductsCard: some View {
        let top3 = Array(productStats.products.prefix(3))
        return VStack(alignment: .leading, spacing: 8) {
            HStack(spacing: 8) {
                SectionTitleRow(
                    title: "Sản phẩm hoàn nhiều nhất",
                    icon: "tshirt.fill",
                    iconColor: Theme.accent
                )
                Button {
                    Haptics.tap()
                    showAllProductStats = true
                } label: {
                    HStack(spacing: 3) {
                        Text("Xem tất cả")
                            .font(Theme.Typography.microBold)
                        Image(systemName: "chevron.right")
                            .font(.system(size: 9, weight: .bold))
                    }
                    .foregroundColor(Theme.accent)
                    .padding(.horizontal, 8)
                    .padding(.vertical, 4)
                    .background(Theme.accent.opacity(0.14))
                    .clipShape(Capsule())
                }
                .buttonStyle(.plain)
            }

            if store.hasData && hasProductDates {
                ScrollView(.horizontal, showsIndicators: false) {
                    HStack(spacing: 5) {
                        ForEach(Self.homeProductRanges) { range in
                            let on = productDateRange == range
                            Button {
                                Haptics.tap()
                                productDateRange = range
                            } label: {
                                Text(range.rawValue)
                                    .font(on ? Theme.Typography.microBold : Theme.Typography.micro.weight(.semibold))
                                    .padding(.horizontal, 9)
                                    .padding(.vertical, 4)
                                    .background(on ? Theme.accent : Theme.subtleFill)
                                    .foregroundColor(on ? .white : .secondary)
                                    .clipShape(Capsule())
                            }
                            .buttonStyle(.plain)
                        }
                    }
                }
            }

            if !store.hasData {
                VStack(alignment: .leading, spacing: 8) {
                    Text("Chưa có dữ liệu sản phẩm")
                        .font(Theme.Typography.caption)
                        .foregroundStyle(.secondary)
                        .fixedSize(horizontal: false, vertical: true)

                }
            } else if top3.isEmpty {
                HStack(spacing: 8) {
                    Text("Chưa có sản phẩm hoàn trong khoảng này")
                        .font(Theme.Typography.caption)
                        .foregroundStyle(.secondary)
                    Spacer(minLength: 4)
                    if productDateRange != .all {
                        Button("Tất cả") {
                            Haptics.tap()
                            productDateRange = .all
                        }
                        .font(Theme.Typography.microBold)
                        .foregroundColor(Theme.accent)
                        .buttonStyle(.plain)
                    }
                }
            } else {
                Text("\(ProductMetrics.rangeSummaryText(for: productStats)) · Theo ngày hoàn")
                    .font(Theme.Typography.micro)
                    .foregroundStyle(.secondary)
                    .lineLimit(1)

                VStack(spacing: 6) {
                    ForEach(Array(top3.enumerated()), id: \.element.id) { idx, item in
                        let rank = idx + 1
                        let barColor: Color = rank == 1 ? Theme.accent : (rank == 2 ? Theme.warning : Theme.teal)
                        let pct = Int((item.share * 100).rounded())

                        Button {
                            Haptics.tap()
                            selectedProductStat = item
                            showSelectedProductStat = true
                        } label: {
                            HStack(spacing: 8) {
                                Text("\(rank)")
                                    .font(.system(size: 11, weight: .bold, design: .rounded))
                                    .foregroundColor(.white)
                                    .frame(width: 18, height: 18)
                                    .background(barColor)
                                    .clipShape(RoundedRectangle(cornerRadius: 5, style: .continuous))

                                VStack(alignment: .leading, spacing: 1) {
                                    Text(item.name)
                                        .font(Theme.Typography.secondaryBold)
                                        .foregroundColor(.primary)
                                        .lineLimit(1)
                                    if item.premiumUnits > 0 {
                                        Text("Premium \(item.premiumUnits) • Thường \(item.standardUnits)")
                                            .font(Theme.Typography.micro)
                                            .foregroundColor(Theme.warning)
                                            .monospacedDigit()
                                            .lineLimit(1)
                                    }
                                }

                                Spacer(minLength: 4)

                                Text("\(item.units) cái")
                                    .font(.system(.caption, design: .rounded).bold())
                                    .foregroundColor(.primary)
                                    .monospacedDigit()
                                Text("(\(pct)%)")
                                    .font(Theme.Typography.micro)
                                    .foregroundStyle(.secondary)
                                    .monospacedDigit()
                            }
                            .frame(minHeight: 28)
                            .contentShape(Rectangle())
                        }
                        .buttonStyle(.plain)
                    }
                }
            }
        }
        .card(padding: Theme.cardPadding, radius: Theme.cardRadius)
    }

    // MARK: - 4. Hàng hoàn về (thẻ dọc gọn <= 120pt)
    private var returnWatchCard: some View {
        let rw = summary.returnWatch
        let total = max(1, rw.total)
        // NavigationLink trong List tự thêm mũi tên ngoài thẻ + làm thẻ hẹp lại: dùng link ẩn phía sau.
        return ZStack {
            NavigationLink { ReturnWatchView() } label: { EmptyView() }.opacity(0)
            VStack(alignment: .leading, spacing: 8) {
                HStack(spacing: 8) {
                    SectionTitleRow(
                        title: "Hàng hoàn về",
                        icon: "arrow.uturn.backward",
                        iconColor: Theme.teal,
                        subtitle: "\(rw.active) đang về"
                    )
                    Image(systemName: "chevron.right")
                        .font(.caption2.bold())
                        .foregroundStyle(.tertiary)
                }

                GeometryReader { geo in
                    let w = max(0, geo.size.width)
                    HStack(spacing: 2) {
                        if rw.total == 0 || w <= 0 {
                            Capsule().fill(Color.gray.opacity(0.2))
                        } else {
                            if rw.stage1 > 0 {
                                Rectangle().fill(Theme.info).frame(width: min(w, max(6, w * CGFloat(rw.stage1) / CGFloat(total))))
                            }
                            if rw.stage2 > 0 {
                                Rectangle().fill(Theme.teal).frame(width: min(w, max(6, w * CGFloat(rw.stage2) / CGFloat(total))))
                            }
                            if rw.stage3 > 0 {
                                Rectangle().fill(Theme.warning).frame(width: min(w, max(6, w * CGFloat(rw.stage3) / CGFloat(total))))
                            }
                            if rw.stage4 > 0 {
                                Rectangle().fill(Theme.success).frame(width: min(w, max(6, w * CGFloat(rw.stage4) / CGFloat(total))))
                            }
                        }
                    }
                    .clipShape(Capsule())
                }
                .frame(height: 7)

                HStack(spacing: 6) {
                    stageMini("Đồng ý", rw.stage1, Theme.info)
                    stageMini("Đang về", rw.stage2, Theme.teal)
                    stageMini("Về shop", rw.stage3, Theme.warning)
                    stageMini("Nhận kho", rw.stage4, Theme.success)
                }
            }
            .card(padding: Theme.cardPadding, radius: Theme.cardRadius)
        }
    }

    // MARK: - Khiếu nại gần nhất (chủ dự án 27/11/2026): 3 đơn mới nhất, bấm để xem chi tiết; nút mở bảng Khiếu nại
    private var complaintsCard: some View {
        let recent = recentComplaints
        let processing = processingComplaints
        return VStack(alignment: .leading, spacing: 8) {
            HStack(spacing: 8) {
                SectionTitleRow(
                    title: "Khiếu nại gần nhất",
                    icon: "exclamationmark.bubble.fill",
                    iconColor: Theme.purple,
                    subtitle: processing > 0 ? "\(processing) đang xử lý" : nil
                )
                Button("Mở bảng") {
                    Haptics.tap()
                    router.openOrders(filter: .complaint)
                }
                .font(Theme.Typography.captionBold)
                .foregroundColor(Theme.purple)
                .buttonStyle(.plain)
            }
            if recent.isEmpty {
                Text("Chưa có đơn khiếu nại. Mở một đơn → Khiếu nại (cần ghi lý do).")
                    .font(Theme.Typography.caption)
                    .foregroundStyle(.secondary)
            } else {
                ForEach(recent) { r in
                    Button {
                        Haptics.tap()
                        selectedRow = r
                    } label: {
                        HStack(spacing: 8) {
                            VStack(alignment: .leading, spacing: 2) {
                                HStack(spacing: 5) {
                                    PlatformBadge(platform: r.p)
                                    Text(r.c.isEmpty ? r.o : r.c)
                                        .font(Theme.Typography.code)
                                        .foregroundColor(.primary)
                                        .lineLimit(1)
                                }
                                let last = CloudOps.lastComplaintLine(r.knn)
                                Text(last.isEmpty ? (r.n.isEmpty ? "Chưa có lý do" : r.n) : last)
                                    .font(Theme.Typography.caption)
                                    .foregroundStyle(.secondary)
                                    .lineLimit(1)
                            }
                            Spacer(minLength: 4)
                            StatusPill(text: r.kn, color: Theme.complaintColor(r.kn))
                            Image(systemName: "chevron.right")
                                .font(.caption2.bold())
                                .foregroundStyle(.tertiary)
                        }
                        .frame(minHeight: Theme.minTapTarget)
                        .contentShape(Rectangle())
                    }
                    .buttonStyle(.plain)
                }
            }
        }
        .card(padding: Theme.cardPadding, radius: Theme.cardRadius)
    }

    private func stageMini(_ title: String, _ count: Int, _ color: Color) -> some View {
        HStack(spacing: 4) {
            Text("\(count)")
                .font(.system(size: 14, weight: .bold, design: .rounded))
                .foregroundColor(count > 0 ? color : .secondary)
                .monospacedDigit()
            Text(title)
                .font(Theme.Typography.micro)
                .foregroundStyle(.secondary)
                .lineLimit(1)
                .minimumScaleFactor(0.75)
        }
        .frame(maxWidth: .infinity, alignment: .leading)
    }

    // MARK: - 5. Cần xử lý ngay (tối đa 3 đơn gọn, giữ vuốt Ghi chú / Theo dõi)
    private var urgentHeader: some View {
        HStack {
            SectionTitleRow(
                title: "Cần xử lý ngay",
                icon: "flame.fill",
                iconColor: Theme.danger
            )
            if !summary.urgentOrders.isEmpty {
                Button("Xem hết") {
                    Haptics.tap()
                    router.openOrders(filter: summary.overdueCount > 0 ? .overdue : .soon)
                }
                .font(Theme.Typography.captionBold)
                .foregroundColor(Theme.accent)
                .buttonStyle(.plain)
            }
        }
    }

    private var urgentEmptyCard: some View {
        HStack(spacing: 10) {
            IconTile(systemName: "checkmark", color: Theme.success, size: 26, cornerRadius: 8)
            Text("Không có đơn quá hạn hay sắp đến hạn")
                .font(Theme.Typography.secondary)
                .foregroundStyle(.secondary)
            Spacer()
        }
        .card(padding: Theme.cardPadding, radius: Theme.cardRadius)
    }

    private func urgentRow(_ item: UrgentOrder) -> some View {
        let r = item.row
        let tint: Color = item.level == .overdue ? Theme.danger : Theme.warning
        return Button {
            Haptics.tap()
            selectedRow = r
        } label: {
            HStack(spacing: 10) {
                RoundedRectangle(cornerRadius: 2, style: .continuous)
                    .fill(tint)
                    .frame(width: 3.5)
                    .padding(.vertical, 2)

                VStack(alignment: .leading, spacing: 2) {
                    HStack(spacing: 5) {
                        PlatformBadge(platform: r.p)
                        Text(r.c)
                            .font(Theme.Typography.code)
                            .foregroundColor(.primary)
                            .lineLimit(1)
                        if r.wl {
                            Image(systemName: "star.fill")
                                .font(.system(size: 10))
                                .foregroundColor(Theme.warning)
                        }
                    }
                    if !r.n.isEmpty {
                        Text(r.n)
                            .font(Theme.Typography.caption)
                            .foregroundStyle(.secondary)
                            .lineLimit(1)
                    }
                }

                Spacer(minLength: 4)

                Text(item.deadlineText)
                    .font(Theme.Typography.microBold)
                    .foregroundColor(tint)
                    .multilineTextAlignment(.trailing)
                    .lineLimit(2)
            }
            .frame(minHeight: Theme.minTapTarget)
            .card(padding: 10, radius: Theme.cardRadius)
        }
        .buttonStyle(.plain)
    }

    // MARK: - 6. Theo sàn (thẻ dọc gọn <= 120pt + lối tắt Hoàn một phần)
    private var platformsCard: some View {
        VStack(alignment: .leading, spacing: 8) {
            HStack(spacing: 8) {
                SectionTitleRow(
                    title: "Theo sàn",
                    icon: "storefront.fill",
                    iconColor: Theme.accent
                )
                if summary.partialReturnCount > 0 {
                    Button {
                        Haptics.tap()
                        router.openOrders(filter: .any, kind: .partial)
                    } label: {
                        StatusPill(text: "Hoàn 1 phần: \(summary.partialReturnCount)", color: Theme.purple)
                    }
                    .buttonStyle(.plain)
                }
            }

            HStack(spacing: 8) {
                ForEach(summary.platforms.prefix(3)) { plat in
                    let tint = Theme.platformColor(plat.name)
                    Button {
                        Haptics.tap()
                        router.openOrders(filter: .pending, platform: plat.name)
                    } label: {
                        VStack(alignment: .leading, spacing: 3) {
                            HStack(spacing: 4) {
                                Circle().fill(tint).frame(width: 6, height: 6)
                                Text(plat.name)
                                    .font(Theme.Typography.microBold)
                                    .foregroundColor(.primary)
                                    .lineLimit(1)
                            }
                            Text("\(plat.pending)")
                                .font(Theme.Typography.metricNumber)
                                .foregroundColor(.primary)
                                .monospacedDigit()
                            Text(plat.overdue > 0 ? "\(plat.overdue) quá hạn" : "Ổn định")
                                .font(Theme.Typography.micro)
                                .foregroundColor(plat.overdue > 0 ? Theme.danger : .secondary)
                                .lineLimit(1)
                                .minimumScaleFactor(0.8)
                        }
                        .frame(maxWidth: .infinity, alignment: .leading)
                        .padding(8)
                        .background(Theme.subtleFill)
                        .clipShape(RoundedRectangle(cornerRadius: Theme.smallRadius, style: .continuous))
                    }
                    .buttonStyle(.plain)
                }
            }
        }
        .card(padding: Theme.cardPadding, radius: Theme.cardRadius)
    }

    // MARK: - 7. 7 ngày gần nhất (gọn)
    private var last7DaysCard: some View {
        VStack(alignment: .leading, spacing: 8) {
            HStack {
                SectionTitleRow(
                    title: "7 ngày: bị hoàn & nhận kho",
                    icon: "chart.bar.fill",
                    iconColor: Theme.accent
                )
                StatusPill(text: String(format: "Nhận TB %.1f/ngày", summary.average7Days), color: Theme.accent)
            }
            HStack(spacing: 10) {
                Label("Bị hoàn", systemImage: "square.fill").foregroundStyle(Color.orange)
                Label("Nhận về kho", systemImage: "square.fill").foregroundStyle(Color.green)
                Spacer()
            }
            .font(.system(size: 10, weight: .semibold))
            .labelStyle(.titleAndIcon)

            // 02/12/2026: biểu đồ sóng giống bản máy tính đã chốt — 2 đường cong (xanh = nhận kho, cam = bị hoàn),
            // chấm + số từng ngày, điểm nằm giữa cột ngày; hàng dưới "ngày / hoàn · nhận".
            WaveChart7(days: summary.last7Days)
                .frame(height: 132)
        }
        .card(padding: Theme.cardPadding, radius: Theme.cardRadius)
    }

    // MARK: - Cảnh báo lệch số đơn
    private var discrepancyCard: some View {
        HStack(alignment: .top, spacing: 10) {
            IconTile(systemName: "exclamationmark.triangle.fill", color: Theme.warning, size: 26, cornerRadius: 7)
            VStack(alignment: .leading, spacing: 3) {
                Text("Lệch \(summary.discrepancyCount) đơn so với máy tính")
                    .font(Theme.Typography.secondaryBold)
                Text(discrepancyDetail)
                    .font(Theme.Typography.caption)
                    .foregroundStyle(.secondary)
                HStack(spacing: 12) {
                    Button("Tải lại") {
                        Haptics.tap()
                        engine.requestSnapshot()
                    }
                    .font(Theme.Typography.captionBold)
                    .foregroundColor(Theme.accent)
                    .buttonStyle(.plain)

                    Button("Xem đối chiếu") {
                        Haptics.tap()
                        router.tab = NotificationRouter.settingsTab
                    }
                    .font(Theme.Typography.captionBold)
                    .foregroundStyle(.secondary)
                    .buttonStyle(.plain)
                }
            }
            Spacer(minLength: 0)
        }
        .padding(Theme.cardPadding)
        .background(Theme.warning.opacity(0.12))
        .clipShape(RoundedRectangle(cornerRadius: Theme.cardRadius, style: .continuous))
        .overlay(
            RoundedRectangle(cornerRadius: Theme.cardRadius, style: .continuous)
                .stroke(Theme.warning.opacity(0.30), lineWidth: 0.8)
        )
    }

    private var discrepancyDetail: String {
        var parts: [String] = []
        if summary.droppedCount > 0 { parts.append("\(summary.droppedCount) đơn thiếu mã trên PC") }
        if summary.sentMismatchCount > 0 { parts.append("lệch \(summary.sentMismatchCount) đơn với gói gửi") }
        return parts.joined(separator: " · ")
    }

    // MARK: - Trạng thái rỗng kèm nút Xem thử dữ liệu mẫu
    private var emptyStateSection: some View {
        VStack(alignment: .leading, spacing: 12) {
            HStack(spacing: 12) {
                IconTile(systemName: "shippingbox.fill", color: Theme.accent, size: 40, cornerRadius: 11)
                VStack(alignment: .leading, spacing: 2) {
                    Text(engine.cloudActive ? "Đang mở dữ liệu" : "Chưa ghép cloud")
                        .font(Theme.Typography.navTitle)
                    Text(engine.cloudActive ? "Danh sách đơn sẽ hiện sau vài giây." : "Ghép cloud bằng mật khẩu cửa hàng (Cài đặt → Cloud).")
                        .font(Theme.Typography.caption)
                        .foregroundStyle(.secondary)
                }
            }


            if !engine.cloudActive {
                VStack(alignment: .leading, spacing: 6) {
                    stepRow("1", "Vào Cài đặt → Cloud trên iPhone.")
                    stepRow("2", "Nhập mật khẩu cửa hàng và tên máy, bấm Ghép thiết bị.")
                }

                Button {
                    Haptics.tap()
                    router.tab = NotificationRouter.settingsTab
                } label: {
                    Label("Đi tới Cài đặt", systemImage: "gearshape.fill")
                        .font(Theme.Typography.secondaryBold)
                        .frame(maxWidth: .infinity, minHeight: Theme.minTapTarget)
                }
                .buttonStyle(.bordered)
                .tint(Theme.accent)
            } else {
                HStack(spacing: 8) {
                    Button {
                        Haptics.tap()
                        engine.requestSnapshot()
                    } label: {
                        Label("Xin lại danh sách", systemImage: "arrow.clockwise")
                            .font(Theme.Typography.secondaryBold)
                            .frame(maxWidth: .infinity, minHeight: Theme.minTapTarget)
                    }
                    .buttonStyle(.bordered)
                    .tint(Theme.accent)

                    Button {
                        Haptics.tap()
                        router.tab = NotificationRouter.settingsTab
                    } label: {
                        Text("Cài đặt")
                            .font(Theme.Typography.secondaryBold)
                            .frame(minHeight: Theme.minTapTarget)
                            .padding(.horizontal, 12)
                    }
                    .buttonStyle(.bordered)
                }
            }
        }
        .card(padding: Theme.cardPadding, radius: Theme.cardRadius)
    }

    private func stepRow(_ number: String, _ text: String) -> some View {
        HStack(alignment: .top, spacing: 8) {
            Text(number)
                .font(Theme.Typography.microBold)
                .foregroundColor(.white)
                .frame(width: 18, height: 18)
                .background(Theme.accent)
                .clipShape(Circle())
            Text(text)
                .font(Theme.Typography.caption)
                .foregroundStyle(.secondary)
                .fixedSize(horizontal: false, vertical: true)
        }
    }

    // MARK: - Lối tắt thống kê
    private var statsShortcutCard: some View {
        NavigationLink {
            StatsView()
        } label: {
            HStack(spacing: 10) {
                IconTile(systemName: "chart.bar.xaxis", color: Theme.info, size: 30, cornerRadius: 8)
                VStack(alignment: .leading, spacing: 1) {
                    Text("Thống kê chi tiết")
                        .font(Theme.Typography.sectionTitle)
                        .foregroundColor(.primary)
                    Text("Theo ngày, tuần, tháng và so sánh các sàn")
                        .font(Theme.Typography.caption)
                        .foregroundStyle(.secondary)
                }
                Spacer()
                Image(systemName: "chevron.right")
                    .font(.caption.bold())
                    .foregroundStyle(.tertiary)
            }
            .frame(minHeight: Theme.minTapTarget)
            .card(padding: Theme.cardPadding, radius: Theme.cardRadius)
        }
        .buttonStyle(.plain)
    }
}

/// Biểu đồ sóng 7 ngày (theo bản máy tính): x = (i + 0,5)·w/n, y = h − 18 − (h − 40)·v/max.
private struct WaveChart7: View {
    let days: [DailyReceiveCount]
    private let recvColor = Theme.success
    private let retColor = Theme.accent

    var body: some View {
        VStack(spacing: 4) {
            GeometryReader { geo in
                let w = geo.size.width, h = geo.size.height
                let n = max(days.count, 1)
                let maxV = CGFloat(max(1, days.map { max($0.count, $0.returnedCount) }.max() ?? 1))
                let xs = (0..<days.count).map { (CGFloat($0) + 0.5) * w / CGFloat(n) }
                let y: (Int) -> CGFloat = { v in h - 18 - (h - 40) * CGFloat(v) / maxV }
                let recv = zip(xs, days).map { CGPoint(x: $0, y: y($1.count)) }
                let ret = zip(xs, days).map { CGPoint(x: $0, y: y($1.returnedCount)) }
                ZStack(alignment: .topLeading) {
                    area(recv, bottom: h).fill(LinearGradient(colors: [recvColor.opacity(0.30), recvColor.opacity(0.0)], startPoint: .top, endPoint: .bottom))
                    area(ret, bottom: h).fill(LinearGradient(colors: [retColor.opacity(0.26), retColor.opacity(0.0)], startPoint: .top, endPoint: .bottom))
                    curve(recv).stroke(recvColor, style: StrokeStyle(lineWidth: 2, lineCap: .round))
                    curve(ret).stroke(retColor, style: StrokeStyle(lineWidth: 2, lineCap: .round))
                    ForEach(days.indices, id: \.self) { i in
                        let d = days[i]
                        let recvTop = recv[i].y <= ret[i].y          // số của đường cao hơn nằm trên, đường thấp hơn nằm dưới
                        dot(recv[i], recvColor)
                        dot(ret[i], retColor)
                        label("\(d.count)", recvColor, at: recv[i], above: recvTop)
                        label("\(d.returnedCount)", retColor, at: ret[i], above: !recvTop)
                    }
                }
            }
            HStack(spacing: 0) {
                ForEach(days.indices, id: \.self) { i in
                    let d = days[i]
                    VStack(spacing: 0) {
                        Text(d.label).font(.system(size: 10, weight: .bold))
                            .foregroundColor(d.isToday ? Theme.accent : .secondary)
                        (Text("\(d.returnedCount)").foregroundColor(retColor) + Text(" · ").foregroundColor(.secondary) + Text("\(d.count)").foregroundColor(recvColor))
                            .font(.system(size: 9, weight: .semibold, design: .rounded)).monospacedDigit()
                    }
                    .frame(maxWidth: .infinity)
                }
            }
        }
        .drawingGroup(opaque: false)   // vẽ cả biểu đồ một lần, cuộn không vẽ lại từng đường
        .accessibilityElement(children: .ignore)
        .accessibilityLabel(days.map { "\($0.label): hoàn \($0.returnedCount), nhận \($0.count)" }.joined(separator: "; "))
    }

    private func curve(_ pts: [CGPoint]) -> Path {
        Path { p in
            guard let first = pts.first else { return }
            p.move(to: first)
            for i in 1..<max(pts.count, 1) where i < pts.count {
                let a = pts[i - 1], b = pts[i]
                let mx = (a.x + b.x) / 2
                p.addCurve(to: b, control1: CGPoint(x: mx, y: a.y), control2: CGPoint(x: mx, y: b.y))
            }
        }
    }

    private func area(_ pts: [CGPoint], bottom: CGFloat) -> Path {
        var p = curve(pts)
        guard let first = pts.first, let last = pts.last else { return p }
        p.addLine(to: CGPoint(x: last.x, y: bottom))
        p.addLine(to: CGPoint(x: first.x, y: bottom))
        p.closeSubpath()
        return p
    }

    private func dot(_ pt: CGPoint, _ c: Color) -> some View {
        Circle().fill(c).frame(width: 7, height: 7)
            .overlay(Circle().stroke(Theme.cardBackground, lineWidth: 1.5))
            .position(pt)
    }

    private func label(_ t: String, _ c: Color, at pt: CGPoint, above: Bool) -> some View {
        Text(t).font(.system(size: 10, weight: .bold, design: .rounded)).monospacedDigit()
            .foregroundColor(c)
            .position(x: pt.x, y: pt.y + (above ? -11 : 11))
    }
}

private extension View {
    /// Dòng danh sách trong suốt, không kẻ ngăn, lề chuẩn.
    func plainRow(top: CGFloat = 4, bottom: CGFloat = 4) -> some View {
        self.listRowInsets(EdgeInsets(top: top, leading: Theme.screenPadding, bottom: bottom, trailing: Theme.screenPadding))
            .listRowBackground(Color.clear)
            .listRowSeparator(.hidden)
    }
}
