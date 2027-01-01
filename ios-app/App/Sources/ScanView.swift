import SwiftUI
import UIKit
import ScannerCore

struct ScanView: View {
    @EnvironmentObject var engine: SyncEngine
    @EnvironmentObject var router: NotificationRouter
    @Environment(\.scenePhase) private var scenePhase
    /// đã xuống nền: lần quay lại phải bật lại camera kể cả khi trước đó camera đang nghỉ (29/11/2026)
    @State private var wentBackground = false
    /// người dùng tự bấm "Dừng": không tự bật lại
    @State private var userPaused = false
    private let watchdog = Timer.publish(every: 0.3, on: .main, in: .common).autoconnect()
    @Environment(\.accessibilityReduceMotion) private var reduceMotion
    @StateObject private var camera = CameraController()
    @State private var manual = ""
    @State private var zoom: CGFloat = 1
    @State private var detail: ScanItem?
    @State private var orderRow: OrderRow?
    @State private var problemRow: OrderRow?
    /// Đang mở chi tiết đơn / màn báo lỗi: camera quét nghỉ để nhường camera chụp ảnh và không quét nhầm kiện đang mở.
    private var sheetNeedsCamera: Bool { orderRow != nil || problemRow != nil }
    @EnvironmentObject var store: SnapshotStore
    @State private var showBannerCard = false
    @State private var showHistory = false
    @AppStorage("scanGunMode") private var scanGunMode = false   // súng bắn mã Bluetooth (kiểu bàn phím): giữ con trỏ trong ô nhập
    @FocusState private var manualFocused: Bool
    @State private var isVisible = false

    private var connectionStatus: (text: String, color: Color) {
        if engine.isDemoMode {
            return ("Dữ liệu mẫu", Theme.accent)
        }
        if engine.cloudActive {
            return (CloudStatusText.label(engine.cloudState), CloudStatusText.tone(engine.cloudState).color)
        }
        if engine.pcOnline {
            return ("Đã nối PC", Theme.success)
        }
        if engine.channelUp {
            return ("Đang chờ PC", Theme.warning)
        }
        return ("Mất kết nối PC", Theme.danger)
    }

    private var todayScannedCount: Int {
        engine.todayStats(kind: engine.mode).total
    }

    @MainActor
    private func syncCameraLifecycle() {
        if scenePhase != .active { wentBackground = true }
        let shouldRun = isVisible && !sheetNeedsCamera && scenePhase != .background && router.tab == NotificationRouter.scanTab
        // đang chuyển trạng thái (.inactive) sau khi xuống nền: chờ .active mới bật, bật sớm iOS hay từ chối
        if shouldRun && wentBackground && scenePhase != .active { return }
        if shouldRun {
            let back = wentBackground
            wentBackground = false
            userPaused = false   // quay lại màn quét là camera chạy lại: canh gác cũng phải làm việc lại (trước đây bấm Dừng một lần là hết tự cứu camera treo)
            let eng = engine
            let cam = camera
            camera.onCodes = { [weak eng] codes in
                Task { @MainActor in eng?.handleCameraCodes(codes) }
            }
            engine.snapshotProvider = { [weak cam] in cam?.snapshotJPEG() }
            if back && scenePhase == .active && !camera.running {
                camera.start()
            } else if !camera.running && (camera.restReason == nil || camera.restBySystem) {
                camera.start()
            }
            UIApplication.shared.isIdleTimerDisabled = true
        } else if isVisible && router.tab == NotificationRouter.scanTab && scenePhase == .background && !userPaused {
            // 29/11/2026: xuống nền KHÔNG tắt phiên camera — iOS tự tạm dừng và tự chạy lại ngay khi quay về (nhanh hơn bật lại từ đầu)
            UIApplication.shared.isIdleTimerDisabled = false
        } else {
            camera.stop()
            UIApplication.shared.isIdleTimerDisabled = false
        }
    }

    var body: some View {
        NavigationStack {
            GeometryReader { geo in
                let camHeight = max(180, min(280, geo.size.height * 0.36))
                ScrollView {
                    VStack(spacing: Theme.cardSpacing) {
                        topHeader
                        cameraSection(height: camHeight)
                        problemBar
                        if let card = engine.returnCard {
                            ReturnShelfCard(view: card)
                        }
                        if let n = engine.scanProducts {
                            ScanProductCard(notice: n) { engine.scanProducts = nil }
                        }
                        if !camera.lastIgnored.isEmpty {
                            Label("Camera thấy nhưng bỏ qua: \(camera.lastIgnored)", systemImage: "eye.trianglebadge.exclamationmark")
                                .font(Theme.Typography.caption)
                                .foregroundColor(Theme.warning)
                                .lineLimit(2)
                                .frame(maxWidth: .infinity, alignment: .leading)
                        }
                        controlsRow
                        manualInputCard
                        recentSection
                    }
                    .padding(.horizontal, Theme.screenPadding)
                    .padding(.top, 6)
                    .padding(.bottom, 16)
                }
                .scrollDismissesKeyboard(.interactively)
                .background(Theme.pageBackground.ignoresSafeArea())
            }
            .navigationTitle("Quét")
            .navigationBarTitleDisplayMode(.inline)
            .toolbar {
                ToolbarItem(placement: .navigationBarLeading) {
                    Button {
                        Haptics.tap()
                        showHistory = true
                    } label: {
                        Label("Lịch sử", systemImage: "clock.arrow.circlepath")
                    }
                    .accessibilityLabel("Lịch sử quét hàng hoàn")
                }
                ToolbarItem(placement: .navigationBarTrailing) {
                    HStack(spacing: 5) {
                        Circle()
                            .fill(connectionStatus.color)
                            .frame(width: 7, height: 7)
                        Text(connectionStatus.text)
                            .font(Theme.Typography.microBold)
                            .foregroundColor(connectionStatus.color)
                    }
                    .padding(.horizontal, 8)
                    .padding(.vertical, 3)
                    .background(connectionStatus.color.opacity(0.14))
                    .clipShape(Capsule())
                }
                AIToolbarButton()
            }
        }
        .sheet(item: $detail) { ScanDetailView(requestId: $0.requestId) }
        .sheet(item: $engine.productInfoRequest) { ProductInfoSheet(request: $0).environmentObject(engine) }
        .sheet(isPresented: $showHistory) { HistoryView() }
        // 25/12/2026: bỏ viền màu nhấp nháy quanh màn hình sau mỗi lần quét (chủ dự án yêu cầu); kết quả vẫn báo bằng thẻ, tiếng bíp và rung
        .sheet(item: $orderRow) { DetailView(row: $0) }
        .sheet(item: $problemRow) { ProblemSheet(row: $0) }
        .onChange(of: sheetNeedsCamera) { _ in syncCameraLifecycle() }
        .onAppear {
            if engine.mode != .returnScan { engine.mode = .returnScan }
            if scanGunMode { DispatchQueue.main.asyncAfter(deadline: .now() + 0.4) { manualFocused = true } }
            ScanFeedback.prepare()   // tạo sẵn tiếng bíp + cho rung khi camera chạy
            isVisible = true
            syncCameraLifecycle()
        }
        .onDisappear {
            isVisible = false
            camera.stop()
            UIApplication.shared.isIdleTimerDisabled = false
        }
        .onChange(of: scenePhase) { _ in syncCameraLifecycle() }
        // 29/11/2026: canh gác — đang ở màn quét, app đang mở, người dùng không tự dừng mà camera tắt hoặc treo (không có hình) thì tự bật lại
        .onReceive(watchdog) { _ in
            guard isVisible, !sheetNeedsCamera, scenePhase == .active, router.tab == NotificationRouter.scanTab, !userPaused, !camera.denied else { return }
            if camera.restReason != nil && !camera.restBySystem { return }   // nghỉ vì lâu không quét / máy nóng: chờ chạm
            if !camera.running { camera.start() }
            else if camera.isStalled { camera.restart() }
        }
        .onChange(of: router.tab) { _ in syncCameraLifecycle() }
        // camera nghỉ (lâu không quét / máy nóng): cho màn hình tự tắt như thường
        .onChange(of: camera.running) { r in UIApplication.shared.isIdleTimerDisabled = r && isVisible && scenePhase != .background }
        .task(id: engine.banner) {
            guard engine.banner != nil else {
                showBannerCard = false
                return
            }
            if reduceMotion {
                showBannerCard = true
            } else {
                withAnimation(.spring(response: 0.30, dampingFraction: 0.85)) {
                    showBannerCard = true
                }
            }
            try? await Task.sleep(nanoseconds: 4_500_000_000)
            guard !Task.isCancelled else { return }
            if reduceMotion {
                showBannerCard = false
            } else {
                withAnimation(.easeOut(duration: 0.22)) {
                    showBannerCard = false
                }
            }
        }
    }

    // MARK: - Thanh chế độ quét + số đã quét hôm nay
    private var topHeader: some View {
        VStack(spacing: 6) {
            HStack(spacing: 8) {
                // kết quả lượt quét: dòng gọn trên camera, bên trái "Hôm nay" (chỗ chủ dự án vạch ở ảnh 21), không che camera
                if let b = statusBanner {
                    ScanStatusLine(banner: b, icon: bannerIcon(for: b.color))
                } else if engine.pendingCount > 0 && !engine.isDemoMode {
                    StatusPill(text: "Chờ gửi \(engine.pendingCount)", color: Theme.warning)
                }
                Spacer(minLength: 4)
                Text("Hôm nay: \(todayScannedCount) lượt")
                    .font(Theme.Typography.captionBold)
                    .monospacedDigit()
                    .foregroundStyle(.secondary)
                    .lineLimit(1)
                    .fixedSize()   // luôn một hàng, không bị câu kết quả dài ép thành cột dọc (ảnh 29)
            }
            .padding(.horizontal, 2)
        }
    }

    // MARK: - Khung camera gọn (~36% màn để thấy Quét gần đây) + thẻ kết quả trượt từ dưới lên
    private func cameraSection(height: CGFloat) -> some View {
        ZStack(alignment: .bottom) {
            ZStack {
                CameraPreview(controller: camera)

                // nhận được mã: khung hình đứng ~0,2 giây (chủ dự án 26/11/2026) rồi chạy tiếp
                if let still = camera.frozenFrame {
                    GeometryReader { g in
                        Image(uiImage: still)
                            .resizable()
                            .scaledToFill()
                            .frame(width: g.size.width, height: g.size.height)
                            .clipped()
                    }
                    .allowsHitTesting(false)
                    .transition(.identity)
                }


                if engine.cloudLocked {
                    CloudScanLockOverlay()   // T042: mất kết nối cloud = không quét
                }

                if camera.denied {
                    VStack(spacing: 8) {
                        Image(systemName: "camera.fill")
                            .font(.title2)
                            .foregroundColor(Theme.accent)
                        Text("Chưa cho phép camera")
                            .font(Theme.Typography.sectionTitle)
                        Text("Vào Cài đặt iPhone > Quét Hàng Hoàn > bật Camera.")
                            .font(Theme.Typography.caption)
                            .foregroundStyle(.secondary)
                            .multilineTextAlignment(.center)
                        Button("Mở Cài đặt iPhone") {
                            Haptics.tap()
                            if let url = URL(string: UIApplication.openSettingsURLString) {
                                UIApplication.shared.open(url)
                            }
                        }
                        .font(Theme.Typography.captionBold)
                        .buttonStyle(.borderedProminent)
                        .tint(Theme.accent)
                    }
                    .padding(14)
                    .background(.ultraThinMaterial)
                    .clipShape(RoundedRectangle(cornerRadius: Theme.cardRadius, style: .continuous))
                    .padding(12)
                } else if let why = camera.restReason, !camera.running {
                    Button {
                        Haptics.tap()
                        camera.start()
                    } label: {
                        VStack(spacing: 6) {
                            Image(systemName: "pause.circle.fill")
                                .font(.system(size: 36))
                            Text(why)
                                .font(Theme.Typography.captionBold)
                                .multilineTextAlignment(.center)
                            Text("Chạm để quét tiếp")
                                .font(Theme.Typography.microBold)
                                .padding(.horizontal, 12)
                                .padding(.vertical, 5)
                                .background(Color.white.opacity(0.22), in: Capsule())
                        }
                        .foregroundColor(.white)
                        .padding(16)
                        .frame(maxWidth: .infinity, maxHeight: .infinity)
                        .background(Color.black.opacity(0.75))
                    }
                    .buttonStyle(.plain)
                } else {
                    ScanGuide()
                        .stroke(Theme.modeColor(engine.mode).opacity(0.95), style: StrokeStyle(lineWidth: 2.8, lineCap: .round))
                        .padding(18)
                }
            }
            .frame(height: height)
            .background(Color.black)
            .clipShape(RoundedRectangle(cornerRadius: Theme.cardRadius, style: .continuous))
            .overlay(
                RoundedRectangle(cornerRadius: Theme.cardRadius, style: .continuous)
                    .stroke(Theme.modeColor(engine.mode).opacity(0.65), lineWidth: 1.8)
            )
        }
    }

    /// Dòng trạng thái quét: nhãn đang giữ trước camera (kể cả "Đang xử lý"), không thì kết quả gần nhất trong vài giây.
    private var statusBanner: Banner? {
        if let h = heldBanner { return h }
        return showBannerCard ? engine.banner : nil
    }

    /// Kết quả của nhãn đang giữ trước camera (banner đúng mã đó). Chưa có kết quả thì "Đang xử lý".
    private var heldBanner: Banner? {
        let held = Set(camera.heldCodes.map { TrackingCode.clean($0) })
        guard !held.isEmpty else { return nil }
        if let b = engine.banner, held.contains(TrackingCode.clean(b.code)) { return b }
        return Banner(code: held.sorted().first ?? "", text: "Đang xử lý...", color: Theme.info)
    }

    private func resultBottomCard(_ b: Banner) -> some View {
        HStack(spacing: 10) {
            Image(systemName: bannerIcon(for: b.color))
                .font(.system(size: 24, weight: .semibold))
                .foregroundColor(b.color)
                .frame(width: 34, height: 34)
                .background(b.color.opacity(0.16))
                .clipShape(Circle())

            VStack(alignment: .leading, spacing: 2) {
                if !b.code.isEmpty {
                    Text(b.code)
                        .font(Theme.Typography.code)
                        .foregroundColor(.primary)
                        .lineLimit(1)
                }
                Text(b.text)
                    .font(Theme.Typography.secondaryBold)
                    .foregroundColor(b.color)
                    .lineLimit(2)
                if !b.sub.isEmpty {
                    Text(b.sub)
                        .font(Theme.Typography.micro)
                        .foregroundStyle(.secondary)
                        .lineLimit(1)
                }
            }

            Spacer(minLength: 4)

            Button {
                showBannerCard = false
            } label: {
                Image(systemName: "xmark")
                    .font(.caption2.bold())
                    .foregroundStyle(.secondary)
                    .frame(width: 26, height: 26)
                    .background(Color.primary.opacity(0.08))
                    .clipShape(Circle())
            }
            .buttonStyle(.plain)
            .accessibilityLabel("Đóng thông báo kết quả")
        }
        .padding(10)
        .background(.regularMaterial)
        .clipShape(RoundedRectangle(cornerRadius: Theme.cardRadius, style: .continuous))
        .overlay(
            RoundedRectangle(cornerRadius: Theme.cardRadius, style: .continuous)
                .stroke(b.color.opacity(0.45), lineWidth: 1.0)
        )
    }

    private func bannerIcon(for color: Color) -> String {
        if color == Theme.success || color == .green || color == Theme.teal {
            return "checkmark.circle.fill"
        }
        if color == Theme.danger || color == .red {
            return "xmark.octagon.fill"
        }
        return "clock.badge.exclamationmark.fill"
    }

    // MARK: - Hàng nút điều khiển gọn (Đèn, Zoom, Tạm dừng, Dán mã)
    private var controlsRow: some View {
        HStack(spacing: 6) {
            compactControl(
                title: "Đèn",
                icon: camera.torchOn ? "flashlight.on.fill" : "flashlight.off.fill",
                active: camera.torchOn
            ) {
                Haptics.tap()
                camera.setTorch(!camera.torchOn)
            }

            compactControl(
                title: zoom >= 2 ? "2x" : "1x",
                icon: "plus.magnifyingglass",
                active: zoom >= 2
            ) {
                Haptics.tap()
                zoom = zoom >= 2 ? 1 : 2
                camera.setZoom(zoom)
            }

            compactControl(
                title: camera.running ? "Dừng" : "Quét",
                icon: camera.running ? "pause.fill" : "play.fill",
                active: !camera.running
            ) {
                Haptics.tap()
                if camera.running { userPaused = true; camera.stop() } else { userPaused = false; camera.start() }
            }

            VStack(spacing: 2) {
                PasteButton(payloadType: String.self) { texts in
                    let codes = TrackingCode.extractPasteCodes(texts.joined(separator: "\n"))
                    DispatchQueue.main.async {
                        if codes.isEmpty {
                            engine.banner = Banner(code: "", text: "Không thấy mã vận đơn trong nội dung đã sao chép", color: Theme.warning)
                        } else {
                            codes.forEach { engine.submitManual($0, withPhoto: codes.count == 1) }
                        }
                    }
                }
                .labelStyle(.iconOnly)
                .buttonBorderShape(.capsule)
                .tint(Theme.accent)
                .frame(height: 36)

                Text("Dán mã")
                    .font(Theme.Typography.micro)
                    .foregroundStyle(.secondary)
            }
            .frame(maxWidth: .infinity, minHeight: Theme.minTapTarget)
        }
    }

    private func compactControl(title: String, icon: String, active: Bool, action: @escaping () -> Void) -> some View {
        Button(action: action) {
            VStack(spacing: 3) {
                Image(systemName: icon)
                    .font(.system(size: 15, weight: .semibold))
                    .foregroundColor(active ? .white : .primary)
                    .frame(width: 38, height: 36)
                    .background(active ? Theme.accent : Theme.cardBackground)
                    .clipShape(RoundedRectangle(cornerRadius: Theme.smallRadius, style: .continuous))
                    .overlay(
                        RoundedRectangle(cornerRadius: Theme.smallRadius, style: .continuous)
                            .stroke(active ? Color.clear : Color.primary.opacity(0.08), lineWidth: 0.7)
                    )
                Text(title)
                    .font(Theme.Typography.micro)
                    .foregroundStyle(.secondary)
                    .lineLimit(1)
            }
            .frame(maxWidth: .infinity, minHeight: Theme.minTapTarget)
            .contentShape(Rectangle())
        }
        .buttonStyle(.plain)
    }

    // MARK: - Ô nhập tay một dòng gọn
    private var manualInputCard: some View {
        VStack(spacing: 6) {
            HStack(spacing: 6) {
                TextField("Nhập mã vận đơn thủ công...", text: $manual)
                    .textInputAutocapitalization(.characters)
                    .autocorrectionDisabled()
                    .font(.system(.footnote, design: .monospaced))
                    .padding(.horizontal, 10)
                    .frame(minHeight: 38)
                    .background(Theme.subtleFill)
                    .clipShape(RoundedRectangle(cornerRadius: Theme.smallRadius, style: .continuous))
                    .submitLabel(.send)
                    .focused($manualFocused)
                    .onSubmit(sendManual)

                Button {
                    Haptics.tap()
                    scanGunMode.toggle()
                    manualFocused = scanGunMode
                } label: {
                    Image(systemName: scanGunMode ? "dot.radiowaves.left.and.right" : "keyboard")
                        .font(.system(size: 20))
                        .foregroundColor(scanGunMode ? Theme.accent : .secondary)
                        .frame(width: Theme.minTapTarget, height: Theme.minTapTarget)
                }
                .buttonStyle(.plain)
                .accessibilityLabel(scanGunMode ? "Tắt chế độ súng bắn mã" : "Bật chế độ súng bắn mã Bluetooth")

                Button(action: sendManual) {
                    Image(systemName: "arrow.up.circle.fill")
                        .font(.system(size: 28))
                        .foregroundColor(manual.trimmingCharacters(in: .whitespaces).isEmpty ? .secondary : Theme.accent)
                        .frame(width: Theme.minTapTarget, height: Theme.minTapTarget)
                }
                .buttonStyle(.plain)
                .disabled(manual.trimmingCharacters(in: .whitespaces).isEmpty)
                .accessibilityLabel("Gửi mã thủ công")
            }

            if engine.mode != .returnScan {
                TextField("Ghi chú đơn mới (không bắt buộc)", text: $engine.note)
                    .font(Theme.Typography.caption)
                    .padding(.horizontal, 10)
                    .frame(minHeight: 34)
                    .background(Theme.subtleFill)
                    .clipShape(RoundedRectangle(cornerRadius: Theme.smallRadius, style: .continuous))
            }
        }
        .card(padding: 8, radius: Theme.cardRadius)
    }

    // MARK: - Mở kiện thấy có vấn đề (27/12/2026): nút cho kiện vừa quét (kể cả quét lại kiện đã nhận). Kiện bình thường không phải bấm gì.
    @ViewBuilder private var problemBar: some View {
        if engine.cloudActive, let it = engine.items.first(where: { $0.kind == .returnScan }),
           it.status == .success || it.status == .duplicate, Int(Date().timeIntervalSince1970 * 1000) - it.time < 30 * 60_000 {
            Button {
                Haptics.tap()
                if let r = store.orderRow(forScan: it) { problemRow = r }
                else { engine.banner = Banner(code: it.code, text: "Chưa mở được đơn này, thử lại sau vài giây", color: Theme.warning) }
            } label: {
                HStack(spacing: 8) {
                    Image(systemName: "exclamationmark.triangle.fill")
                    Text("Hàng có vấn đề").font(Theme.Typography.secondaryBold)
                    Spacer(minLength: 4)
                    Text("Kiện …" + it.code.suffix(6)).font(.system(.footnote, design: .monospaced)).foregroundStyle(.secondary)
                    Image(systemName: "chevron.right").font(.caption2).foregroundStyle(.tertiary)
                }
                .foregroundColor(Theme.danger)
                .padding(.horizontal, 12)
                .frame(minHeight: Theme.minTapTarget)
                .background(Theme.danger.opacity(0.10), in: RoundedRectangle(cornerRadius: Theme.cardRadius, style: .continuous))
            }
            .buttonStyle(.plain)
            .accessibilityHint("Báo sai hàng, thiếu hàng, rách, bẩn hoặc túi rỗng cho kiện vừa quét")
        }
    }

    // MARK: - Quét gần đây (gọn, không bị che)
    private var recentSection: some View {
        let list = Array(engine.items.filter { $0.kind == engine.mode }.prefix(5))
        return VStack(alignment: .leading, spacing: 6) {
            if !list.isEmpty {
                Text("Quét gần đây")
                    .font(Theme.Typography.captionBold)
                    .foregroundStyle(.secondary)
                    .padding(.horizontal, 2)

                ForEach(list) { it in
                    Button {
                        Haptics.tap()
                        if let r = store.orderRow(forScan: it) { orderRow = r } else { detail = it }
                    } label: {
                        HStack(spacing: 8) {
                            Circle()
                                .fill(scanColor(it))
                                .frame(width: 8, height: 8)
                            VStack(alignment: .leading, spacing: 1) {
                                Text(it.code)
                                    .font(Theme.Typography.code)
                                    .foregroundColor(.primary)
                                    .lineLimit(1)
                                Text(scanLabel(it))
                                    .font(Theme.Typography.microBold)
                                    .foregroundColor(scanColor(it))
                            }
                            Spacer()
                            Text(Date(timeIntervalSince1970: Double(it.time) / 1000).formatted(date: .omitted, time: .shortened))
                                .font(Theme.Typography.micro)
                                .monospacedDigit()
                                .foregroundStyle(.secondary)
                            Image(systemName: "chevron.right")
                                .font(.caption2)
                                .foregroundStyle(.tertiary)
                        }
                        .frame(minHeight: Theme.minTapTarget)
                        .card(padding: 8, radius: Theme.cardRadius)
                    }
                    .buttonStyle(.plain)
                }
            }
        }
    }

    private func sendManual() {
        let v = manual.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !v.isEmpty else { return }
        Haptics.tap()
        engine.submitManual(v)
        manual = ""
        if scanGunMode { manualFocused = true }   // súng bắn liên tục: giữ con trỏ trong ô
    }
}

/// Bốn góc ngắm quét.
struct ScanGuide: Shape {
    func path(in r: CGRect) -> Path {
        var p = Path()
        let l: CGFloat = 24
        let corners: [(CGPoint, CGFloat, CGFloat)] = [
            (CGPoint(x: r.minX, y: r.minY), 1, 1),
            (CGPoint(x: r.maxX, y: r.minY), -1, 1),
            (CGPoint(x: r.minX, y: r.maxY), 1, -1),
            (CGPoint(x: r.maxX, y: r.maxY), -1, -1)
        ]
        for (pt, dx, dy) in corners {
            p.move(to: CGPoint(x: pt.x + dx * l, y: pt.y))
            p.addLine(to: pt)
            p.addLine(to: CGPoint(x: pt.x, y: pt.y + dy * l))
        }
        return p
    }
}


/// Một dòng kết quả quét phía trên camera (chỗ chủ dự án vạch ở ảnh 21): biểu tượng + câu kết quả (màu) + đuôi mã. Không che camera.
private struct ScanStatusLine: View {
    let banner: Banner
    let icon: String

    var body: some View {
        HStack(spacing: 5) {
            Image(systemName: icon)
                .font(.system(size: 13, weight: .bold))
            Text(banner.text)
                .font(Theme.Typography.captionBold)
                .lineLimit(1)
                .truncationMode(.tail)
            if !banner.code.isEmpty {
                Text(String(banner.code.suffix(6)))
                    .font(.system(.caption2, design: .monospaced))
                    .foregroundStyle(.secondary)
                    .lineLimit(1)
            }
        }
        .foregroundColor(banner.color)
        .padding(.horizontal, 8)
        .padding(.vertical, 3)
        .background(banner.color.opacity(0.14), in: Capsule())
        .accessibilityElement(children: .combine)
    }
}

/// Thẻ sản phẩm ngay dưới camera sau lượt quét: tên + phân loại + số lượng. Xanh = vừa nhận, đỏ = quét trùng.
private struct ScanProductCard: View {
    let notice: ScanProductNotice
    let onClose: () -> Void
    private var tint: Color { notice.duplicate ? Theme.danger : Theme.success }

    var body: some View {
        VStack(alignment: .leading, spacing: 6) {
            HStack(spacing: 6) {
                Image(systemName: notice.duplicate ? "exclamationmark.triangle.fill" : "shippingbox.fill")
                Text((notice.duplicate ? "Quét trùng · " : "") + notice.summary.title)
                    .font(Theme.Typography.secondaryBold)
                Spacer(minLength: 4)
                Button(action: onClose) {
                    Image(systemName: "xmark").font(.caption2.bold()).foregroundStyle(.secondary).frame(width: 28, height: 28)
                }
                .buttonStyle(.plain)
                .accessibilityLabel("Đóng thông báo sản phẩm")
            }
            .foregroundColor(tint)
            // Loại đơn: hủy hay hoàn, kèm lý do sàn ghi (nếu có)
            HStack(spacing: 6) {
                Text(notice.summary.kind)
                    .font(Theme.Typography.captionBold)
                    .padding(.horizontal, 8).padding(.vertical, 2)
                    .foregroundColor(notice.summary.cancelled ? Theme.warning : Theme.accent)
                    .background((notice.summary.cancelled ? Theme.warning : Theme.accent).opacity(0.14), in: Capsule())
                if !notice.summary.packed.isEmpty {
                    Text("Đóng gói: " + notice.summary.packed).font(Theme.Typography.caption).foregroundStyle(.secondary).lineLimit(2)
                }
                if !notice.summary.reason.isEmpty {
                    Text(notice.summary.reason).font(Theme.Typography.caption).foregroundStyle(.secondary).lineLimit(2)
                }
            }
            ForEach(Array(notice.summary.lines.enumerated()), id: \.offset) { pair in
                lineRow(pair.element)
            }
            if !notice.summary.knownReturned {
                Text(notice.summary.partialUnknown ? "Đơn này hoàn một phần nhưng sàn không ghi món nào, hãy xem hàng thực tế." : "Sàn không ghi số hoàn từng sản phẩm, đây là số trong kiện.")
                    .font(Theme.Typography.micro).foregroundStyle(.secondary)
            }
        }
        .padding(10)
        .background(tint.opacity(0.10), in: RoundedRectangle(cornerRadius: Theme.cardRadius, style: .continuous))
        .overlay(RoundedRectangle(cornerRadius: Theme.cardRadius, style: .continuous).stroke(tint.opacity(0.45), lineWidth: 1))
    }

    private func lineRow(_ l: ScanProductSummary.Line) -> some View {
        HStack(alignment: .top, spacing: 8) {
            VStack(alignment: .leading, spacing: 1) {
                Text(l.name).font(Theme.Typography.secondaryBold).foregroundColor(.primary).lineLimit(2)
                if !l.variant.isEmpty {
                    Text(l.variant).font(Theme.Typography.caption).foregroundStyle(.secondary).lineLimit(1)
                }
            }
            Spacer(minLength: 4)
            Text("×\(l.qty)").font(.system(size: 20, weight: .bold, design: .rounded)).monospacedDigit().foregroundColor(tint)
        }
    }
}
