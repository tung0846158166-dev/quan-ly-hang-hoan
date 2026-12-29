import AVFoundation
import AVKit
import CoreTransferable
import PhotosUI
import ScannerCore
import SwiftUI
import UIKit
import UniformTypeIdentifiers

/// Video chọn từ thư viện: chép ra tệp tạm (bản hệ thống đưa cho sẽ bị thu hồi ngay sau khi trả về).
struct PickedVideo: Transferable {
    let url: URL
    static var transferRepresentation: some TransferRepresentation {
        FileRepresentation(contentType: .movie) { SentTransferredFile($0.url) } importing: { received in
            PickedVideo(url: try ClaimVideoFile.keep(received.file))
        }
    }
}

extension PhotosPickerItem {
    var isMovie: Bool { supportedContentTypes.contains { $0.conforms(to: .movie) } }
}

/// Video đã nén, sẵn sàng gửi. Mã cố định nên gửi lại không sinh video trùng.
struct ReadyVideo: Identifiable {
    let id = ClaimVideo.newId()
    let url: URL
    let cover: UIImage?
}

struct ClaimVideoError: LocalizedError {
    let text: String
    var errorDescription: String? { text }
}

enum ClaimVideoFile {
    static func keep(_ source: URL) throws -> URL {
        let ext = source.pathExtension.isEmpty ? "mov" : source.pathExtension
        let copy = FileManager.default.temporaryDirectory.appendingPathComponent("claim-\(UUID().uuidString).\(ext)")
        try FileManager.default.copyItem(at: source, to: copy)
        return copy
    }

    /// Nén về MP4 dưới mức cloud nhận; xóa tệp gốc tạm khi xong.
    static func prepare(_ source: URL) async throws -> ReadyVideo {
        defer { try? FileManager.default.removeItem(at: source) }
        let asset = AVURLAsset(url: source)
        let seconds = try await asset.load(.duration).seconds
        let levels = ClaimVideo.levels(seconds: seconds)
        guard !levels.isEmpty else { throw ClaimVideoError(text: "Video dài quá \(Int(ClaimVideo.maxSeconds / 60)) phút. Cắt ngắn lại rồi chọn.") }
        let light = FileManager.default.temporaryDirectory.appendingPathComponent("claim-\(UUID().uuidString).mp4")
        if (try? await ClaimVideoCompressor.compress(source, to: light)) != nil, fits(light) {
            return ReadyVideo(url: light, cover: await cover(of: light))
        }
        try? FileManager.default.removeItem(at: light)
        let presets = [AVAssetExportPreset1280x720, AVAssetExportPreset960x540, AVAssetExportPreset640x480]
        for level in levels {
            guard let session = AVAssetExportSession(asset: asset, presetName: presets[level]) else { continue }
            let out = FileManager.default.temporaryDirectory.appendingPathComponent("claim-\(UUID().uuidString).mp4")
            session.outputURL = out
            session.outputFileType = .mp4
            session.shouldOptimizeForNetworkUse = true
            await session.export()
            if session.status == .completed, fits(out) {
                return ReadyVideo(url: out, cover: await cover(of: out))
            }
            try? FileManager.default.removeItem(at: out)
        }
        throw ClaimVideoError(text: "Không nén được video này. Quay ngắn hơn rồi thử lại.")
    }

    private static func fits(_ url: URL) -> Bool {
        let size = ((try? FileManager.default.attributesOfItem(atPath: url.path))?[.size] as? NSNumber)?.intValue ?? 0
        return size > 0 && size <= ClaimVideo.maxBytes
    }

    private static func cover(of url: URL) async -> UIImage? {
        await Task.detached(priority: .userInitiated) {
            let generator = AVAssetImageGenerator(asset: AVURLAsset(url: url))
            generator.appliesPreferredTrackTransform = true
            generator.maximumSize = CGSize(width: 480, height: 480)
            guard let image = try? generator.copyCGImage(at: .zero, actualTime: nil) else { return nil }
            return UIImage(cgImage: image)
        }.value
    }
}

/// Quay video bằng camera của iPhone, tối đa 60 giây.
struct CameraVideoPicker: UIViewControllerRepresentable {
    let onVideo: (URL) -> Void
    @Environment(\.dismiss) private var dismiss

    func makeCoordinator() -> Coordinator { Coordinator(onVideo: onVideo, dismiss: dismiss) }

    func makeUIViewController(context: Context) -> UIImagePickerController {
        let picker = UIImagePickerController()
        picker.sourceType = .camera
        picker.mediaTypes = [UTType.movie.identifier]
        picker.cameraCaptureMode = .video
        picker.videoQuality = .typeHigh
        picker.videoMaximumDuration = ClaimVideo.recordSeconds
        picker.delegate = context.coordinator
        return picker
    }

    func updateUIViewController(_ uiViewController: UIImagePickerController, context: Context) {}

    final class Coordinator: NSObject, UINavigationControllerDelegate, UIImagePickerControllerDelegate {
        let onVideo: (URL) -> Void
        let dismiss: DismissAction
        init(onVideo: @escaping (URL) -> Void, dismiss: DismissAction) { self.onVideo = onVideo; self.dismiss = dismiss }

        func imagePickerController(_ picker: UIImagePickerController, didFinishPickingMediaWithInfo info: [UIImagePickerController.InfoKey: Any]) {
            if let url = info[.mediaURL] as? URL, let copy = try? ClaimVideoFile.keep(url) { onVideo(copy) }
            dismiss()
        }
        func imagePickerControllerDidCancel(_ picker: UIImagePickerController) { dismiss() }
    }
}

struct PlayableVideo: Identifiable {
    let url: URL
    var id: String { url.path }
}

/// Xem video khiếu nại; chia sẻ được để gửi lên sàn.
struct ClaimVideoPlayer: View {
    let video: PlayableVideo
    @Environment(\.dismiss) private var dismiss
    @State private var player: AVPlayer?
    @State private var sharing = false

    var body: some View {
        NavigationStack {
            VideoPlayer(player: player)
                .ignoresSafeArea(edges: .bottom)
                .navigationTitle("Video khiếu nại")
                .navigationBarTitleDisplayMode(.inline)
                .toolbar {
                    ToolbarItem(placement: .navigationBarLeading) { Button("Đóng") { dismiss() } }
                    ToolbarItem(placement: .navigationBarTrailing) {
                        Button { player?.pause(); sharing = true } label: { Image(systemName: "square.and.arrow.up") }
                            .accessibilityLabel("Chia sẻ hoặc lưu video")
                    }
                }
        }
        .sheet(isPresented: $sharing) { ActivitySheet(items: [video.url]) }
        .onAppear { if player == nil { player = AVPlayer(url: video.url); player?.play() } }
        .onDisappear { player?.pause() }
    }
}
