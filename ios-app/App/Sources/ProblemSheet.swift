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
    private struct Clip: Identifiable { let video: ReadyVideo; var uploaded = false; var id: String { video.id } }
    @State private var shots: [Shot] = []
    @State private var clips: [Clip] = []
    @State private var preparing = 0         // số video đang nén
    @State private var showRecorder = false
    @State private var playing: PlayableVideo?
    @State private var complain = true
    @State private var showCamera = false
    @State private var picks: [PhotosPickerItem] = []
    @State private var busy = false
    @State private var marked = false        // đã ghi lỗi + khiếu nại lên cloud: gửi lại thì chỉ gửi ảnh còn thiếu
    @State private var done = false
    @State private var error: String?
    @State private var copied = false
    @State private var sharing = false
    @State private var edited: String?       // nội dung khiếu nại đã sửa tay
    @State private var saveText = ""
    @State private var saving = false

    private static let maxShots = 6
    private static let maxClips = 2
    private var live: OrderRow { store.row(byId: row.id) ?? row }
    private var draft: String { edited ?? ComplaintDraft.text(live, problem: kind, note: note) }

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
            .fullScreenCover(isPresented: $showRecorder) {
                CameraVideoPicker { url in Task { await addVideo(url) } }.ignoresSafeArea()
            }
            .fullScreenCover(item: $playing) { ClaimVideoPlayer(video: $0) }
            .sheet(isPresented: $sharing) { ActivitySheet(items: shareItems) }
            .onChange(of: picks) { items in
                guard !items.isEmpty else { return }
                picks = []
                Task {
                    var imgs: [UIImage] = []
                    for it in items where it.isMovie {
                        if let v = try? await it.loadTransferable(type: PickedVideo.self) { await addVideo(v.url) }
                        else { error = "Không đọc được video vừa chọn." }
                    }
                    for it in items where !it.isMovie { if let d = try? await it.loadTransferable(type: Data.self), let im = UIImage(data: d) { imgs.append(im) } }
                    add(imgs)
                }
            }
        }
        .interactiveDismissDisabled(busy || (!done && !(shots.isEmpty && clips.isEmpty)))   // khỏi lỡ tay vuốt mất ảnh vừa chụp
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
        Section {
            if !(shots.isEmpty && clips.isEmpty) {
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
                        ForEach(clips) { c in clipTile(c) }
                    }
                }
            }
            if preparing > 0 { HStack(spacing: 8) { ProgressView(); Text("Đang nén video…").font(.footnote).foregroundStyle(.secondary) } }
            if clips.count + preparing < Self.maxClips, UIImagePickerController.isSourceTypeAvailable(.camera) {
                Button { Haptics.tap(); showRecorder = true } label: { Label("Quay video", systemImage: "video.fill") }.disabled(busy)
            }
            if shots.count < Self.maxShots {
                if UIImagePickerController.isSourceTypeAvailable(.camera) {
                    Button { Haptics.tap(); showCamera = true } label: { Label("Chụp ảnh", systemImage: "camera.fill") }.disabled(busy)
                }
                PhotosPicker(selection: $picks, maxSelectionCount: Self.maxShots - shots.count, matching: .any(of: [.images, .videos])) {
                    Label("Chọn ảnh, video có sẵn", systemImage: "photo.on.rectangle")
                }
                .disabled(busy)
            }
        } header: { Text("Ảnh, video làm bằng chứng") } footer: {
            Text("Tối đa \(Self.maxShots) ảnh, \(Self.maxClips) video (quay tối đa 60 giây). Ảnh giữ mãi, video giữ \(ClaimVideo.keepDays) ngày.")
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
                HStack { Spacer(); if busy { ProgressView(); if let p = engine.videoUploadPercent { Text("Đang gửi video \(p)%").font(.footnote).monospacedDigit() } } else { Text(marked ? "Gửi lại phần còn thiếu" : "Lưu").font(.headline) }; Spacer() }
            }
            .disabled(busy || kind.isEmpty || preparing > 0)
            if marked { Button("Bỏ qua phần chưa gửi, xem nội dung khiếu nại") { done = true }.disabled(busy) }
        }
    }

    @ViewBuilder private var doneSections: some View {
        Section {
            Label("Đã đánh dấu: \(kind)" + (live.isComplaint || complain ? ", đã vào mục Khiếu nại" : ""), systemImage: "checkmark.circle.fill")
                .foregroundColor(Theme.success).font(.subheadline.bold())
        }
        Section {
            TextField("Nội dung", text: Binding(get: { draft }, set: { edited = $0; copied = false }), axis: .vertical).font(.footnote).lineLimit(3...12)
            if !(shots.isEmpty && clips.isEmpty) {
                Button {
                    Haptics.tap()
                    UIPasteboard.general.string = draft
                    copied = true; saving = true
                    Task {
                        let e = await ClaimSave.toLibrary(photos: shots.compactMap { $0.image.jpegData(compressionQuality: 0.9) }, videos: clips.map { $0.video.url })
                        saving = false
                        saveText = e ?? "Đã lưu \(shots.count) ảnh, \(clips.count) video vào Ảnh và chép nội dung"
                    }
                } label: { Label(saving ? "Đang lưu…" : "Lưu ảnh, video và chép nội dung", systemImage: "square.and.arrow.down").font(.headline) }
                .disabled(saving)
                if !saveText.isEmpty { Text(saveText).font(.footnote).foregroundStyle(.secondary) }
            }
            Button {
                Haptics.tap()
                UIPasteboard.general.string = draft
                copied = true
            } label: { Label(copied ? "Đã chép" : "Chép nội dung", systemImage: copied ? "checkmark" : "doc.on.doc") }
            Button { Haptics.tap(); sharing = true } label: {
                Label(shots.isEmpty && clips.isEmpty ? "Chia sẻ nội dung" : "Chia sẻ ảnh, video và nội dung", systemImage: "square.and.arrow.up")
            }
        } header: { Text("Nội dung gửi sàn") } footer: {
            Text("\(draft.count)/500 ký tự. Chạm vào nội dung để sửa trước khi chép.").foregroundColor(draft.count >= 500 ? Theme.danger : .secondary)
        }
    }

    private var shareItems: [Any] {
        let photos: [Any] = shots.map { $0.image }, videos: [Any] = clips.map { $0.video.url }
        return [draft as Any] + photos + videos
    }

    private func clipTile(_ c: Clip) -> some View {
        Button { playing = PlayableVideo(url: c.video.url) } label: {
            ZStack {
                if let img = c.video.cover { Image(uiImage: img).resizable().scaledToFill() } else { Color.black }
                Image(systemName: "play.circle.fill").font(.title).foregroundColor(.white).shadow(radius: 2)
            }
            .frame(width: 84, height: 84)
            .clipShape(RoundedRectangle(cornerRadius: 10, style: .continuous))
        }
        .buttonStyle(.plain)
        .accessibilityLabel("Xem video")
        .overlay(alignment: .topTrailing) {
            if c.uploaded {
                Image(systemName: "checkmark.circle.fill").foregroundColor(Theme.success).padding(4)
            } else {
                Button { clips.removeAll { $0.id == c.id } } label: {
                    Image(systemName: "xmark.circle.fill").foregroundColor(.white).shadow(radius: 2).padding(4)
                }
                .buttonStyle(.plain).disabled(busy).accessibilityLabel("Bỏ video này")
            }
        }
    }

    private func addVideo(_ url: URL) async {
        guard clips.count + preparing < Self.maxClips else { error = "Tối đa \(Self.maxClips) video một đơn."; return }
        preparing += 1; error = nil
        defer { preparing -= 1 }
        do { clips.append(Clip(video: try await ClaimVideoFile.prepare(url))) }
        catch let e as ClaimVideoError { error = e.text }
        catch { self.error = "Không đọc được video này." }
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
        for c in clips where !c.uploaded {
            if let e = await engine.uploadComplaintVideo(live, video: c.video) { error = "Đã lưu lỗi và ảnh, video chưa gửi được: \(e)"; return }
            if let i = clips.firstIndex(where: { $0.id == c.id }) { clips[i].uploaded = true }
        }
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
