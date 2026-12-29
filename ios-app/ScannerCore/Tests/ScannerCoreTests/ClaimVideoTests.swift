import XCTest
@testable import ScannerCore

final class ClaimVideoTests: XCTestCase {
    func testIdsAreAcceptedByTheCloudAndToldApartFromPhotos() {
        let id = ClaimVideo.newId()
        XCTAssertTrue(id.hasPrefix("kn-video-"))
        XCTAssertNotNil(id.range(of: "^[A-Za-z0-9_-]{6,80}$", options: .regularExpression))
        XCTAssertTrue(ClaimVideo.isVideo(id))
        XCTAssertFalse(ClaimVideo.isVideo(CloudOps.complaintPhotoId()))
        XCTAssertEqual(ClaimVideo.countText(["kn-1", "p_2", id]), "2 ảnh, 1 video")
        XCTAssertEqual(ClaimVideo.countText([id]), "1 video")
    }

    func testLongerVideosStartAtASmallerSize() {
        XCTAssertLessThan(Int(ClaimVideo.maxSeconds) * (ClaimVideo.videoBitrate + ClaimVideo.audioBitrate) / 8, ClaimVideo.maxBytes * 9 / 10)
        XCTAssertEqual(ClaimVideo.levels(seconds: 20), [0, 1, 2])
        XCTAssertEqual(ClaimVideo.levels(seconds: 60), [1, 2])
        XCTAssertEqual(ClaimVideo.levels(seconds: 170), [2])
        XCTAssertEqual(ClaimVideo.levels(seconds: 181), [])
        XCTAssertEqual(ClaimVideo.levels(seconds: 0), [])
    }

    func testEveryDefectHasAStockOutcome() {
        XCTAssertEqual(CloudOps.defects.map(ReturnDefect.outcome(for:)), ["claim", "claim", "dirty", "dirty", "claim"])
        XCTAssertTrue(ReturnDefect.shouldMark(current: ""))
        XCTAssertFalse(ReturnDefect.shouldMark(current: "Rách"))
    }

    func testVideoFileKeepsAPlayableExtension() {
        let dir = URL(fileURLWithPath: "/tmp/x")
        XCTAssertEqual(CloudPhotoFiles.url(dir: dir, photoId: "kn-video-ab", thumb: false).pathExtension, "mp4")
        XCTAssertEqual(CloudPhotoFiles.url(dir: dir, photoId: "kn-video-ab", thumb: true).pathExtension, "img")
        XCTAssertEqual(CloudPhotoFiles.url(dir: dir, photoId: "kn-ab", thumb: false).pathExtension, "img")
    }
}
