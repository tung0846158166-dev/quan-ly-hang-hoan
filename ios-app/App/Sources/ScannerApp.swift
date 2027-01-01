import SwiftUI

@main
struct ScannerApp: App {
    @Environment(\.scenePhase) private var scenePhase
    @UIApplicationDelegateAdaptor(AppDelegate.self) private var appDelegate
    @StateObject private var engine = SyncEngine()
    @StateObject private var router = NotificationRouter.shared
    @State private var wasInBackground = false

    var body: some Scene {
        WindowGroup {
            ContentView()
                .environmentObject(engine)
                .environmentObject(engine.snapshot)
                .environmentObject(engine.photoManager)
                .environmentObject(router)
                .preferredColorScheme(.light)   // 24/12/2026: nền trắng + xanh kiểu Facebook
                .task {
                    router.store = engine.snapshot
                    // 02/12/2026: chế độ CHỤP ẢNH (CI giả lập): dữ liệu mẫu, không nối cloud. Chỉ bật bằng tham số khởi chạy.
                    if ScreenshotMode.isOn { engine.forceDemoForScreenshots(); router.tab = ScreenshotMode.tab; return }
                    engine.start(); engine.snapshot.refreshAuthorization()
                }
                .onChange(of: scenePhase) { phase in
                    if phase == .background {
                        wasInBackground = true
                        engine.handleBackground()
                    } else if phase == .inactive {
                        engine.flushPersist(background: true)
                    } else if wasInBackground {
                        wasInBackground = false
                        engine.handleForeground()
                    }
                }
        }
    }
}

struct ContentView: View {
    @EnvironmentObject var engine: SyncEngine
    @EnvironmentObject var store: SnapshotStore
    @EnvironmentObject var router: NotificationRouter
    @StateObject private var aiVM = AIChatViewModel()

    var body: some View {
        VStack(spacing: 0) {
            if store.isDemoMode {
                DemoModeBanner { engine.setDemoMode(false) }
            }
            if engine.cloudActive {
                // kết nối bình thường: không hiện thanh (Tổng quan đã có nhãn trạng thái); có vấn đề thì cảnh báo ở mọi tab
                if engine.cloudState != .connected && engine.cloudState != .syncing {
                    CloudStatusBar()
                }
                CloudReadOnlyBanner()
            }

            TabView(selection: $router.tab) {
                HomeView()
                    .tabItem { Label("Tổng quan", systemImage: "house.fill") }
                    .tag(NotificationRouter.homeTab)
                ScanView()
                    .tabItem { Label("Quét", systemImage: "barcode.viewfinder") }
                    .badge(engine.pendingCount)
                    .tag(NotificationRouter.scanTab)
                StockView()
                    .tabItem { Label("Kho", systemImage: "archivebox.fill") }
                    .tag(NotificationRouter.stockTab)
                OrdersView()
                    .tabItem { Label("Đơn", systemImage: "shippingbox.fill") }
                    .badge(store.overdueCount)
                    .tag(NotificationRouter.ordersTab)
                SettingsView()
                    .tabItem { Label("Cài đặt", systemImage: "gearshape.fill") }
                    .tag(NotificationRouter.settingsTab)
            }
            .tint(Theme.accent)
        }
        .environmentObject(aiVM)
        .onAppear { aiVM.bind(store); aiVM.bindEngine(engine); if ScreenshotMode.openAI { router.showAI = true } }
        .sheet(isPresented: $router.showAI) {
            // Cửa sổ chat dạng popup: kéo xuống để đóng; cuộc trò chuyện giữ nguyên khi đổi tab.
            AIChatView()
                .environmentObject(aiVM)
                .environmentObject(engine)
                .environmentObject(store)
                .environmentObject(engine.photoManager)
                .environmentObject(router)
                .presentationDetents([.medium, .large])
                .presentationDragIndicator(.visible)
        }
    }
}
