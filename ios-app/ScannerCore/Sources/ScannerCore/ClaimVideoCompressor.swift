import AVFoundation
import Foundation

/// Nén video khiếu nại (chủ dự án 29/12/2026: mp4 gửi lên vừa nặng vừa lâu). Zip không giúp vì mp4 đã nén sẵn,
/// nên hạ chính tốc độ dữ liệu: 720p, 30 hình/giây, H.264 (máy tính và sàn nào cũng mở được), khoảng 12 MB một phút.
public enum ClaimVideoCompressor {
    public struct Failure: Error { public let reason: String }

    /// Khung hình sau khi nén: cạnh ngắn tối đa 720, không phóng to, số chẵn.
    public static func fit(_ size: CGSize, shortSide: CGFloat = 720) -> CGSize {
        let short = min(size.width, size.height)
        guard short > 0 else { return .zero }
        let k = min(1, shortSide / short)
        func even(_ v: CGFloat) -> CGFloat { max(2, (v * k / 2).rounded() * 2) }
        return CGSize(width: even(size.width), height: even(size.height))
    }

    public static func compress(_ source: URL, to out: URL) async throws {
        let asset = AVURLAsset(url: source)
        guard let track = try await asset.loadTracks(withMediaType: .video).first else { throw Failure(reason: "không có hình") }
        let (natural, turn, rate) = try await track.load(.naturalSize, .preferredTransform, .estimatedDataRate)
        let duration = try await asset.load(.duration)

        // Xoay đúng chiều quay, thu nhỏ, giảm còn 30 hình/giây, đưa màu HDR của iPhone về màu thường.
        let box = CGRect(origin: .zero, size: natural).applying(turn)
        let size = fit(CGSize(width: abs(box.width), height: abs(box.height)))
        guard size.width > 0 else { throw Failure(reason: "khung hình trống") }
        let layer = AVMutableVideoCompositionLayerInstruction(assetTrack: track)
        layer.setTransform(turn
            .concatenating(CGAffineTransform(translationX: -box.minX, y: -box.minY))
            .concatenating(CGAffineTransform(scaleX: size.width / abs(box.width), y: size.height / abs(box.height))), at: .zero)
        let part = AVMutableVideoCompositionInstruction()
        part.timeRange = CMTimeRange(start: .zero, duration: duration)
        part.layerInstructions = [layer]
        let scene = AVMutableVideoComposition()
        scene.instructions = [part]
        scene.renderSize = size
        scene.frameDuration = CMTime(value: 1, timescale: 30)
        scene.colorPrimaries = AVVideoColorPrimaries_ITU_R_709_2
        scene.colorTransferFunction = AVVideoTransferFunction_ITU_R_709_2
        scene.colorYCbCrMatrix = AVVideoYCbCrMatrix_ITU_R_709_2

        let reader = try AVAssetReader(asset: asset)
        let writer = try AVAssetWriter(outputURL: out, fileType: .mp4)
        writer.shouldOptimizeForNetworkUse = true

        let picture = AVAssetReaderVideoCompositionOutput(videoTracks: [track],
            videoSettings: [kCVPixelBufferPixelFormatTypeKey as String: Int(kCVPixelFormatType_420YpCbCr8BiPlanarVideoRange)])
        picture.videoComposition = scene
        picture.alwaysCopiesSampleData = false
        // Video gốc vốn đã nhẹ hơn mức này thì không làm nó nặng thêm.
        let bits = rate > 0 ? min(ClaimVideo.videoBitrate, max(200_000, Int(rate))) : ClaimVideo.videoBitrate
        let pictureIn = AVAssetWriterInput(mediaType: .video, outputSettings: [
            AVVideoCodecKey: AVVideoCodecType.h264,
            AVVideoWidthKey: Int(size.width), AVVideoHeightKey: Int(size.height),
            AVVideoCompressionPropertiesKey: [
                AVVideoAverageBitRateKey: bits,
                AVVideoMaxKeyFrameIntervalKey: 60,
                AVVideoProfileLevelKey: AVVideoProfileLevelH264HighAutoLevel,
            ] as [String: Any],
        ])
        var pairs: [(AVAssetReaderOutput, AVAssetWriterInput)] = [(picture, pictureIn)]

        if let sound = try await asset.loadTracks(withMediaType: .audio).first {
            let output = AVAssetReaderTrackOutput(track: sound, outputSettings: [
                AVFormatIDKey: kAudioFormatLinearPCM, AVSampleRateKey: 44_100, AVNumberOfChannelsKey: 1,
                AVLinearPCMBitDepthKey: 16, AVLinearPCMIsFloatKey: false, AVLinearPCMIsBigEndianKey: false, AVLinearPCMIsNonInterleaved: false,
            ])
            let input = AVAssetWriterInput(mediaType: .audio, outputSettings: [
                AVFormatIDKey: kAudioFormatMPEG4AAC, AVSampleRateKey: 44_100, AVNumberOfChannelsKey: 1, AVEncoderBitRateKey: ClaimVideo.audioBitrate,
            ])
            pairs.append((output, input))
        }
        for (output, input) in pairs {
            input.expectsMediaDataInRealTime = false
            guard reader.canAdd(output), writer.canAdd(input) else { throw Failure(reason: "không nối được luồng") }
            reader.add(output)
            writer.add(input)
        }
        guard reader.startReading() else { throw reader.error ?? Failure(reason: "không đọc được") }
        guard writer.startWriting() else { reader.cancelReading(); throw writer.error ?? Failure(reason: "không ghi được") }
        writer.startSession(atSourceTime: .zero)

        let pumps = pairs.enumerated().map { Pump(output: $1.0, input: $1.1, name: "claim-video-\($0)") }
        await withTaskGroup(of: Void.self) { group in
            // Một luồng ghi hỏng thì dừng luôn luồng kia, nếu không app chờ mãi ở "Đang nén video…".
            for pump in pumps { group.addTask { if await !pump.run() { pumps.forEach { $0.stop() } } } }
        }
        guard writer.status == .writing else {
            reader.cancelReading()
            throw writer.error ?? Failure(reason: "đầu ghi dừng giữa chừng")
        }
        guard reader.status == .completed else {
            writer.cancelWriting()
            throw reader.error ?? Failure(reason: "đọc dở dang")
        }
        await writer.finishWriting()
        guard writer.status == .completed else { throw writer.error ?? Failure(reason: "ghi dở dang") }
    }

    /// Chuyển từng khung từ đầu đọc sang đầu ghi; mỗi luồng một hàng đợi riêng.
    private final class Pump: @unchecked Sendable {
        private let output: AVAssetReaderOutput
        private let input: AVAssetWriterInput
        private let queue: DispatchQueue
        private var next: CheckedContinuation<Bool, Never>?
        private var done = false

        init(output: AVAssetReaderOutput, input: AVAssetWriterInput, name: String) {
            self.output = output
            self.input = input
            queue = DispatchQueue(label: name)
        }

        /// false = đầu ghi không nhận khung hình nữa.
        func run() async -> Bool {
            await withCheckedContinuation { (waiting: CheckedContinuation<Bool, Never>) in
                queue.async { [self] in
                    if done { waiting.resume(returning: true); return }
                    next = waiting
                    input.requestMediaDataWhenReady(on: queue) { [self] in
                        while !done, input.isReadyForMoreMediaData {
                            guard let sample = output.copyNextSampleBuffer() else { input.markAsFinished(); finish(true); return }
                            if !input.append(sample) { finish(false) }
                        }
                    }
                }
            }
        }

        func stop() { queue.async { [self] in finish(true) } }

        private func finish(_ ok: Bool) {   // chỉ gọi trên queue
            guard !done else { return }
            done = true
            next?.resume(returning: ok)
            next = nil
        }
    }
}
