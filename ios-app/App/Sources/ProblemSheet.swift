import PhotosUI
import SwiftUI
import UIKit
import ScannerCore

/// Mở kiện thấy có vấn đề (chủ dự án 27/12/2026): chọn loại lỗi, chụp ảnh, app đánh dấu + đưa sang Khiếu nại + soạn sẵn nội dung gửi sàn.
/// Kiện bình thường thì không phải mở màn này.
struct ProblemSheet: View {
    let row: OrderRow
    @EnvironmentObject var engine: SyncEngine
    @EnvironmentObject var store: SnapshotStore
    @Environment(\.dismiss) private var dismiss

    private struct Shot: Identifiable { let id = UUID(); let image: UIImage; var uploaded = false }
    @State private var kind = ""
    @State private var note = ""
    @State private var shots: [Shot] = []
    @State private var complain = true
    @State private var showCamera = false
    @State private var picks: [PhotosPickerItem] = []
    @State private var busy = false
    @State private var marked = false        // đã ghi lỗi + khiếu nại lên cloud: gửi lại thì chỉ gửi ảnh còn thiếu
    @State private var done = false
    @State private var error: String?
    @State private var copied = false
    @State private var sharing = false

    private static let maxShots = 6
    private var live: OrderRow { store.row(byId: row.id) ?? row }
    private var draft: String { ComplaintDraft.text(live, problem: kind, note: note) }

    var body: some View {
        NavigationStack {
            Form {
                Section {
                    LabeledContent("Mã", value: live.c.isEmpty ? live.o : live.c)
                    if !live.n.isEmpty { Text(live.n).font(.footnote).foregroundStyle(.secondary).lineLimit(3) }
                }
                if done { doneSections } else { inputSections }
            }
            .navigationTitle("Hàng có vấn đề")
            .navigationBarTitleDisplayMode(.inline)
            .toolbar {
                ToolbarItem(placement: .navigationBarTrailing) { Button("Đóng") { dismiss() }.disabled(busy) }
            }
            .fullScreenCover(isPresented: $showCamera) {
                CameraPhotoPicker { img in add([img]) }.ignoresSafeArea()
            }
            .sheet(isPresented: $sharing) { ActivitySheet(items: [draft] + shots.map { $0.image }) }
            .onChange(of: picks) { items in
                guard !items.isEmpty else { return }
                picks = []
                Task {
                    var imgs: [UIImage] = []
                    for it in items { if let d = try? await it.loadTransferable(type: Data.self), let im = UIImage(data: d) { imgs.append(im) } }
                    add(imgs)
                }
            }
        }
        .interactiveDismissDisabled(busy || (!done && !shots.isEmpty))   // khỏi lỡ tay vuốt mất ảnh vừa chụp
        .onAppear {
            if kind.isEmpty { kind = live.df }
            if OffPlatform.isOffPlatform(live) { complain = false }
        }
    }

    @ViewBuilder private var inputSections: some View {
        Section("Mở kiện thấy gì?") {
            LazyVGrid(columns: [GridItem(.flexible()), GridItem(.flexible())], spacing: 8) {
                ForEach(CloudOps.defects, id: \.self) { k in
                    Button { Haptics.tap(); kind = k } label: {
                        Text(k).font(.headline).frame(maxWidth: .infinity, minHeight: 46)
                            .background(kind == k ? Theme.danger : Theme.danger.opacity(0.10))
                            .foregroundColor(kind == k ? .white : Theme.danger)
                            .clipShape(RoundedRectangle(cornerRadius: 12, style: .continuous))
                    }
                    .buttonStyle(.plain)
                    .disabled(marked || busy)
                }
            }
        }
        Section("Ảnh làm bằng chứng") {
            if !shots.isEmpty {
                ScrollView(.horizontal, showsIndicators: false) {
                    HStack(spacing: 8) {
                        ForEach(shots) { s in
                            Image(uiImage: s.image).resizable().scaledToFill().frame(width: 84, height: 84)
                                .clipShape(RoundedRectangle(cornerRadius: 10, style: .continuous))
                                .overlay(alignment: .topTrailing) {
                                    if s.uploaded {
                                        Image(systemName: "checkmark.circle.fill").foregroundColor(Theme.success).padding(4)
                                    } else {
                                        Button { shots.removeAll { $0.id == s.id } } label: {
                                            Image(systemName: "xmark.circle.fill").foregroundColor(.white).shadow(radius: 2).padding(4)
                                        }
                                        .buttonStyle(.plain).disabled(busy).accessibilityLabel("Bỏ ảnh này")
                                    }
                                }
                        }
                    }
                }
            }
            if shots.count < Self.maxShots {
                if UIImagePickerController.isSourceTypeAvailable(.camera) {
                    Button { Haptics.tap(); showCamera = true } label: { Label("Chụp ảnh", systemImage: "camera.fill") }.disabled(busy)
                }
                PhotosPicker(selection: $picks, maxSelectionCount: Self.maxShots - shots.count, matching: .images) {
                    Label("Chọn ảnh có sẵn", systemImage: "photo.on.rectangle")
                }
                .disabled(busy)
            }
        }
        Section {
            TextField("Ghi thêm (không bắt buộc)", text: $note, axis: .vertical).lineLimit(1...3).disabled(marked || busy)
            Toggle("Đưa vào Khiếu nại", isOn: $complain).disabled(marked || busy || live.isComplaint)
        } footer: {
            if live.isComplaint { Text("Đơn này đã ở mục Khiếu nại.") }
        }
        if let error { Section { Text(error).foregroundColor(Theme.danger).font(.footnote) } }
        Section {
            Button { Task { await save() } } label: {
                HStack { Spacer(); if busy { ProgressView() } else { Text(marked ? "Gửi lại ảnh còn thiếu" : "Lưu").font(.headline) }; Spacer() }
            }
            .disabled(busy || kind.isEmpty)
            if marked { Button("Bỏ qua ảnh, xem nội dung khiếu nại") { done = true }.disabled(busy) }
        }
    }

    @ViewBuilder private var doneSections: some View {
        Section {
            Label("Đã đánh dấu: \(kind)" + (live.isComplaint || complain ? ", đã vào mục Khiếu nại" : ""), systemImage: "checkmark.circle.fill")
                .foregroundColor(Theme.success).font(.subheadline.bold())
        }
        Section("Nội dung gửi sàn") {
            Text(draft).font(.footnote).textSelection(.enabled)
            Button {
                Haptics.tap()
                UIPasteboard.general.string = draft
                copied = true
            } label: { Label(copied ? "Đã chép" : "Chép nội dung", systemImage: copied ? "checkmark" : "doc.on.doc") }
            Button { Haptics.tap(); sharing = true } label: {
                Label(shots.isEmpty ? "Chia sẻ nội dung" : "Chia sẻ / lưu ảnh và nội dung", systemImage: "square.and.arrow.up")
            }
        }
    }

    private func add(_ imgs: [UIImage]) {
        shots.append(contentsOf: imgs.prefix(max(0, Self.maxShots - shots.count)).map { Shot(image: $0) })
    }

    private func save() async {
        busy = true; error = nil
        defer { busy = false }
        if !marked {
            if let e = await engine.reportProblem(live, kind: kind, note: note, complain: complain) { error = e; return }
            marked = true
        }
        for s in shots where !s.uploaded {
            if await engine.uploadComplaintPhotos(live, images: [s.image]) == 1, let i = shots.firstIndex(where: { $0.id == s.id }) { shots[i].uploaded = true }
        }
        let left = shots.filter { !$0.uploaded }.count
        if left > 0 { error = "Đã lưu lỗi, còn \(left) ảnh chưa gửi được. Kiểm tra mạng rồi bấm gửi lại."; return }
        Haptics.medium()
        done = true
    }
}

/// Bảng chia sẻ của iPhone (gửi qua app khác, lưu ảnh vào máy).
struct ActivitySheet: UIViewControllerRepresentable {
    let items: [Any]
    func makeUIViewController(context: Context) -> UIActivityViewController { UIActivityViewController(activityItems: items, applicationActivities: nil) }
    func updateUIViewController(_ vc: UIActivityViewController, context: Context) {}
}
