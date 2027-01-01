import SwiftUI
import UserNotifications
import ScannerCore

/// Điều hướng toàn app: tab mặc định là Tổng quan (0), nhảy lọc sang màn Đơn, và mở chi tiết từ thông báo.
@MainActor
final class NotificationRouter: ObservableObject {
    static let shared = NotificationRouter()
    static let homeTab = 0
    static let scanTab = 1
    static let ordersTab = 2
    static let stockTab = 3
    static let settingsTab = 4

    @Published var tab = 0
    @Published var openRow: OrderRow?
    @Published var showNotifications = false
    @Published var showAI = false
    @Published var pendingOrdersFilter: OrderFilter?
    @Published var pendingOrdersPlatform: String?
    var pendingOrdersKind: OrderKind = .returns
    private var pendingRowId: String?

    var store: SnapshotStore? { didSet { resolvePending() } }

    /// Mở tab Đơn với bộ lọc và/hoặc sàn chỉ định từ màn Tổng quan.
    func openOrders(filter: OrderFilter, platform: String? = nil, kind: OrderKind = .returns) {
        pendingOrdersPlatform = platform
        pendingOrdersKind = kind
        pendingOrdersFilter = filter
        tab = Self.ordersTab
    }

    /// `rowId` rỗng (thông báo tóm tắt hằng ngày) thì mở màn Thông báo; có `rowId` thì mở luôn chi tiết đơn.
    func handle(rowId: String?) {
        tab = Self.homeTab
        showNotifications = true
        pendingRowId = rowId
        resolvePending()
    }

    private func resolvePending() {
        guard let rid = pendingRowId, let store = store else { return }
        if let r = store.row(byId: rid) { openRow = r; pendingRowId = nil }
        else if !store.rows.isEmpty { pendingRowId = nil }   // đơn không còn trong danh sách
    }
}

final class AppDelegate: NSObject, UIApplicationDelegate, UNUserNotificationCenterDelegate {
    func application(_ application: UIApplication, didFinishLaunchingWithOptions launchOptions: [UIApplication.LaunchOptionsKey: Any]? = nil) -> Bool {
        UNUserNotificationCenter.current().delegate = self
        Theme.applyGlassAppearance()   // 01/12/2026: thanh tab / tiêu đề kính mờ navy
        return true
    }

    /// Đang mở app vẫn hiện banner.
    func userNotificationCenter(_ center: UNUserNotificationCenter, willPresent notification: UNNotification,
                                withCompletionHandler completionHandler: @escaping (UNNotificationPresentationOptions) -> Void) {
        completionHandler([.banner, .list, .sound])
    }

    func userNotificationCenter(_ center: UNUserNotificationCenter, didReceive response: UNNotificationResponse,
                                withCompletionHandler completionHandler: @escaping () -> Void) {
        let rid = response.notification.request.content.userInfo["rowId"] as? String
        let claim = response.notification.request.identifier.hasPrefix("claim-")   // nhắc khiếu nại 8 giờ sáng: mở thẳng danh sách Cần khiếu nại
        Task { @MainActor in
            if claim { NotificationRouter.shared.openOrders(filter: .needClaim) } else { NotificationRouter.shared.handle(rowId: rid) }
        }
        completionHandler()
    }
}
