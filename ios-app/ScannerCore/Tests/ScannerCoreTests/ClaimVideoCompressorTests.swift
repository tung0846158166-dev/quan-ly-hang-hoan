import AVFoundation
import XCTest
@testable import ScannerCore

final class ClaimVideoCompressorTests: XCTestCase {
    func testFitKeepsShapeAndNeverEnlarges() {
        XCTAssertEqual(ClaimVideoCompressor.fit(CGSize(width: 1920, height: 1080)), CGSize(width: 1280, height: 720))
        XCTAssertEqual(ClaimVideoCompressor.fit(CGSize(width: 2160, height: 3840)), CGSize(width: 720, height: 1280))
        XCTAssertEqual(ClaimVideoCompressor.fit(CGSize(width: 640, height: 480)), CGSize(width: 640, height: 480))
    }

    /// Video quay dọc (có tiếng, hình đổi liên tục nên khó nén): ra 720x1280, đủ thời lượng, còn tiếng, đúng dung lượng hẹn.
    func testCompressesPortraitVideoWithSound() async throws {
        let dir = FileManager.default.temporaryDirectory
        let source = dir.appendingPathComponent("src-\(UUID().uuidString).mov"), out = dir.appendingPathComponent("out-\(UUID().uuidString).mp4")
        let old = dir.appendingPathComponent("old-\(UUID().uuidString).mp4")
        // Dọn ở teardown, chỉ xóa tệp có thật: dọn bằng defer từng che mất lỗi thật (bản 172).
        addTeardownBlock { for u in [source, out, old] where FileManager.default.fileExists(atPath: u.path) { try? FileManager.default.removeItem(at: u) } }
        let seconds = 6
        do { try await makeVideo(source, seconds: seconds) } catch { XCTFail("DUNG VIDEO MAU: \(error)"); return }
        do { try await ClaimVideoCompressor.compress(source, to: out) } catch { XCTFail("NEN: \(error)"); return }

        let asset = AVURLAsset(url: out)
        let videoTracks = try await asset.loadTracks(withMediaType: .video)
        let video = try XCTUnwrap(videoTracks.first)
        let (size, turn) = try await video.load(.naturalSize, .preferredTransform)
        XCTAssertEqual(size, CGSize(width: 720, height: 1280))
        XCTAssertEqual(turn, .identity)
        let audio = try await asset.loadTracks(withMediaType: .audio)
        XCTAssertEqual(audio.count, 1)
        let length = try await asset.load(.duration).seconds
        XCTAssertEqual(length, Double(seconds), accuracy: 0.3)
        let bytes = fileSize(out)
        XCTAssertLessThan(bytes, seconds * (ClaimVideo.videoBitrate + ClaimVideo.audioBitrate) / 8 * 3 / 2)

        if let session = AVAssetExportSession(asset: AVURLAsset(url: source), presetName: AVAssetExportPreset1280x720) {
            session.outputURL = old
            session.outputFileType = .mp4
            await session.export()
        }
        print("DO-VIDEO \(seconds) giay: goc \(fileSize(source) / 1000) KB, cach cu \(fileSize(old) / 1000) KB, cach moi \(bytes / 1000) KB")
    }

    private func fileSize(_ url: URL) -> Int {
        ((try? FileManager.default.attributesOfItem(atPath: url.path))?[.size] as? NSNumber)?.intValue ?? 0
    }

    /// 1920x1080 kèm phép xoay 90 độ như iPhone quay dọc, kèm tiếng bíp.
    private func makeVideo(_ url: URL, seconds: Int) async throws {
        let w = 1920, h = 1080, fps = 30
        let writer = try AVAssetWriter(outputURL: url, fileType: .mov)
        let video = AVAssetWriterInput(mediaType: .video, outputSettings: [
            AVVideoCodecKey: AVVideoCodecType.h264, AVVideoWidthKey: w, AVVideoHeightKey: h,
            AVVideoCompressionPropertiesKey: [AVVideoAverageBitRateKey: 16_000_000] as [String: Any],
        ])
        video.transform = CGAffineTransform(a: 0, b: 1, c: -1, d: 0, tx: CGFloat(h), ty: 0)
        let adaptor = AVAssetWriterInputPixelBufferAdaptor(assetWriterInput: video, sourcePixelBufferAttributes: [
            kCVPixelBufferPixelFormatTypeKey as String: Int(kCVPixelFormatType_32BGRA), kCVPixelBufferWidthKey as String: w, kCVPixelBufferHeightKey as String: h,
        ])
        let audio = AVAssetWriterInput(mediaType: .audio, outputSettings: [
            AVFormatIDKey: kAudioFormatMPEG4AAC, AVSampleRateKey: 44_100, AVNumberOfChannelsKey: 1, AVEncoderBitRateKey: 64_000,
        ])
        writer.add(video)
        writer.add(audio)
        XCTAssertTrue(writer.startWriting())
        writer.startSession(atSourceTime: .zero)

        // Tiếng và hình ghi song song, bên nào hết thì báo xong ngay: đầu ghi tự cân hai bên, ghi lần lượt sẽ kẹt (bản 172, 173).
        async let sound: Void = {
            for tenth in 0..<(seconds * 10) {
                try await self.ready(audio, writer, at: tenth)
                XCTAssertTrue(audio.append(try self.beep(tenth)))
            }
            audio.markAsFinished()
        }()
        async let picture: Void = {
            for n in 0..<(seconds * fps) {
                try await self.ready(video, writer, at: n)
                var made: CVPixelBuffer?
                CVPixelBufferPoolCreatePixelBuffer(nil, try XCTUnwrap(adaptor.pixelBufferPool), &made)
                let buffer = try XCTUnwrap(made)
                CVPixelBufferLockBaseAddress(buffer, [])
                let base = try XCTUnwrap(CVPixelBufferGetBaseAddress(buffer)), stride = CVPixelBufferGetBytesPerRow(buffer)
                for y in 0..<h {   // sọc chéo trôi theo thời gian, mỗi khối 16 dòng một màu khác
                    memset(base + y * stride, Int32((y / 16 * 37 + n * 11) % 256), stride)
                    memset(base + y * stride + ((y * 3 + n * 40) % (w - 400)) * 4, Int32((n * 7 + y / 8) % 256), 1600)
                }
                CVPixelBufferUnlockBaseAddress(buffer, [])
                XCTAssertTrue(adaptor.append(buffer, withPresentationTime: CMTime(value: CMTimeValue(n), timescale: CMTimeScale(fps))))
            }
            video.markAsFinished()
        }()
        _ = try await (sound, picture)
        await writer.finishWriting()
        XCTAssertEqual(writer.status, .completed, "\(String(describing: writer.error))")
    }

    private func ready(_ input: AVAssetWriterInput, _ writer: AVAssetWriter, at n: Int) async throws {
        for _ in 0..<5000 {
            if input.isReadyForMoreMediaData { return }
            guard writer.status == .writing else { break }
            try await Task.sleep(nanoseconds: 2_000_000)
        }
        throw ClaimVideoCompressor.Failure(reason: "đầu ghi \(input.mediaType.rawValue) không nhận thêm ở phần thứ \(n), trạng thái \(writer.status.rawValue): \(String(describing: writer.error))")
    }

    private func beep(_ tenth: Int) throws -> CMSampleBuffer {
        let format = try XCTUnwrap(AVAudioFormat(commonFormat: .pcmFormatInt16, sampleRate: 44_100, channels: 1, interleaved: true))
        let pcm = try XCTUnwrap(AVAudioPCMBuffer(pcmFormat: format, frameCapacity: 4_410))
        pcm.frameLength = 4_410
        let data = try XCTUnwrap(pcm.int16ChannelData)
        for i in 0..<4_410 { data[0][i] = Int16(8000 * sin(Double(i) * 2 * .pi * 440 / 44_100)) }
        var timing = CMSampleTimingInfo(duration: CMTime(value: 1, timescale: 44_100), presentationTimeStamp: CMTime(value: CMTimeValue(tenth * 4_410), timescale: 44_100), decodeTimeStamp: .invalid)
        var sample: CMSampleBuffer?
        CMSampleBufferCreate(allocator: nil, dataBuffer: nil, dataReady: false, makeDataReadyCallback: nil, refcon: nil, formatDescription: format.formatDescription,
                             sampleCount: 4_410, sampleTimingEntryCount: 1, sampleTimingArray: &timing, sampleSizeEntryCount: 0, sampleSizeArray: nil, sampleBufferOut: &sample)
        let made = try XCTUnwrap(sample)
        XCTAssertEqual(CMSampleBufferSetDataBufferFromAudioBufferList(made, blockBufferAllocator: nil, blockBufferMemoryAllocator: nil, flags: 0, bufferList: pcm.audioBufferList), noErr)
        return made
    }
}
