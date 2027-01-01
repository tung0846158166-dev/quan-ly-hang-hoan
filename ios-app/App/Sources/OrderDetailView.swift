import SwiftUI
import UIKit
import PhotosUI
import ScannerCore

/// Màn Chi tiết đơn hàng thiết kế lại (T033):
/// Hero mã vận đơn + trạng thái/cảnh báo, hàng nút hành động nhanh, thẻ Sản phẩm (tô màu hoàn một phần),
/// Hành trình hàng hoàn 4 chặng, Mã vận đơn & liên quan, Timeline Thời gian, Ghi chú.
struct DetailView: View {
    @State private var showExtra = false
    let row: OrderRow
    @Environment(\.dismiss) private var dismiss
    @Environment(\.colorScheme) private var scheme
    @EnvironmentObject var engine: SyncEngine
    @EnvironmentObject var store: SnapshotStore
    @EnvironmentObject var photoManager: OrderPhotoManager

    @State private var copiedCode: String?
    @State private var siblings: [CloudParcel] = []   // khách gửi một đơn thành nhiều kiện (31/12/2026)
    @State private var siblingRow: OrderRow?
    @State private var showNoteSheet = false
    @State private var itemEdit: ItemEditRequest?
    @State private var shelfBusy = false
    @State private var shelfMessage: String?
    @State private var showProblem = false
    @State private var draftCopied = false
    @State private var savingClaim = false
    @State private var showComplaintNote = false
    @State private var complaintNoteDraft = ""
    @State private var askRemoveComplaint = false
    @State private var complaintTarget = ""          // trạng thái đang chờ nhập lý do
    @State private var complaintReason = ""
    @State private var showComplaintReason = false
    @State private var complaintPickerItems: [PhotosPickerItem] = []   // ảnh chụp màn hình khiếu nại (08/12/2026)
    @State private var isUploadingComplaintPhotos = false
    @State private var showClaimRecorder = false
    @State private var showClaimCamera = false
    @State private var unsentClips: [ReadyVideo] = []   // video quay trong app mà gửi hỏng: giữ lại để gửi lại, khỏi quay lại
    @State private var cloudPhotosReload = 0
    @State private var showStatusSheet = false
    @State private var noteDraft = ""
    @State private var watchDraft = false
    @State private var askDelete = false
    @State private var confirmDelete = false
    @State private var viewerSession: PhotoViewerSession?
    @State private var showCameraPicker = false
    @State private var selectedPickerItem: PhotosPickerItem?
    @State private var photoPendingDelete: OrderPhotoRecord?
    @State private var photoAlertMessage: String?
    @State private var isSavingPhoto = false

    private static let statuses = ["Chưa nhận", "Hàng đã trả", "Không cần nhận", "Bị mất"]

    private var live: OrderRow { store.row(byId: row.id) ?? row }

    private var nowMs: Int { Int(Date().timeIntervalSince1970 * 1000) }

    private var statusChoices: [String] {
        Self.statuses.contains(live.st) || live.st.isEmpty ? Self.statuses : Self.statuses + [live.st]
    }

    private var sourceName: String {
        if live.isArchived { return "Kho lưu trữ" }
        return live.k == "c" ? "Bảng đơn hủy" : "Bảng chính"
    }

    private var navTitle: String {
        live.ty.isEmpty ? "Chi tiết đơn" : live.ty
    }

    private var alertLevel: DeadlineLevel {
        live.pd ? live.alertLevel(now: nowMs) : .unknown
    }

    private var heroTint: Color {
        if live.rv { return Theme.success }
        switch alertLevel {
        case .overdue: return Theme.danger
        case .soon: return Theme.warning
        case .normal: return Theme.accent
        case .unknown: return live.isCancelled ? Theme.danger : Theme.info
        }
    }

    private var statusDisplay: (text: String, color: Color) {
        if live.rv { return ("Đã nhận kho", Theme.success) }
        if live.isCancelled { return ("Đơn hủy", Theme.danger) }
        let st = live.st.trimmingCharacters(in: .whitespacesAndNewlines)
        if st.isEmpty { return (live.pd ? "Chưa nhận" : "Đã xử lý", live.pd ? Theme.info : .secondary) }
        if st == "Bị mất" || st == "Hư hỏng" { return (st, Theme.danger) }
        if st == "Không cần nhận" { return (st, .secondary) }
        if st == "Hàng đã trả" || st == "Đã nhận" { return ("Đã nhận kho", Theme.success) }
        return (st, live.pd ? Theme.info : .secondary)
    }

    private var alertDisplay: (text: String, color: Color, icon: String)? {
        guard live.pd else { return nil }
        let txt = Deadline.text(due: live.due, now: nowMs)
        switch alertLevel {
        case .overdue: return (txt, Theme.danger, "exclamationmark.triangle.fill")
        case .soon: return (txt, Theme.warning, "clock.badge.exclamationmark.fill")
        case .normal: return (live.due > 0 ? txt : "Trong hạn", Theme.success, "checkmark.circle.fill")
        case .unknown: return live.due > 0 ? (txt, .secondary, "clock") : nil
        }
    }

    private var primaryCode: String {
        live.c.isEmpty ? live.o : live.c
    }

    var body: some View {
        NavigationStack {
            ScrollView {
                VStack(spacing: Theme.sectionSpacing) {
                    if store.isDemoMode {
                        demoNoticeBar
                    }

                    if let fb = engine.actionFeedback(for: live) {
                        syncFeedbackBar(fb)
                    }

                    heroCard
                    if live.inReturnWatch {
                        returnJourneyCard
                    }
                    quickActionsBar
                    if engine.cloudActive && live.rv { shelfCard }   // đã nhận: cho vào kệ bất cứ lúc nào (26/12/2026)
                    if engine.cloudActive || !live.df.isEmpty { defectCard }   // bẩn / rách: ngay dưới nút nhanh cho dễ thấy (09/12/2026)
                    productsCard
                    photosCard
                    if engine.cloudActive {
                        CloudPhotosCard(parcelId: live.cloudId)   // T042: ảnh trên cloud (cả ảnh máy khác chụp)
                            .id("\(live.cloudId)-\(cloudPhotosReload)")   // vừa thêm ảnh khiếu nại: tải lại
                    }

                    notesCard
                    complaintCard
                    // Mã liên quan + lịch sử ít dùng: gập lại cho màn chi tiết gọn
                    Button {
                        Haptics.tap()
                        withAnimation(.easeOut(duration: 0.2)) { showExtra.toggle() }
                    } label: {
                        HStack {
                            Text(showExtra ? "Ẩn mã liên quan & lịch sử" : "Xem mã liên quan & lịch sử")
                                .font(Theme.Typography.primaryBold)
                            Spacer()
                            Image(systemName: showExtra ? "chevron.up" : "chevron.down")
                                .font(.footnote.weight(.semibold))
                        }
                        .foregroundColor(Theme.accent)
                        .padding(.horizontal, 14)
                        .frame(minHeight: Theme.minTapTarget + 4)
                        .background(Theme.accentSoft)
                        .clipShape(RoundedRectangle(cornerRadius: Theme.cardRadius))
                    }
                    .buttonStyle(.plain)
                    if showExtra {
                        relatedCodesCard
                        timelineCard
                    }
                }
                .padding(.horizontal, Theme.screenPadding)
                .padding(.top, 8)
                .padding(.bottom, 20)
            }
            .background(Theme.pageBackground.ignoresSafeArea())
            .navigationTitle(navTitle)
            .navigationBarTitleDisplayMode(.inline)
            .toolbar {
                ToolbarItem(placement: .navigationBarTrailing) {
                    Button("Đóng") {
                        Haptics.tap()
                        dismiss()
                    }
                    .font(.subheadline.bold())
                }
            }
            .task(id: live) { siblings = engine.siblingParcels(id: live.cloudId) }
            .sheet(item: $siblingRow) { DetailView(row: $0) }
            .sheet(item: $itemEdit) { ItemEditSheet(request: $0).environmentObject(engine) }
            .sheet(isPresented: $showNoteSheet) {
                noteEditorSheet
            }
            .sheet(isPresented: $showStatusSheet) {
                statusPickerSheet
            }
            .sheet(isPresented: $showProblem, onDismiss: { cloudPhotosReload += 1 }) { ProblemSheet(row: live) }
            .sheet(isPresented: $showCameraPicker) {
                CameraPhotoPicker { img in
                    Task {
                        await handleAddedCameraImage(img)
                    }
                }
            }
            .fullScreenCover(item: $viewerSession) { session in
                ZoomablePhotoViewer(
                    items: session.items,
                    initialIndex: session.initialIndex
                ) { deletedId in
                    _ = photoManager.deletePhoto(id: deletedId)
                }
            }
            .onChange(of: complaintPickerItems) { items in
                guard !items.isEmpty else { return }
                complaintPickerItems = []
                Task {
                    await uploadComplaintVideos(items.filter { $0.isMovie })
                    let pictures = items.filter { !$0.isMovie }
                    guard !pictures.isEmpty else { return }
                    var imgs: [UIImage] = []
                    for it in pictures { if let d = try? await it.loadTransferable(type: Data.self), let im = UIImage(data: d) { imgs.append(im) } }
                    await uploadComplaint(imgs)
                }
            }
            .onChange(of: selectedPickerItem) { newItem in
                guard let pickerItem = newItem else { return }
                selectedPickerItem = nil
                Task {
                    await handleSelectedLibraryItem(pickerItem)
                }
            }
            .alert("Xóa ảnh này?", isPresented: Binding(
                get: { photoPendingDelete != nil },
                set: { if !$0 { photoPendingDelete = nil } }
            )) {
                Button("Hủy", role: .cancel) { photoPendingDelete = nil }
                Button("Xóa ảnh", role: .destructive) {
                    if let target = photoPendingDelete {
                        Haptics.medium()
                        _ = photoManager.deletePhoto(id: target.id)
                    }
                    photoPendingDelete = nil
                }
            } message: {
                Text("Ảnh sẽ bị xóa khỏi điện thoại và không thể khôi phục.")
            }
            .alert("Thông báo ảnh", isPresented: Binding(
                get: { photoAlertMessage != nil },
                set: { if !$0 { photoAlertMessage = nil } }
            )) {
                Button("Đã hiểu", role: .cancel) { photoAlertMessage = nil }
            } message: {
                Text(photoAlertMessage ?? "")
            }
            .confirmationDialog("Xóa đơn này?", isPresented: $askDelete, titleVisibility: .visible) {
                Button("Tiếp tục xóa", role: .destructive) { confirmDelete = true }
            } message: {
                Text(store.isDemoMode ? "Chỉ xóa trên dữ liệu mẫu." : "Đơn vẫn khôi phục được trên máy tính.")
            }
            .alert("Chắc chắn xóa đơn \(live.o.isEmpty ? live.c : live.o)?", isPresented: $confirmDelete) {
                Button("Hủy", role: .cancel) {}
                Button("Xóa", role: .destructive) {
                    Haptics.medium()
                    engine.sendOrderDelete(live)
                    dismiss()
                }
            } message: {
                Text(store.isDemoMode
                     ? "Tắt rồi bật lại dữ liệu mẫu sẽ khôi phục đơn này."
                     : "Đơn sẽ bị gỡ khỏi bảng chính; có thể khôi phục trên máy tính.")
            }
        }
    }

    // MARK: - Dải thông báo chế độ mẫu & đồng bộ PC
    private var demoNoticeBar: some View {
        HStack(spacing: 8) {
            Image(systemName: "sparkles")
                .font(.caption.bold())
                .foregroundColor(Theme.accent)
            Text("Dữ liệu mẫu: thay đổi chỉ áp dụng cục bộ, không gửi lên máy tính.")
                .font(.caption.weight(.medium))
                .foregroundColor(.primary)
            Spacer(minLength: 0)
        }
        .padding(.horizontal, 12)
        .padding(.vertical, 9)
        .background(Theme.accent.opacity(0.12))
        .clipShape(RoundedRectangle(cornerRadius: 12, style: .continuous))
        .overlay(
            RoundedRectangle(cornerRadius: 12, style: .continuous)
                .stroke(Theme.accent.opacity(0.28), lineWidth: 0.7)
        )
    }

    private func syncFeedbackBar(_ fb: OrderActionFeedback) -> some View {
        let color: Color = fb.state == .confirmed ? Theme.success : (fb.state == .failed ? Theme.danger : Theme.warning)
        return HStack(spacing: 10) {
            if fb.state == .pending {
                ProgressView()
                    .scaleEffect(0.85)
                    .tint(color)
            } else {
                Image(systemName: fb.state == .confirmed ? "checkmark.circle.fill" : "exclamationmark.triangle.fill")
                    .font(.subheadline.bold())
                    .foregroundColor(color)
            }
            Text(fb.message)
                .font(.caption.bold())
                .foregroundColor(fb.state == .failed ? Theme.danger : .primary)
                .fixedSize(horizontal: false, vertical: true)
            Spacer(minLength: 0)
        }
        .padding(.horizontal, 12)
        .padding(.vertical, 10)
        .background(color.opacity(0.13))
        .clipShape(RoundedRectangle(cornerRadius: 12, style: .continuous))
        .overlay(
            RoundedRectangle(cornerRadius: 12, style: .continuous)
                .stroke(color.opacity(0.32), lineWidth: 0.8)
        )
    }

    // MARK: - 1. Hero trên cùng
    private var heroCard: some View {
        let st = statusDisplay
        let hasOrderId = !live.o.isEmpty && live.o.uppercased() != primaryCode.uppercased()
        let isCopied = copiedCode == primaryCode

        return VStack(alignment: .leading, spacing: 14) {
            // Huy hiệu sàn + nguồn bảng + đặt trước
            HStack(spacing: 8) {
                heroPlatformBadge(live.p)
                StatusPill(text: sourceName, color: .white)
                if live.pre {
                    StatusPill(text: "Đặt trước", color: Theme.purple)
                }
                if live.wl {
                    Image(systemName: "star.fill")
                        .font(.caption)
                        .foregroundColor(Theme.warning)
                }
                Spacer(minLength: 0)
            }

            // Loại đơn (hủy / hoàn) riêng một dòng để không bị tràn khi tên loại dài
            HStack(spacing: 0) {
                heroKindBadge
                Spacer(minLength: 0)
            }

            // Mã vận đơn RẤT to + nút Sao chép tròn bên cạnh
            HStack(alignment: .center, spacing: 12) {
                VStack(alignment: .leading, spacing: 4) {
                    Text(primaryCode.isEmpty ? "Chưa có mã" : primaryCode)
                        .font(.system(.title2, design: .monospaced).bold())
                        .foregroundColor(.white)
                        .minimumScaleFactor(0.72)
                        .lineLimit(2)
                        .textSelection(.enabled)

                    if hasOrderId {
                        Text("Mã đơn: \(live.o)")
                            .font(.system(.footnote, design: .monospaced).weight(.medium))
                            .foregroundStyle(Color.white.opacity(0.72))
                            .lineLimit(1)
                            .minimumScaleFactor(0.8)
                            .textSelection(.enabled)
                    }
                }

                Spacer(minLength: 4)

                if !primaryCode.isEmpty {
                    Button {
                        copyText(primaryCode)
                    } label: {
                        Image(systemName: isCopied ? "checkmark" : "doc.on.doc")
                            .font(.body.weight(.semibold))
                            .foregroundColor(.white)
                            .frame(width: 44, height: 44)
                            .background(isCopied ? Theme.success : Color.white.opacity(0.16))
                            .clipShape(Circle())
                    }
                    .buttonStyle(.plain)
                    .accessibilityLabel("Sao chép mã vận đơn")
                }
            }

            // Viên thuốc trạng thái lớn + viên thuốc cảnh báo (tự xếp dọc ở Dynamic Type lớn)
            ViewThatFits(in: .horizontal) {
                HStack(spacing: 8) {
                    statusPillAction(st: st)
                    if let alert = alertDisplay { alertPillView(alert) }
                    Spacer(minLength: 0)
                }
                VStack(alignment: .leading, spacing: 6) {
                    statusPillAction(st: st)
                    if let alert = alertDisplay { alertPillView(alert) }
                }
            }

            // 31/12/2026: tiền đã trả khách mà kiện chưa về kho
            // kiện TikTok khách trả đang ở bước nào, khiếu nại được tới lúc nào (chủ dự án duyệt 01/01/2027)
            if case let way = ReturnProgress.describe(live, now: nowMs), !way.text.isEmpty {
                Label(way.text, systemImage: way.urgent ? "exclamationmark.triangle.fill" : "clock.arrow.circlepath")
                    .font(.footnote.bold())
                    .foregroundColor(.white)
                    .padding(way.urgent ? 8 : 0)
                    .background(way.urgent ? Theme.danger : Color.clear, in: RoundedRectangle(cornerRadius: 10, style: .continuous))
                    .fixedSize(horizontal: false, vertical: true)
            }

            if !live.rf.isEmpty && live.pd {
                VStack(alignment: .leading, spacing: 2) {
                    Label("Sàn đã hoàn tiền cho khách", systemImage: "exclamationmark.triangle.fill")
                        .font(.footnote.bold())
                    Text("Hoàn tiền lúc \(live.rf), kho chưa quét nhận kiện này")
                        .font(.caption)
                }
                .foregroundColor(.white)
                .fixedSize(horizontal: false, vertical: true)
            }

            // 30/12/2026: để ngay thẻ đầu; trước đây chỉ nằm trong phần "lịch sử" đang gập nên không ai thấy.
            if let p = engine.cloudParcel(id: live.cloudId), !p.packedBy.isEmpty {
                VStack(alignment: .leading, spacing: 2) {
                    Label("Người đóng gói: \(p.packedBy)", systemImage: "shippingbox.fill")
                        .font(.footnote.bold())
                        .foregroundColor(.white)
                    if !p.packedAt.isEmpty {
                        Text("Đóng gói lúc \(p.packedAt)")
                            .font(.caption)
                            .foregroundStyle(Color.white.opacity(0.85))
                    }
                }
                .fixedSize(horizontal: false, vertical: true)
                .textSelection(.enabled)
            }
        }
        .padding(16)
        .background {
            // 02/12/2026: phần đầu navy giống chi tiết đơn bản máy tính đã chốt; dải màu trạng thái mờ ở góc.
            RoundedRectangle(cornerRadius: Theme.cardRadius, style: .continuous)
                .fill(LinearGradient(colors: [Color(red: 0.094, green: 0.467, blue: 0.949), Color(red: 0.05, green: 0.31, blue: 0.72)],
                                     startPoint: .topLeading, endPoint: .bottomTrailing))
                .overlay(
                    RoundedRectangle(cornerRadius: Theme.cardRadius, style: .continuous)
                        .fill(RadialGradient(colors: [heroTint.opacity(0.35), .clear],
                                             center: .topTrailing, startRadius: 0, endRadius: 220))
                )
        }
        .clipShape(RoundedRectangle(cornerRadius: Theme.cardRadius, style: .continuous))
        .shadow(color: Color(Theme.navyDeep).opacity(scheme == .dark ? 0 : 0.25), radius: 10, y: 4)
    }

    /// Loại đơn rõ ràng ở đầu chi tiết: "Đơn hủy" hay "Đơn hoàn · <loại sàn ghi>" (nền trắng, chữ màu: đọc rõ trên khung xanh).
    private var heroKindBadge: some View {
        let cancelled = live.isCancelled
        let ty = live.ty.trimmingCharacters(in: .whitespacesAndNewlines)
        let text = cancelled ? "Đơn hủy" : (ty.isEmpty ? "Đơn hoàn" : "Đơn hoàn · " + ty)
        return Text(text)
            .font(.caption.bold())
            .lineLimit(1)
            .minimumScaleFactor(0.8)
            .padding(.horizontal, 10)
            .padding(.vertical, 4)
            .background(Color.white)
            .foregroundColor(cancelled ? Theme.warning : Theme.accent)
            .clipShape(Capsule())
            .accessibilityLabel("Loại đơn: \(text)")
    }

    private func heroPlatformBadge(_ raw: String) -> some View {
        let name = DashboardMetrics.normalizedPlatform(raw)
        let bg: Color
        let fg: Color
        switch name {
        case "Shopee":
            bg = Theme.accent
            fg = .white
        case "TikTok":
            bg = Color.white.opacity(0.18)
            fg = .white
        case "Lazada":
            bg = Theme.info
            fg = .white
        default:
            bg = Color.secondary.opacity(0.22)
            fg = .primary
        }
        return Text(name)
            .font(.caption.bold())
            .padding(.horizontal, 10)
            .padding(.vertical, 4)
            .background(bg)
            .foregroundColor(fg)
            .clipShape(Capsule())
    }

    @ViewBuilder
    private func statusPillAction(st: (text: String, color: Color)) -> some View {
        if canEditWatch {   // cả đơn hủy khi dùng cloud (27/12/2026)
            Button {
                Haptics.tap()
                showStatusSheet = true
            } label: {
                largeStatusPill(text: st.text, color: st.color, showChevron: true)
            }
            .buttonStyle(.plain)
            .accessibilityLabel("Đổi trạng thái đơn: \(st.text)")
        } else {
            largeStatusPill(text: st.text, color: st.color, showChevron: false)
        }
    }

    private func alertPillView(_ alert: (text: String, color: Color, icon: String)) -> some View {
        HStack(spacing: 5) {
            Image(systemName: alert.icon)
                .font(.caption.bold())
            Text(alert.text)
                .font(.caption.bold())
                .lineLimit(1)
                .minimumScaleFactor(0.8)
        }
        .padding(.horizontal, 12)
        .padding(.vertical, 7)
        .background(Color.white)
        .foregroundColor(alert.color)
        .clipShape(Capsule())
    }

    private func largeStatusPill(text: String, color: Color, showChevron: Bool) -> some View {
        HStack(spacing: 5) {
            Circle().fill(color).frame(width: 7, height: 7)
            Text(text)
                .font(.caption.bold())
                .lineLimit(1)
            if showChevron {
                Image(systemName: "chevron.down")
                    .font(.caption2.bold())
            }
        }
        .padding(.horizontal, 12)
        .padding(.vertical, 7)
        .background(Color.white.opacity(0.22))
        .foregroundColor(.white)
        .clipShape(Capsule())
    }

    // MARK: - 2. Hàng nút hành động nhanh (biểu tượng tròn có nhãn, >= 44pt)
    /// Theo dõi/ghi chú: bảng chính và đơn hủy (đơn hủy ghi theo mã kiện trên cloud; luồng cũ qua máy tính chỉ nhận bảng chính).
    private var canEditWatch: Bool {
        live.k == "m" || (live.k == "c" && (engine.cloudActive || store.isDemoMode))
    }

    private var quickActionsBar: some View {
        let canEditMain = live.k == "m"
        let canWatch = canEditWatch
        return HStack(spacing: 8) {
            quickActionButton(
                icon: live.rv ? "checkmark.circle.fill" : "shippingbox.and.arrow.backward.fill",
                label: live.rv ? "Trạng thái" : "Đã nhận",
                color: live.rv ? Theme.success : Theme.accent,
                enabled: canWatch   // đơn hủy cũng đánh dấu nhận được ngay tại đây (trước đây nút mờ, phải quay ra bảng Đơn hủy)
            ) {
                Haptics.medium()
                if live.rv {
                    showStatusSheet = true
                } else {
                    engine.sendOrderEdit(live, fields: ["st": "Hàng đã trả"])
                }
            }

            quickActionButton(
                icon: "note.text",
                label: "Ghi chú",
                color: Theme.info,
                enabled: canWatch
            ) {
                Haptics.tap()
                noteDraft = live.wr
                watchDraft = live.wl
                showNoteSheet = true
            }

            quickActionButton(
                icon: live.wl ? "star.fill" : "star",
                label: "Theo dõi",
                color: live.wl ? Theme.warning : .secondary,
                enabled: canWatch
            ) {
                Haptics.medium()
                engine.sendOrderNote(live, note: live.wr, watch: !live.wl)
            }

            quickActionButton(
                icon: copiedCode == primaryCode ? "checkmark" : "doc.on.doc",
                label: copiedCode == primaryCode ? "Đã chép" : "Sao chép",
                color: copiedCode == primaryCode ? Theme.success : Theme.teal,
                enabled: !primaryCode.isEmpty
            ) {
                copyText(primaryCode)
            }

            if canEditMain {
                quickActionButton(
                    icon: "trash",
                    label: "Xóa",
                    color: Theme.danger,
                    enabled: true
                ) {
                    Haptics.medium()
                    askDelete = true
                }
            }
        }
        .card(padding: 10, radius: Theme.cardRadius)
    }

    private func quickActionButton(
        icon: String,
        label: String,
        color: Color,
        enabled: Bool,
        action: @escaping () -> Void
    ) -> some View {
        Button(action: action) {
            VStack(spacing: 6) {
                Image(systemName: icon)
                    .font(.system(size: 18, weight: .semibold))
                    .foregroundColor(enabled ? color : .secondary.opacity(0.4))
                    .frame(width: 44, height: 44)
                    .background((enabled ? color : Color.secondary).opacity(enabled ? 0.14 : 0.08))
                    .clipShape(Circle())
                Text(label)
                    .font(.caption2.weight(.semibold))
                    .foregroundColor(enabled ? .primary : .secondary)
                    .lineLimit(1)
                    .minimumScaleFactor(0.8)
            }
            .frame(maxWidth: .infinity, minHeight: 62)
        }
        .buttonStyle(.plain)
        .disabled(!enabled)
    }

    // MARK: - 3. Thẻ "Sản phẩm"
    private var productsCard: some View {
        let lines = ProductMetrics.productLines(for: live)
        let isPartial = !live.rn.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty
        let returnedCount = lines.filter { $0.isReturned }.count
        let qty = max(1, live.q)
        let hasUnalignedMeta = lines.count > 1 && (
            (!live.co.isEmpty && ProductMetrics.splitPipe(live.co).count != lines.count) ||
            (!live.sz.isEmpty && ProductMetrics.splitPipe(live.sz).count != lines.count)
        )

        return VStack(alignment: .leading, spacing: 12) {
            HStack(spacing: 8) {
                SectionTitleRow(
                    title: "Sản phẩm",
                    icon: "tshirt.fill",
                    iconColor: Theme.accent
                )
                StatusPill(text: lines.count <= 1 ? "×\(qty)" : "Tổng \(qty) cái", color: Theme.accent)
                if live.pid?.isEmpty == false {
                    Button {
                        Haptics.tap()
                        itemEdit = ItemEditRequest(parcelId: live.cloudId)
                    } label: { Label("Sửa", systemImage: "pencil") }
                        .font(.caption.bold())
                        .buttonStyle(.bordered)
                        .disabled(!engine.stockCanWrite)
                        .accessibilityLabel("Sửa sản phẩm")
                }
            }

            if !siblings.isEmpty, let mine = engine.cloudParcel(id: live.cloudId) {
                VStack(alignment: .leading, spacing: 8) {
                    Text(SiblingParcels.summary(mine, siblings))
                        .font(.subheadline.bold())
                        .foregroundColor(Theme.info)
                    ForEach(siblings) { s in
                        Button {
                            Haptics.tap()
                            siblingRow = store.rows.first { $0.cloudId == s.id } ?? CloudRowMapper.row(s, now: Date())
                        } label: {
                            Label("Mở kiện " + SiblingParcels.label(s), systemImage: "shippingbox")
                                .font(.caption.bold())
                                .frame(maxWidth: .infinity, minHeight: 34, alignment: .leading)
                        }
                        .buttonStyle(.bordered)
                        .tint(Theme.info)
                    }
                }
                .padding(10)
                .frame(maxWidth: .infinity, alignment: .leading)
                .background(Theme.info.opacity(0.12))
                .clipShape(RoundedRectangle(cornerRadius: 10, style: .continuous))
            }

            if isPartial && !lines.isEmpty {
                HStack(spacing: 6) {
                    Image(systemName: "square.split.2x1.fill")
                        .font(.caption.bold())
                    Text(siblings.isEmpty ? "Hoàn một phần: \(returnedCount)/\(lines.count) sản phẩm" : "Kiện này có \(returnedCount)/\(lines.count) sản phẩm")
                        .font(.caption.bold())
                }
                .foregroundColor(Theme.accent)
                .padding(.horizontal, 10)
                .padding(.vertical, 6)
                .background(Theme.accent.opacity(0.12))
                .clipShape(RoundedRectangle(cornerRadius: 10, style: .continuous))
            }

            if lines.isEmpty {
                Text("Chưa có thông tin sản phẩm")
                    .font(.subheadline)
                    .foregroundStyle(.secondary)
            } else {
                VStack(spacing: 8) {
                    ForEach(lines) { line in
                        productLineRow(line, showSingleQty: lines.count == 1 ? qty : nil, elsewhere: elsewhereText(line, of: lines.count))
                    }
                }
            }

            if hasUnalignedMeta {
                HStack(spacing: 8) {
                    if !live.co.isEmpty {
                        chipView(text: "Màu: \(live.co)", color: Theme.info)
                    }
                    if !live.sz.isEmpty {
                        chipView(text: "Size: \(live.sz)", color: Theme.purple)
                    }
                }
            }
        }
        .frame(maxWidth: .infinity, alignment: .leading)
        .card(padding: Theme.cardPadding, radius: Theme.cardRadius)
    }

    /// "Về ở kiện 854… · đã nhận 31/12" cho món nằm ở kiện khác của cùng đơn; nil khi không rõ.
    private func elsewhereText(_ line: OrderProductLine, of count: Int) -> String? {
        guard !siblings.isEmpty, !line.isReturned, let p = engine.cloudParcel(id: live.cloudId),
              p.items.count == count, p.items.indices.contains(line.id),
              let s = SiblingParcels.holder(p.items[line.id], siblings) else { return nil }
        return "Về ở kiện " + SiblingParcels.label(s)
    }

    private func productLineRow(_ line: OrderProductLine, showSingleQty: Int?, elsewhere: String?) -> some View {
        let highlighted = line.isPartialContext && line.isReturned
        let muted = line.isPartialContext && !line.isReturned && elsewhere == nil

        return VStack(alignment: .leading, spacing: 6) {
            HStack(alignment: .top, spacing: 8) {
                Text(line.name)
                    .font(highlighted ? .subheadline.bold() : .subheadline.weight(.medium))
                    .foregroundColor(highlighted ? Theme.accent : (muted ? .secondary : .primary))
                    .fixedSize(horizontal: false, vertical: true)

                Spacer(minLength: 4)

                if line.isPartialContext && elsewhere == nil {
                    StatusPill(
                        text: line.isReturned ? "Hoàn" : "Không hoàn",
                        color: line.isReturned ? Theme.accent : .secondary
                    )
                } else if !line.isPartialContext, let q = showSingleQty {
                    Text("×\(q)")
                        .font(.system(.subheadline, design: .rounded).bold())
                        .foregroundColor(Theme.accent)
                        .monospacedDigit()
                }
            }

            if let elsewhere {
                Text(elsewhere)
                    .font(.caption.bold())
                    .foregroundColor(Theme.info)
                    .fixedSize(horizontal: false, vertical: true)
            }

            if !line.color.isEmpty || !line.size.isEmpty || (line.isPartialContext && showSingleQty != nil) {
                HStack(spacing: 6) {
                    if !line.color.isEmpty {
                        chipView(text: line.color, color: muted ? .secondary : Theme.info)
                    }
                    if !line.size.isEmpty {
                        chipView(text: "Size \(line.size)", color: muted ? .secondary : Theme.purple)
                    }
                    if line.isPartialContext, let q = showSingleQty {
                        chipView(text: "×\(q)", color: Theme.accent)
                    }
                }
            }
        }
        .padding(11)
        .frame(maxWidth: .infinity, alignment: .leading)
        .background(highlighted ? Theme.accent.opacity(0.10) : Theme.subtleFill)
        .clipShape(RoundedRectangle(cornerRadius: 12, style: .continuous))
        .overlay(
            RoundedRectangle(cornerRadius: 12, style: .continuous)
                .stroke(highlighted ? Theme.accent.opacity(0.32) : Color.clear, lineWidth: 0.8)
        )
    }

    private func chipView(text: String, color: Color) -> some View {
        Text(text)
            .font(.caption2.bold())
            .padding(.horizontal, 8)
            .padding(.vertical, 3)
            .background(color.opacity(0.14))
            .foregroundColor(color)
            .clipShape(Capsule())
    }

    // MARK: - 3b. Thẻ "Ảnh" cục bộ trên iPhone (T039: tối đa 5 ảnh/kiện, zoom 2 ngón/chạm đúp, thêm/xóa có xác nhận)
    private var photosCard: some View {
        let _ = photoManager.revision
        let parcelPhotos = photoManager.photos(for: live, snapshot: store)
        let maxCount = OrderPhotoDiskStore.maxPhotosPerParcel
        let isFull = parcelPhotos.count >= maxCount

        return VStack(alignment: .leading, spacing: 12) {
            HStack(spacing: 8) {
                SectionTitleRow(
                    title: "Ảnh",
                    icon: "photo.on.rectangle.angled",
                    iconColor: Theme.teal
                )
                StatusPill(
                    text: "\(parcelPhotos.count)/\(maxCount)",
                    color: isFull ? Theme.warning : Theme.teal
                )
                if isSavingPhoto {
                    ProgressView()
                        .scaleEffect(0.8)
                }
            }

            if store.isDemoMode {
                Text("Chế độ dữ liệu mẫu: ảnh thật được lưu riêng trên máy khi tắt chế độ mẫu.")
                    .font(.footnote)
                    .foregroundStyle(.secondary)
            } else {
                if parcelPhotos.isEmpty {
                    Text("Chưa có ảnh cho kiện này. Ảnh chụp lúc quét (khi cloud xác nhận khớp đúng kiện) hoặc thêm thủ công sẽ được lưu.")
                        .font(.footnote)
                        .foregroundStyle(.secondary)
                        .fixedSize(horizontal: false, vertical: true)
                } else {
                    ScrollView(.horizontal, showsIndicators: false) {
                        HStack(spacing: 10) {
                            ForEach(Array(parcelPhotos.enumerated()), id: \.element.id) { idx, rec in
                                ZStack(alignment: .topTrailing) {
                                    Button {
                                        Haptics.tap()
                                        openPhotoViewer(records: parcelPhotos, initialIndex: idx)
                                    } label: {
                                        Group {
                                            if let img = photoManager.thumbnail(for: rec) {
                                                Image(uiImage: img)
                                                    .resizable()
                                                    .scaledToFill()
                                            } else {
                                                ZStack {
                                                    Theme.subtleFill
                                                    Image(systemName: "photo")
                                                        .foregroundStyle(.secondary)
                                                }
                                            }
                                        }
                                        .frame(width: 90, height: 90)
                                        .clipShape(RoundedRectangle(cornerRadius: 12, style: .continuous))
                                        .overlay(
                                            RoundedRectangle(cornerRadius: 12, style: .continuous)
                                                .stroke(Color.primary.opacity(0.10), lineWidth: 0.8)
                                        )
                                    }
                                    .buttonStyle(.plain)
                                    .accessibilityLabel("Xem ảnh \(idx + 1) của kiện")

                                    Button {
                                        Haptics.medium()
                                        photoPendingDelete = rec
                                    } label: {
                                        Image(systemName: "xmark.circle.fill")
                                            .font(.system(size: 20))
                                            .symbolRenderingMode(.palette)
                                            .foregroundStyle(.white, Color.black.opacity(0.65))
                                            .padding(4)
                                    }
                                    .buttonStyle(.plain)
                                    .accessibilityLabel("Xóa ảnh \(idx + 1)")
                                }
                            }
                        }
                        .padding(.vertical, 2)
                    }
                }

                if isFull {
                    HStack(spacing: 6) {
                        Image(systemName: "exclamationmark.circle.fill")
                            .font(.caption)
                            .foregroundColor(Theme.warning)
                        Text("Đã đủ tối đa \(maxCount) ảnh cho kiện này. Xóa bớt ảnh cũ nếu muốn thêm mới.")
                            .font(.caption)
                            .foregroundStyle(.secondary)
                            .fixedSize(horizontal: false, vertical: true)
                    }
                    .padding(.horizontal, 10)
                    .padding(.vertical, 7)
                    .background(Theme.warning.opacity(0.12))
                    .clipShape(RoundedRectangle(cornerRadius: 10, style: .continuous))
                }

                HStack(spacing: 8) {
                    Button {
                        Haptics.tap()
                        if isFull {
                            photoAlertMessage = "Kiện này đã đủ tối đa \(maxCount) ảnh. Hãy xóa bớt ảnh cũ trước khi chụp thêm (app không tự xóa ảnh cũ)."
                        } else if UIImagePickerController.isSourceTypeAvailable(.camera) {
                            showCameraPicker = true
                        } else {
                            photoAlertMessage = "Thiết bị này không có camera khả dụng."
                        }
                    } label: {
                        Label("Chụp ảnh", systemImage: "camera.fill")
                            .font(Theme.Typography.captionBold)
                            .frame(maxWidth: .infinity, minHeight: 40)
                    }
                    .buttonStyle(.bordered)
                    .tint(isFull ? .secondary : Theme.teal)
                    .disabled(isSavingPhoto)

                    if isFull {
                        Button {
                            Haptics.tap()
                            photoAlertMessage = "Kiện này đã đủ tối đa \(maxCount) ảnh. Hãy xóa bớt ảnh cũ trước khi chọn thêm (app không tự xóa ảnh cũ)."
                        } label: {
                            Label("Chọn ảnh", systemImage: "photo.on.rectangle")
                                .font(Theme.Typography.captionBold)
                                .frame(maxWidth: .infinity, minHeight: 40)
                        }
                        .buttonStyle(.bordered)
                        .tint(.secondary)
                    } else {
                        PhotosPicker(selection: $selectedPickerItem, matching: .images) {
                            Label("Chọn ảnh", systemImage: "photo.on.rectangle")
                                .font(Theme.Typography.captionBold)
                                .frame(maxWidth: .infinity, minHeight: 40)
                        }
                        .buttonStyle(.bordered)
                        .tint(Theme.accent)
                        .disabled(isSavingPhoto)
                    }
                }
            }
        }
        .frame(maxWidth: .infinity, alignment: .leading)
        .card(padding: Theme.cardPadding, radius: Theme.cardRadius)
    }

    private func openPhotoViewer(records: [OrderPhotoRecord], initialIndex: Int) {
        let items = records.map { rec in
            PhotoViewerItem(
                id: rec.id,
                url: photoManager.photoURL(for: rec),
                createdAtMs: rec.createdAtMs,
                byteSize: rec.byteSize,
                canDelete: true
            )
        }
        viewerSession = PhotoViewerSession(items: items, initialIndex: initialIndex)
    }

    private func handleAddedCameraImage(_ image: UIImage) async {
        isSavingPhoto = true
        let res = await photoManager.addManualPhoto(image: image, for: live, source: .manualCamera, snapshot: store)
        isSavingPhoto = false
        handlePhotoSaveResult(res)
    }

    private func handleSelectedLibraryItem(_ pickerItem: PhotosPickerItem) async {
        isSavingPhoto = true
        defer { isSavingPhoto = false }
        guard let data = try? await pickerItem.loadTransferable(type: Data.self), !data.isEmpty else {
            photoAlertMessage = "Không đọc được ảnh từ thư viện."
            return
        }
        let res = await photoManager.addManualPhotoData(data, for: live, source: .manualLibrary, snapshot: store)
        handlePhotoSaveResult(res)
    }

    private func handlePhotoSaveResult(_ res: Result<OrderPhotoRecord, OrderPhotoError>) {
        switch res {
        case .success:
            Haptics.medium()
        case .failure(.limitReached(let maxCount)):
            photoAlertMessage = "Kiện này đã đủ tối đa \(maxCount) ảnh. Hãy xóa bớt ảnh cũ nếu muốn thêm mới."
        case .failure(.emptyData):
            photoAlertMessage = "Dữ liệu ảnh trống, không thể lưu."
        case .failure(.ioFailure(let msg)):
            photoAlertMessage = msg
        }
    }

    // MARK: - 4. Thẻ "Hành trình hàng hoàn" (4 chặng)
    private func stageColor(for stage: Int) -> Color {
        switch stage {
        case 1: return Theme.info
        case 2: return Theme.teal
        case 3: return Theme.warning
        default: return Theme.success
        }
    }

    private func stageTitle(for stage: Int) -> String {
        switch stage {
        case 1: return "Đã đồng ý"
        case 2: return "Đang về"
        case 3: return "Đã về shop"
        default: return "Đã nhận kho"
        }
    }

    private var returnJourneyCard: some View {
        let stage = live.returnWatchStage
        let currentColor = stageColor(for: stage)

        return VStack(alignment: .leading, spacing: 14) {
            HStack {
                SectionTitleRow(
                    title: "Hành trình hàng hoàn",
                    icon: "arrow.uturn.backward",
                    iconColor: currentColor
                )
                StatusPill(
                    text: live.returnWatchStageName,
                    color: currentColor
                )
            }

            HStack(spacing: 0) {
                ForEach(1...4, id: \.self) { idx in
                    let reached = idx <= stage
                    let isCurrent = idx == stage
                    let c = stageColor(for: idx)

                    VStack(spacing: 6) {
                        ZStack {
                            Circle()
                                .fill(reached ? c : Color.gray.opacity(0.22))
                                .frame(width: isCurrent ? 26 : 20, height: isCurrent ? 26 : 20)
                            if idx < stage || (idx == 4 && stage == 4) {
                                Image(systemName: "checkmark")
                                    .font(.system(size: 10, weight: .bold))
                                    .foregroundColor(.white)
                            } else if isCurrent {
                                Circle()
                                    .fill(Color.white)
                                    .frame(width: 8, height: 8)
                            }
                        }
                        .frame(height: 28)

                        Text(stageTitle(for: idx))
                            .font(.caption2.weight(isCurrent ? .bold : .medium))
                            .foregroundColor(isCurrent ? c : (reached ? .primary : .secondary))
                            .multilineTextAlignment(.center)
                            .lineLimit(1)
                            .minimumScaleFactor(0.6)
                    }
                    .frame(maxWidth: .infinity)

                    if idx < 4 {
                        Rectangle()
                            .fill(idx < stage ? stageColor(for: idx + 1) : Color.gray.opacity(0.22))
                            .frame(height: 2.5)
                            .padding(.bottom, 22)
                    }
                }
            }

            if live.ar > 0 || receivedTimeText != nil {
                VStack(alignment: .leading, spacing: 4) {
                    if live.ar > 0 {
                        HStack(spacing: 6) {
                            Image(systemName: "mappin.and.ellipse")
                                .font(.caption2)
                                .foregroundColor(Theme.warning)
                            Text("Về shop lúc \(formatEpochMs(live.ar))")
                                .font(.caption)
                                .foregroundStyle(.secondary)
                        }
                    }
                    if let receivedText = receivedTimeText {
                        HStack(spacing: 6) {
                            Image(systemName: "checkmark.seal.fill")
                                .font(.caption2)
                                .foregroundColor(Theme.success)
                            Text("Nhận kho lúc \(receivedText)")
                                .font(.caption)
                                .foregroundStyle(.secondary)
                        }
                    }
                }
                .padding(.top, 2)
            }
        }
        .frame(maxWidth: .infinity, alignment: .leading)
        .card(padding: Theme.cardPadding, radius: Theme.cardRadius)
    }

    // MARK: - 5. Thẻ "Mã vận đơn & liên quan"
    private var relatedCodesCard: some View {
        let entries = buildCodeEntries()
        return Group {
            if !entries.isEmpty || !live.ps.isEmpty {
                VStack(alignment: .leading, spacing: 10) {
                    SectionTitleRow(
                        title: "Mã vận đơn & liên quan",
                        icon: "barcode",
                        iconColor: Theme.info
                    )

                    VStack(spacing: 8) {
                        ForEach(entries, id: \.id) { entry in
                            let isCopied = copiedCode == entry.value
                            HStack(spacing: 10) {
                                VStack(alignment: .leading, spacing: 2) {
                                    Text(entry.label)
                                        .font(.caption2.weight(.semibold))
                                        .foregroundStyle(.secondary)
                                    Text(entry.value)
                                        .font(.system(.subheadline, design: .monospaced).weight(.semibold))
                                        .foregroundColor(.primary)
                                        .lineLimit(2)
                                        .textSelection(.enabled)
                                }
                                Spacer(minLength: 6)
                                Button {
                                    copyText(entry.value)
                                } label: {
                                    Image(systemName: isCopied ? "checkmark" : "doc.on.doc")
                                        .font(.caption.bold())
                                        .foregroundColor(isCopied ? .white : Theme.accent)
                                        .frame(width: 34, height: 34)
                                        .background(isCopied ? Theme.success : Theme.accent.opacity(0.14))
                                        .clipShape(Circle())
                                }
                                .buttonStyle(.plain)
                                .accessibilityLabel("Sao chép \(entry.label)")
                            }
                            .padding(.horizontal, 12)
                            .padding(.vertical, 9)
                            .background(Theme.subtleFill)
                            .clipShape(RoundedRectangle(cornerRadius: 12, style: .continuous))
                        }

                        if !live.ps.isEmpty {
                            HStack(spacing: 10) {
                                VStack(alignment: .leading, spacing: 2) {
                                    Text("Trạng thái sàn")
                                        .font(.caption2.weight(.semibold))
                                        .foregroundStyle(.secondary)
                                    Text(live.ps)
                                        .font(.subheadline.weight(.medium))
                                        .foregroundColor(.primary)
                                }
                                Spacer(minLength: 0)
                            }
                            .padding(.horizontal, 12)
                            .padding(.vertical, 9)
                            .background(Theme.subtleFill)
                            .clipShape(RoundedRectangle(cornerRadius: 12, style: .continuous))
                        }
                    }
                }
                .frame(maxWidth: .infinity, alignment: .leading)
                .card(padding: Theme.cardPadding, radius: Theme.cardRadius)
            }
        }
    }

    private struct CodeEntry: Identifiable {
        let id: String
        let label: String
        let value: String
    }

    private func buildCodeEntries() -> [CodeEntry] {
        var result: [CodeEntry] = []
        var seen = Set<String>()

        func add(_ label: String, _ raw: String) {
            let trimmed = raw.trimmingCharacters(in: .whitespacesAndNewlines)
            guard !trimmed.isEmpty else { return }
            let key = trimmed.uppercased()
            guard seen.insert(key).inserted else { return }
            result.append(CodeEntry(id: "\(label)|\(key)", label: label, value: trimmed))
        }

        add("Mã vận đơn", live.c)
        add("Mã đơn hàng", live.o)

        let extras = live.x.split(whereSeparator: { $0.isWhitespace }).map(String.init)
        for (idx, code) in extras.enumerated() {
            let label = extras.count == 1 ? "Mã liên quan" : "Mã liên quan #\(idx + 1)"
            add(label, code)
        }
        return result
    }

    // MARK: - 6. Thẻ "Thời gian" (Timeline dọc có chấm)
    private struct TimelineEntry: Identifiable {
        let id: String
        let title: String
        let value: String
        let detail: String?
        let color: Color
        let isMuted: Bool
    }

    private var resolvedReceivedDisplay: ReceivedTimeDisplay {
        let localScanMs = engine.localReturnScanTimeMs(for: live)
        return live.resolvedReceivedTime(localScanTimeMs: localScanMs)
    }

    private var receivedTimeText: String? {
        if case .received(let text, _) = resolvedReceivedDisplay {
            return text
        }
        return nil
    }

    private var timelineEntries: [TimelineEntry] {
        var list: [TimelineEntry] = []
        if let p = engine.cloudParcel(id: live.cloudId), !p.packedBy.isEmpty {
            list.append(TimelineEntry(id: "pack", title: "Đóng gói", value: p.packedAt.isEmpty ? "Không rõ giờ" : p.packedAt, detail: "Người đóng gói: \(p.packedBy)", color: Theme.accent, isMuted: false))
        }
        if !live.rd.isEmpty {
            list.append(TimelineEntry(
                id: "rd",
                title: live.isCancelled ? "Ngày hủy đơn" : "Ngày hoàn / hủy",
                value: formatRawDate(live.rd),
                detail: nil,
                color: Theme.info,
                isMuted: false
            ))
        }
        if live.rw > 0 {
            list.append(TimelineEntry(
                id: "rw",
                title: "Bắt đầu theo dõi hoàn về",
                value: formatEpochMs(live.rw),
                detail: nil,
                color: Theme.teal,
                isMuted: false
            ))
        }
        if live.ar > 0 {
            list.append(TimelineEntry(
                id: "ar",
                title: "Hàng về shop",
                value: formatEpochMs(live.ar),
                detail: nil,
                color: Theme.warning,
                isMuted: false
            ))
        }
        // Luôn hiển thị dòng "Đã nhận tại kho" trong mục Thời gian (chưa nhận hiện "Chưa nhận" màu phụ).
        switch resolvedReceivedDisplay {
        case .received(let text, let fromLocalScan):
            list.append(TimelineEntry(
                id: "rcd",
                title: "Đã nhận tại kho",
                value: text,
                detail: fromLocalScan ? "Quét trên máy này" : nil,
                color: Theme.success,
                isMuted: false
            ))
        case .receivedUnknownTime:
            list.append(TimelineEntry(
                id: "rcd",
                title: "Đã nhận tại kho",
                value: "Đã nhận (chưa rõ giờ)",
                detail: nil,
                color: Theme.success.opacity(0.65),
                isMuted: true
            ))
        case .notReceived:
            list.append(TimelineEntry(
                id: "rcd",
                title: "Đã nhận tại kho",
                value: "Chưa nhận",
                detail: nil,
                color: Color.secondary.opacity(0.45),
                isMuted: true
            ))
        }
        if live.due > 0 {
            let c: Color = alertLevel == .overdue ? Theme.danger : (alertLevel == .soon ? Theme.warning : Theme.accent)
            list.append(TimelineEntry(
                id: "due",
                title: "Hạn xử lý",
                value: formatEpochMs(live.due),
                detail: live.pd ? Deadline.text(due: live.due, now: nowMs) : nil,
                color: c,
                isMuted: false
            ))
        }
        return list
    }

    private var timelineCard: some View {
        let entries = timelineEntries
        return Group {
            if !entries.isEmpty {
                VStack(alignment: .leading, spacing: 12) {
                    SectionTitleRow(
                        title: "Thời gian",
                        icon: "clock.fill",
                        iconColor: Theme.teal
                    )

                    VStack(alignment: .leading, spacing: 0) {
                        ForEach(Array(entries.enumerated()), id: \.element.id) { idx, item in
                            HStack(alignment: .top, spacing: 12) {
                                VStack(spacing: 0) {
                                    Circle()
                                        .fill(item.color)
                                        .frame(width: 10, height: 10)
                                        .padding(.top, 4)
                                    if idx < entries.count - 1 {
                                        Rectangle()
                                            .fill(Color.primary.opacity(0.14))
                                            .frame(width: 1.5, height: 32)
                                            .padding(.vertical, 3)
                                    }
                                }
                                .frame(width: 14)

                                VStack(alignment: .leading, spacing: 2) {
                                    Text(item.title)
                                        .font(.caption.weight(.semibold))
                                        .foregroundStyle(.secondary)
                                    ViewThatFits(in: .horizontal) {
                                        HStack(spacing: 8) {
                                            Text(item.value)
                                                .font(item.isMuted ? Theme.Typography.primary : Theme.Typography.primaryBold)
                                                .foregroundColor(item.isMuted ? .secondary : .primary)
                                            if let detail = item.detail {
                                                StatusPill(text: detail, color: item.color)
                                            }
                                        }
                                        VStack(alignment: .leading, spacing: 4) {
                                            Text(item.value)
                                                .font(item.isMuted ? Theme.Typography.primary : Theme.Typography.primaryBold)
                                                .foregroundColor(item.isMuted ? .secondary : .primary)
                                            if let detail = item.detail {
                                                StatusPill(text: detail, color: item.color)
                                            }
                                        }
                                    }
                                }
                                .padding(.bottom, idx < entries.count - 1 ? 12 : 0)

                                Spacer(minLength: 0)
                            }
                        }
                    }
                }
                .frame(maxWidth: .infinity, alignment: .leading)
                .card(padding: Theme.cardPadding, radius: Theme.cardRadius)
            }
        }
    }

    private func uploadComplaintVideos(_ items: [PhotosPickerItem]) async {
        guard !items.isEmpty else { return }
        isUploadingComplaintPhotos = true
        defer { isUploadingComplaintPhotos = false }
        var ok = 0; var problem: String?
        for it in items {
            guard let picked = try? await it.loadTransferable(type: PickedVideo.self) else { problem = "Không đọc được video"; continue }
            do {
                let ready = try await ClaimVideoFile.prepare(picked.url)
                if let e = await engine.uploadComplaintVideo(live, video: ready) { problem = e; unsentClips.append(ready) } else {
                    ok += 1
                    try? FileManager.default.removeItem(at: ready.url)
                }
            } catch { problem = (error as? ClaimVideoError)?.text ?? "Không đọc được video" }
        }
        engine.banner = Banner(code: live.c, text: problem == nil ? "Đã lưu \(ok) video khiếu nại" : "Lưu được \(ok)/\(items.count) video",
                               color: problem == nil ? Theme.success : Theme.danger, sub: problem ?? "")
        if ok > 0 { cloudPhotosReload += 1 }
    }

    /// Quay ngay trong app (29/12/2026: trước đây nút ở đây chỉ mở thư viện).
    private func sendRecorded(_ source: URL) async {
        isUploadingComplaintPhotos = true
        do {
            unsentClips.append(try await ClaimVideoFile.prepare(source))
            isUploadingComplaintPhotos = false
            await sendUnsentClips()
        } catch {
            isUploadingComplaintPhotos = false
            engine.banner = Banner(code: live.c, text: "Chưa lưu được video", color: Theme.danger, sub: (error as? ClaimVideoError)?.text ?? "Không đọc được video")
        }
    }

    private func sendUnsentClips() async {
        guard !isUploadingComplaintPhotos else { return }
        isUploadingComplaintPhotos = true
        defer { isUploadingComplaintPhotos = false }
        var ok = 0
        for clip in unsentClips {
            if let e = await engine.uploadComplaintVideo(live, video: clip) {
                engine.banner = Banner(code: live.c, text: "Chưa gửi được video, bấm Gửi lại", color: Theme.danger, sub: e)
                if ok > 0 { cloudPhotosReload += 1 }
                return
            }
            ok += 1
            unsentClips.removeAll { $0.id == clip.id }
            try? FileManager.default.removeItem(at: clip.url)
        }
        guard ok > 0 else { return }
        engine.banner = Banner(code: live.c, text: "Đã lưu \(ok) video khiếu nại", color: Theme.success, sub: "")
        cloudPhotosReload += 1
    }

    private func uploadComplaint(_ imgs: [UIImage]) async {
        guard !imgs.isEmpty else { engine.banner = Banner(code: live.c, text: "Không đọc được ảnh", color: Theme.warning); return }
        isUploadingComplaintPhotos = true
        let ok = await engine.uploadComplaintPhotos(live, images: Array(imgs.prefix(6)))
        isUploadingComplaintPhotos = false
        if ok > 0 { cloudPhotosReload += 1 }
    }

    // MARK: - Thẻ "Hàng có vấn đề" (27/12/2026, thay thẻ bẩn / rách 08/12/2026)
    private var defectCard: some View {
        VStack(alignment: .leading, spacing: 10) {
            HStack {
                SectionTitleRow(title: "Hàng có vấn đề", icon: "exclamationmark.triangle.fill", iconColor: Theme.warning)
                Spacer()
                if engine.cloudActive {
                    Button(live.df.isEmpty ? "Báo lỗi" : "Sửa / thêm ảnh, video") { Haptics.tap(); showProblem = true }
                        .font(.caption.bold()).padding(.horizontal, 12).padding(.vertical, 6)
                        .background(Theme.danger.opacity(0.12)).foregroundColor(Theme.danger).clipShape(Capsule())
                        .buttonStyle(.plain)
                }
            }
            if live.df.isEmpty {
                Text("Mở kiện thấy sai hàng, thiếu, rách, bẩn hoặc túi rỗng thì bấm Báo lỗi. Kiện bình thường không cần bấm.")
                    .font(.footnote).foregroundStyle(.secondary)
            } else {
                HStack(spacing: 6) {
                    StatusPill(text: live.df, color: live.df == "Bẩn" ? Theme.warning : Theme.danger)
                    if !live.dfa.isEmpty { Text("từ \(live.dfa)").font(.caption2).foregroundStyle(.secondary) }
                    Spacer()
                    if engine.cloudActive { Button("Bỏ đánh dấu") { Haptics.tap(); engine.sendDefect(live, value: "") }.font(.caption).buttonStyle(.borderless) }
                }
            }
        }
        .frame(maxWidth: .infinity, alignment: .leading)
        .card(padding: Theme.cardPadding, radius: Theme.cardRadius)
    }

    // MARK: - Thẻ "Cho vào kệ" (26/12/2026: mở lại được sau khi bấm "Để sau")
    @ViewBuilder private var shelfCard: some View {
        if let card = engine.returnCard, card.parcelId == live.cloudId {
            ReturnShelfCard(view: card)
        } else {
            VStack(alignment: .leading, spacing: 8) {
                Button {
                    Haptics.tap()
                    shelfBusy = true
                    shelfMessage = nil
                    let id = live.cloudId
                    Task { @MainActor in
                        shelfMessage = await engine.openReturnCard(parcelId: id)
                        shelfBusy = false
                    }
                } label: {
                    Label("Cho vào kệ", systemImage: "tray.and.arrow.down").frame(maxWidth: .infinity)
                }
                .buttonStyle(.bordered)
                .disabled(shelfBusy)
                if let shelfMessage {
                    Text(shelfMessage).font(.footnote).foregroundStyle(.secondary)
                }
            }
            .frame(maxWidth: .infinity, alignment: .leading)
            .card(padding: Theme.cardPadding, radius: Theme.cardRadius)
        }
    }

    // MARK: - Thẻ "Khiếu nại" (chủ dự án 26/11/2026)
    private var complaintCard: some View {
        VStack(alignment: .leading, spacing: 12) {
            HStack {
                SectionTitleRow(title: "Khiếu nại", icon: "exclamationmark.bubble.fill", iconColor: Theme.purple)
                Spacer()
                if engine.cloudActive {
                    Menu {
                        ForEach(CloudOps.complaintStatuses, id: \.self) { st in
                            Button(st) { Haptics.tap(); complaintTarget = st; complaintReason = ""; showComplaintReason = true }
                                .disabled(st == live.kn)
                        }
                        if live.isComplaint {
                            Divider()
                            Button("Ghi chú khiếu nại…") { complaintNoteDraft = live.knn; showComplaintNote = true }
                            Button("Bỏ khiếu nại", role: .destructive) { askRemoveComplaint = true }
                        }
                    } label: {
                        Text(live.isComplaint ? "Đổi" : "Khiếu nại")
                            .font(.caption.bold())
                            .padding(.horizontal, 12)
                            .padding(.vertical, 6)
                            .background(Theme.purple.opacity(0.15))
                            .foregroundColor(Theme.purple)
                            .clipShape(Capsule())
                    }
                }
            }
            if live.isComplaint {
                VStack(alignment: .leading, spacing: 4) {
                    HStack(spacing: 6) {
                        StatusPill(text: live.kn, color: Theme.complaintColor(live.kn))
                        if !live.kna.isEmpty { Text("từ \(live.kna)").font(.caption2).foregroundStyle(.secondary) }
                    }
                    if !live.knd.isEmpty {
                        Text("Xong lúc \(live.knd)" + (live.kn == "Thành công" && !live.isArchived ? " • tự vào Lưu trữ sau 30 ngày" : ""))
                            .font(.caption2).foregroundStyle(.secondary)
                    }
                    if !live.knn.isEmpty {
                        Text(live.knn).font(.subheadline).fixedSize(horizontal: false, vertical: true)
                    }
                    if engine.cloudActive {
                        // ảnh chụp màn hình khiếu nại (08/12/2026): chọn từ Ảnh (ảnh chụp màn hình nằm ở đó) hoặc dán ảnh vừa sao chép
                        if UIImagePickerController.isSourceTypeAvailable(.camera) {
                            HStack(spacing: 8) {
                                Button { Haptics.tap(); showClaimRecorder = true } label: {
                                    Label("Quay video", systemImage: "video.fill").font(.caption.bold()).frame(maxWidth: .infinity, minHeight: 34)
                                }
                                .fullScreenCover(isPresented: $showClaimRecorder) {
                                    CameraVideoPicker { url in Task { await sendRecorded(url) } }.ignoresSafeArea()
                                }
                                Button { Haptics.tap(); showClaimCamera = true } label: {
                                    Label("Chụp ảnh", systemImage: "camera.fill").font(.caption.bold()).frame(maxWidth: .infinity, minHeight: 34)
                                }
                                .fullScreenCover(isPresented: $showClaimCamera) {
                                    CameraPhotoPicker { img in Task { await uploadComplaint([img]) } }.ignoresSafeArea()
                                }
                            }
                            .buttonStyle(.bordered).tint(Theme.purple)
                            .disabled(isUploadingComplaintPhotos)
                            .padding(.top, 4)
                        }
                        if !unsentClips.isEmpty {
                            Button { Haptics.tap(); Task { await sendUnsentClips() } } label: {
                                Label("Gửi lại \(unsentClips.count) video chưa gửi được", systemImage: "arrow.clockwise").font(.caption.bold()).frame(maxWidth: .infinity, minHeight: 34)
                            }
                            .buttonStyle(.borderedProminent).tint(Theme.danger).disabled(isUploadingComplaintPhotos)
                        }
                        HStack(spacing: 8) {
                            PhotosPicker(selection: $complaintPickerItems, maxSelectionCount: 6, matching: .any(of: [.images, .videos])) {
                                Label(isUploadingComplaintPhotos ? (engine.videoUploadPercent.map { "Đang gửi \($0)%" } ?? "Đang gửi…") : "Chọn từ thư viện", systemImage: "photo.on.rectangle")
                                    .font(.caption.bold()).frame(maxWidth: .infinity, minHeight: 34)
                            }
                            .buttonStyle(.bordered).tint(Theme.purple)
                            Button {
                                let imgs = UIPasteboard.general.images ?? []
                                Task { await uploadComplaint(imgs) }
                            } label: {
                                Label("Dán ảnh", systemImage: "doc.on.clipboard").font(.caption.bold()).frame(minHeight: 34)
                            }
                            .buttonStyle(.bordered).tint(Theme.purple)
                        }
                        .disabled(isUploadingComplaintPhotos)
                        .padding(.top, 4)
                        Text("Xem ở mục ảnh cloud phía trên. Ảnh giữ mãi, video giữ \(ClaimVideo.keepDays) ngày.").font(.caption2).foregroundStyle(.secondary)
                    }
                }
                .padding(12)
                .frame(maxWidth: .infinity, alignment: .leading)
                .background(Theme.subtleFill)
                .clipShape(RoundedRectangle(cornerRadius: 12, style: .continuous))
            } else {
                Text(engine.cloudActive ? "Chưa khiếu nại. Bấm \"Khiếu nại\" để bắt đầu (trạng thái Đang xử lý)." : "Khiếu nại cần kết nối cloud.")
                    .font(.footnote).foregroundStyle(.secondary)
                if ClaimWindow.needs(live, now: nowMs) {
                    Text("Hạn khiếu nại\(live.ct > 0 ? "" : " (2 ngày từ lúc hàng về)"): \(ClaimWindow.leftText(live, now: nowMs))\(live.ct > 0 ? ". Hạn đúng xem trên Seller Center." : "")")
                        .font(.footnote.bold()).foregroundColor(ClaimWindow.isOpen(live, now: nowMs) ? Theme.danger : .secondary)
                }
            }
            if live.isComplaint || !live.df.isEmpty || ClaimWindow.needs(live, now: nowMs) {
                Text(ComplaintDraft.text(live)).font(.footnote).textSelection(.enabled)
                    .fixedSize(horizontal: false, vertical: true)
                if engine.cloudActive {
                    Button {
                        Haptics.tap()
                        UIPasteboard.general.string = ComplaintDraft.text(live)
                        savingClaim = true
                        Task {
                            let r = await ClaimSave.downloadAll(engine: engine, parcelId: live.cloudId)
                            savingClaim = false
                            engine.banner = Banner(code: live.c, text: r.text, color: r.ok ? Theme.success : Theme.warning)
                        }
                    } label: {
                        Label(savingClaim ? "Đang tải…" : "Lưu ảnh, video và chép nội dung", systemImage: "square.and.arrow.down")
                            .font(.caption.bold()).frame(maxWidth: .infinity, minHeight: 34)
                    }
                    .buttonStyle(.borderedProminent).tint(Theme.purple).disabled(savingClaim)
                }
                Button {
                    Haptics.tap()
                    UIPasteboard.general.string = ComplaintDraft.text(live)
                    draftCopied = true
                } label: {
                    Label(draftCopied ? "Đã chép, dán lên sàn" : "Chép nội dung khiếu nại", systemImage: draftCopied ? "checkmark" : "doc.on.doc")
                        .font(.caption.bold()).frame(maxWidth: .infinity, minHeight: 34)
                }
                .buttonStyle(.bordered).tint(Theme.purple)
            }
        }
        .frame(maxWidth: .infinity, alignment: .leading)
        .card(padding: Theme.cardPadding, radius: Theme.cardRadius)
        .alert("Ghi chú khiếu nại", isPresented: $showComplaintNote) {
            TextField("Đã gửi gì, sàn trả lời gì, được đền bao nhiêu…", text: $complaintNoteDraft)
            Button("Lưu") { engine.sendComplaintNote(live, note: complaintNoteDraft) }
            Button("Hủy", role: .cancel) {}
        }
        .alert(live.isComplaint ? "Lý do đổi sang \"\(complaintTarget)\"" : "Lý do khiếu nại", isPresented: $showComplaintReason) {
            TextField(live.isComplaint ? "Sàn trả lời gì, được đền bao nhiêu…" : "Thiếu hàng, sai hàng, hàng hỏng, mất kiện…", text: $complaintReason)
            Button("Lưu") { engine.sendComplaint(live, status: complaintTarget, reason: complaintReason) }
                .disabled(complaintReason.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty)
            Button("Hủy", role: .cancel) {}
        } message: {
            Text("Bắt buộc ghi lý do. Lý do được lưu kèm ngày giờ trong ghi chú khiếu nại.")
        }
        .confirmationDialog("Bỏ khiếu nại đơn này?", isPresented: $askRemoveComplaint, titleVisibility: .visible) {
            Button("Bỏ khiếu nại", role: .destructive) { engine.sendComplaint(live, status: "") }
        } message: {
            Text("Xóa trạng thái, ngày và ghi chú khiếu nại.")
        }
    }

    // MARK: - 7. Thẻ "Ghi chú"
    private var notesCard: some View {
        let hasShopNote = !live.wr.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty
        let hasOrderNote = !live.nt.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty

        return VStack(alignment: .leading, spacing: 12) {
            HStack {
                SectionTitleRow(
                    title: "Ghi chú",
                    icon: "note.text",
                    iconColor: Theme.warning
                )
                if canEditWatch {
                    Button {
                        Haptics.tap()
                        noteDraft = live.wr
                        watchDraft = live.wl
                        showNoteSheet = true
                    } label: {
                        Text(hasShopNote ? "Sửa" : "Thêm")
                            .font(.caption.bold())
                            .padding(.horizontal, 12)
                            .padding(.vertical, 6)
                            .background(Theme.accent.opacity(0.15))
                            .foregroundColor(Theme.accent)
                            .clipShape(Capsule())
                    }
                    .buttonStyle(.plain)
                }
            }

            if hasShopNote || live.wl {
                VStack(alignment: .leading, spacing: 4) {
                    HStack(spacing: 6) {
                        Text("Ghi chú shop / theo dõi")
                            .font(.caption2.bold())
                            .foregroundStyle(.secondary)
                        if live.wl {
                            StatusPill(text: "Đang theo dõi", color: Theme.warning)
                        }
                    }
                    Text(hasShopNote ? live.wr : "Đã gắn sao theo dõi (chưa nhập lý do)")
                        .font(.subheadline)
                        .foregroundColor(hasShopNote ? .primary : .secondary)
                        .fixedSize(horizontal: false, vertical: true)
                }
                .padding(12)
                .frame(maxWidth: .infinity, alignment: .leading)
                .background(Theme.subtleFill)
                .clipShape(RoundedRectangle(cornerRadius: 12, style: .continuous))
            }

            if hasOrderNote {
                VStack(alignment: .leading, spacing: 4) {
                    Text("Ghi chú khách / đơn")
                        .font(.caption2.bold())
                        .foregroundStyle(.secondary)
                    Text(live.nt)
                        .font(.subheadline)
                        .foregroundColor(.primary)
                        .fixedSize(horizontal: false, vertical: true)
                }
                .padding(12)
                .frame(maxWidth: .infinity, alignment: .leading)
                .background(Theme.subtleFill)
                .clipShape(RoundedRectangle(cornerRadius: 12, style: .continuous))
            }

            if !hasShopNote && !hasOrderNote && !live.wl {
                Text("Chưa có ghi chú. Chạm \"Thêm\" để ghi lý do theo dõi hoặc lưu ý cho kho.")
                    .font(.footnote)
                    .foregroundStyle(.secondary)
                    .fixedSize(horizontal: false, vertical: true)
            }

            if !canEditWatch {
                Text("Chỉ đơn ở bảng chính và đơn hủy mới sửa được theo dõi/ghi chú.")
                    .font(.caption2)
                    .foregroundStyle(.secondary)
            }
        }
        .frame(maxWidth: .infinity, alignment: .leading)
        .card(padding: Theme.cardPadding, radius: Theme.cardRadius)
    }

    // MARK: - Sheet sửa Ghi chú & Theo dõi
    private var noteEditorSheet: some View {
        NavigationStack {
            VStack(alignment: .leading, spacing: 16) {
                Toggle(isOn: $watchDraft) {
                    HStack(spacing: 10) {
                        IconTile(systemName: "star.fill", color: Theme.warning, size: 30, cornerRadius: 8)
                        VStack(alignment: .leading, spacing: 1) {
                            Text("Đang theo dõi")
                                .font(.subheadline.bold())
                            Text("Ghim đơn lên danh sách Theo dõi")
                                .font(.caption)
                                .foregroundStyle(.secondary)
                        }
                    }
                }
                .tint(Theme.accent)
                .card(padding: Theme.cardPadding, radius: Theme.cardRadius)

                VStack(alignment: .leading, spacing: 8) {
                    Text("Ghi chú / lý do theo dõi")
                        .font(.caption.bold())
                        .foregroundStyle(.secondary)
                    TextField("Nhập ghi chú cho kho...", text: $noteDraft, axis: .vertical)
                        .lineLimit(3...6)
                        .padding(12)
                        .background(Theme.subtleFill)
                        .clipShape(RoundedRectangle(cornerRadius: 12, style: .continuous))
                }
                .card(padding: Theme.cardPadding, radius: Theme.cardRadius)

                Button {
                    Haptics.medium()
                    let trimmed = noteDraft.trimmingCharacters(in: .whitespacesAndNewlines)
                    let effectiveWatch = watchDraft || !trimmed.isEmpty
                    engine.sendOrderNote(live, note: trimmed, watch: effectiveWatch)
                    showNoteSheet = false
                } label: {
                    Text(store.isDemoMode ? "Lưu cục bộ (dữ liệu mẫu)" : "Lưu lên cloud")
                        .font(.subheadline.bold())
                        .frame(maxWidth: .infinity, minHeight: 48)
                }
                .buttonStyle(.borderedProminent)
                .tint(Theme.accent)

                Spacer()
            }
            .padding(16)
            .background(Theme.pageBackground.ignoresSafeArea())
            .navigationTitle("Ghi chú đơn")
            .navigationBarTitleDisplayMode(.inline)
            .toolbar {
                ToolbarItem(placement: .navigationBarLeading) {
                    Button("Hủy") { showNoteSheet = false }
                }
            }
        }
        .presentationDetents([.medium, .large])
    }

    // MARK: - Sheet đổi Trạng thái đơn
    private var statusPickerSheet: some View {
        NavigationStack {
            List {
                Section {
                    ForEach(statusChoices, id: \.self) { choice in
                        let isCurrent = choice == live.st || (live.rv && choice == "Hàng đã trả")
                        Button {
                            Haptics.medium()
                            engine.sendOrderEdit(live, fields: ["st": choice])
                            showStatusSheet = false
                        } label: {
                            HStack {
                                Text(choice)
                                    .font(.body.weight(isCurrent ? .bold : .regular))
                                    .foregroundColor(.primary)
                                Spacer()
                                if isCurrent {
                                    Image(systemName: "checkmark.circle.fill")
                                        .foregroundColor(Theme.accent)
                                }
                            }
                            .frame(minHeight: 44)
                        }
                    }
                } header: {
                    Text(store.isDemoMode ? "Chọn trạng thái (dữ liệu mẫu)" : "Chọn trạng thái (đồng bộ sang máy tính)")
                }
            }
            .listStyle(.insetGrouped)
            .navigationTitle("Đổi trạng thái")
            .navigationBarTitleDisplayMode(.inline)
            .toolbar {
                ToolbarItem(placement: .navigationBarTrailing) {
                    Button("Đóng") { showStatusSheet = false }
                }
            }
        }
        .presentationDetents([.medium, .large])
    }

    // MARK: - Helpers
    private func copyText(_ text: String) {
        Haptics.tap()
        UIPasteboard.general.string = text
        copiedCode = text
        Task {
            try? await Task.sleep(nanoseconds: 1_500_000_000)
            if copiedCode == text { copiedCode = nil }
        }
    }

    private func formatEpochMs(_ ms: Int) -> String {
        let d = Date(timeIntervalSince1970: Double(ms) / 1000)
        return OrderRow.formatDisplayDate(d, includeTime: true)
    }

    private func formatRawDate(_ raw: String) -> String {
        let trimmed = raw.trimmingCharacters(in: .whitespacesAndNewlines)
        guard let parsed = OrderStats.parseDate(trimmed) else { return trimmed }
        return OrderRow.formatDisplayDate(parsed, includeTime: trimmed.contains(":"))
    }
}
