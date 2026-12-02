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
                .preferredColorScheme(.dark)   // 01/12/2026: luôn giao diện tối kính mờ xanh navy (giống máy tính)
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
    @State private var showAI = false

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
                    .safeAreaInset(edge: .bottom) { Color.clear.frame(height: 52) }   // chừa chỗ cho nút AI nổi
                    .tabItem { Label("Tổng quan", systemImage: "house.fill") }
                    .tag(NotificationRouter.homeTab)
                ScanView()
                    .safeAreaInset(edge: .bottom) { Color.clear.frame(height: 52) }   // chừa chỗ cho nút AI nổi
                    .tabItem { Label("Quét", systemImage: "barcode.viewfinder") }
                    .tag(NotificationRouter.scanTab)
                OrdersView()
                    .safeAreaInset(edge: .bottom) { Color.clear.frame(height: 52) }   // chừa chỗ cho nút AI nổi
                    .tabItem { Label("Đơn", systemImage: "shippingbox.fill") }
                    .badge(store.overdueCount)
                    .tag(NotificationRouter.ordersTab)
                HistoryView()
                    .safeAreaInset(edge: .bottom) { Color.clear.frame(height: 52) }   // chừa chỗ cho nút AI nổi
                    .tabItem { Label("Lịch sử", systemImage: "clock.arrow.circlepath") }
                    .badge(engine.pendingCount)
                    .tag(NotificationRouter.historyTab)
                SettingsView()
                    .safeAreaInset(edge: .bottom) { Color.clear.frame(height: 52) }   // chừa chỗ cho nút AI nổi
                    .tabItem { Label("Cài đặt", systemImage: "gearshape.fill") }
                    .tag(NotificationRouter.settingsTab)
            }
            .tint(Theme.accent)
            .overlay(alignment: .bottomTrailing) {
                // Nút ✨ hỏi AI: có ở mọi tab, nằm trên thanh tab.
                AIFloatingButton { Haptics.tap(); showAI = true }
                    .padding(.trailing, 10)
                    .padding(.bottom, 96)
            }
        }
        .environmentObject(aiVM)
        .onAppear { aiVM.bind(store); aiVM.bindEngine(engine); if ScreenshotMode.openAI { showAI = true } }
        .sheet(isPresented: $showAI) {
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
