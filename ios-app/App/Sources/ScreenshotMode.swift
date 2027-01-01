import Foundation

/// Tham số khởi chạy cho máy giả lập chụp ảnh giao diện (CI). Người dùng thật không bao giờ có các tham số này.
enum ScreenshotMode {
    static let args = ProcessInfo.processInfo.arguments
    static var isOn: Bool { args.contains("-screenshotDemo") }
    static var tab: Int { value("-tab").flatMap(Int.init) ?? 0 }
    static var openAI: Bool { isOn && args.contains("-openAI") }
    static var openDetail: Bool { isOn && args.contains("-openDetail") }
    static var openFilter: Bool { isOn && args.contains("-openFilter") }
    private static func value(_ key: String) -> String? {
        guard let i = args.firstIndex(of: key), i + 1 < args.count else { return nil }
        return args[i + 1]
    }
}
