import SwiftUI
import Security
import ScannerCore

/// Khóa API lưu trong Keychain của điện thoại (không đồng bộ iCloud, không vào bản sao lưu), không bao giờ hiện lại trên màn hình.
enum AIKeychain {
    private static let service = "qlhh.ai"

    static func load(_ account: String) -> String? {
        let q: [String: Any] = [kSecClass as String: kSecClassGenericPassword,
                                kSecAttrService as String: service,
                                kSecAttrAccount as String: account,
                                kSecReturnData as String: true,
                                kSecMatchLimit as String: kSecMatchLimitOne]
        var out: AnyObject?
        guard SecItemCopyMatching(q as CFDictionary, &out) == errSecSuccess,
              let data = out as? Data,
              let s = String(data: data, encoding: .utf8),
              !s.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty else { return nil }
        return s
    }

    static func save(_ account: String, _ value: String) {
        let v = value.trimmingCharacters(in: .whitespacesAndNewlines)
        if v.isEmpty { delete(account); return }
        delete(account)
        let q: [String: Any] = [kSecClass as String: kSecClassGenericPassword,
                                kSecAttrService as String: service,
                                kSecAttrAccount as String: account,
                                kSecValueData as String: Data(v.utf8),
                                kSecAttrAccessible as String: kSecAttrAccessibleAfterFirstUnlockThisDeviceOnly]
        SecItemAdd(q as CFDictionary, nil)
    }

    static func delete(_ account: String) {
        let q: [String: Any] = [kSecClass as String: kSecClassGenericPassword,
                                kSecAttrService as String: service,
                                kSecAttrAccount as String: account]
        SecItemDelete(q as CFDictionary)
    }
}

/// Bản chụp danh sách đơn cho công cụ AI chạy nền (khóa khi đọc/ghi, tránh đọc dữ liệu giao diện từ luồng khác).
final class AIRowsBox: @unchecked Sendable {
    private let lock = NSLock()
    private var rows: [OrderRow] = []
    func set(_ r: [OrderRow]) { lock.lock(); rows = r; lock.unlock() }
    func get() -> [OrderRow] { lock.lock(); defer { lock.unlock() }; return rows }
}

/// Dữ kiện (tình trạng kết nối, lịch sử quét) chụp trên luồng chính cho công cụ AI chạy nền.
final class AIFactsBox: @unchecked Sendable {
    private let lock = NSLock()
    private var statusFacts: [String: Any] = [:]
    private var scanFacts: [[String: Any]] = []
    private var stockSkus: [CloudStockSku] = []
    func setStock(_ s: [CloudStockSku]) { lock.lock(); stockSkus = s; lock.unlock() }
    func stock() -> [CloudStockSku] { lock.lock(); defer { lock.unlock() }; return stockSkus }
    func set(status: [String: Any], scans: [[String: Any]]) { lock.lock(); statusFacts = status; scanFacts = scans; lock.unlock() }
    func status() -> [String: Any] { lock.lock(); defer { lock.unlock() }; return statusFacts }
    func scans() -> [[String: Any]] { lock.lock(); defer { lock.unlock() }; return scanFacts }
}

struct AIMessage: Identifiable {
    let id = UUID()
    let isUser: Bool
    let text: String
    var refs: [AIOrderRef] = []
    /// Giờ gửi (câu hỏi) hoặc giờ nhận (câu trả lời).
    var time: Date = Date()
    /// Với câu trả lời: thời gian chờ AI (giây).
    var elapsed: TimeInterval = 0

    var isError: Bool { !isUser && text.hasPrefix("⚠") }

    /// Giờ hiển thị: hôm nay chỉ giờ:phút:giây, ngày khác thêm ngày/tháng.
    var timeText: String {
        let f = DateFormatter()
        f.locale = Locale(identifier: "vi_VN")
        f.dateFormat = Calendar.current.isDateInToday(time) ? "HH:mm:ss" : "dd/MM HH:mm:ss"
        return f.string(from: time)
    }

    var caption: String {
        if isUser { return timeText }
        guard elapsed >= 0.5 else { return timeText }
        let s = String(format: "%.1f", elapsed).replacingOccurrences(of: ".", with: ",")
        return timeText + " · trả lời sau " + s + " giây"
    }
}

@MainActor
final class AIChatViewModel: ObservableObject {
    @Published var messages: [AIMessage] = []
    @Published var input = ""
    @Published var isBusy = false
    @Published var status = ""
    @Published var hasKey = false
    /// Đã ghép cloud và đã hỏi được cloud: AI đi qua cổng AI của cloud (khóa chỉ nằm trên cloud), khóa trên điện thoại không dùng.
    @Published var usesCloud = false
    private var cloudAI: CloudAIStatus?

    @Published var groqModels: String
    @Published var geminiModels: String
    @Published var nvidiaModels: String
    @Published var cloudflareModels: String

    private var service: AIChatService?
    private var tools: AIOrderTools?
    private weak var store: SnapshotStore?
    private let rowsBox = AIRowsBox()
    private let factsBox = AIFactsBox()
    private weak var engine: SyncEngine?

    init() {
        groqModels = UserDefaults.standard.string(forKey: "ai.models.groq") ?? AIEndpoint.defaultGroqModels
        geminiModels = AIEndpoint.cleanGeminiModels(UserDefaults.standard.string(forKey: "ai.models.gemini") ?? AIEndpoint.defaultGeminiModels)
        nvidiaModels = AIEndpoint.cleanModels(provider: "nvidia", UserDefaults.standard.string(forKey: "ai.models.nvidia") ?? AIEndpoint.defaultNvidiaModels)
        cloudflareModels = AIEndpoint.cleanModels(provider: "cloudflare", UserDefaults.standard.string(forKey: "ai.models.cloudflare") ?? AIEndpoint.defaultCloudflareModels)
        refreshKeys()
        status = "Ghép cloud (Cài đặt → Cloud) để dùng trợ lý AI."
    }

    func bind(_ store: SnapshotStore) { self.store = store }
    func bindEngine(_ engine: SyncEngine) {
        self.engine = engine
        Task { await refreshCloudAI() }
    }

    /// Hỏi cloud có khóa AI nào (khi đã ghép). Lỗi mạng thì giữ trạng thái cũ.
    func refreshCloudAI() async {
        guard let e = engine, e.cloudActive, let api = e.cloud.currentAPI else {
            if usesCloud { usesCloud = false; cloudAI = nil; service = nil; refreshKeys() }
            return
        }
        guard let st = try? await api.aiStatus() else { return }
        cloudAI = st
        usesCloud = true
        service = nil
        refreshKeys()
        status = hasKey ? "Sẵn sàng (AI dùng khóa trên cloud). Hãy hỏi về đơn hàng của bạn."
                        : "Cloud chưa có khóa AI: chủ cửa hàng đặt khóa Groq/Google trên cloud."
    }

    private func refreshKeys() {
        // chỉ dùng AI qua cloud (khóa nằm trên cloud); khóa cũ trên máy không dùng nữa
        hasKey = usesCloud && (cloudAI?.any ?? false)
    }

    private func endpoints() -> [AIEndpoint] {
        if usesCloud, let c = cloudAI {
            return engine?.cloud.currentAPI?.aiEndpoints(c, groqModels: groqModels, geminiModels: geminiModels,
                                                          nvidiaModels: nvidiaModels, cloudflareModels: cloudflareModels) ?? []
        }
        return []   // chưa ghép / chưa hỏi được cloud: không có AI
    }

    private func ensureService() -> AIChatService? {
        if let s = service { return s }
        let eps = endpoints()
        if eps.isEmpty { return nil }
        let box = rowsBox
        let fbox = factsBox
        let t = AIOrderTools(rows: { box.get() }, statusProvider: { fbox.status() }, scanHistory: { fbox.scans() }, stockProvider: { fbox.stock() })
        tools = t
        let timeout = TimeInterval((usesCloud ? cloudAI?.timeoutSec : nil).flatMap { $0 > 0 ? $0 : nil } ?? 45)
        let s = AIChatService(transport: URLSessionAITransport(timeout: timeout), endpoints: eps, tools: t)
        service = s
        return s
    }

    /// Chế độ cloud: tóm tắt thứ tự dự phòng do cloud quản lý.
    var cloudOrderSummary: String {
        guard usesCloud, let c = cloudAI, !c.order.isEmpty else { return "" }
        let names = ["xkiro": "xKiro", "groq": "Groq", "gemini": "Google", "nvidia": "NVIDIA", "cloudflare": "Cloudflare"]
        return "Thứ tự dự phòng: " + c.order.map { names[$0] ?? $0 }.joined(separator: " → ")
            + (c.timeoutSec > 0 ? ". Mỗi mô hình chờ tối đa \(c.timeoutSec) giây." : ".")
    }

    var canSend: Bool { hasKey && !isBusy && !input.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty }

    func send(_ preset: String? = nil) {
        let typed = (preset ?? input).trimmingCharacters(in: .whitespacesAndNewlines)
        guard !typed.isEmpty, !isBusy, let svc = ensureService() else { return }
        // câu tắt ("đỏ sp", "về hn"...): đổi thành câu đầy đủ ngay trên máy, hiện "Hiểu là" để người hỏi thấy máy hiểu thế nào
        let full = AIShorthand.expand(typed)
        let q = full ?? typed
        let shown = full.map { typed + "\n↳ Hiểu là: " + $0 } ?? typed
        rowsBox.set(store?.rows ?? [])   // chụp danh sách đơn ngay trên luồng chính; công cụ chạy nền chỉ đọc bản chụp này
        factsBox.set(status: currentStatus(), scans: currentScans())
        input = ""
        let started = Date()
        messages.append(AIMessage(isUser: true, text: shown, time: started))
        isBusy = true
        status = "Đang hỏi AI..."
        Task {
            do {
                // sổ kho lấy từ cloud trước khi hỏi (công cụ kho chạy nền chỉ đọc bản chụp này); lỗi mạng thì bỏ qua, AI nói chưa có sổ kho
                if let snap = await engine?.stockSnapshot() { factsBox.setStock(snap.skus) }
                let a = try await svc.ask(q)
                let done = Date()
                messages.append(AIMessage(isUser: false, text: a.text, refs: a.refs, time: done, elapsed: done.timeIntervalSince(started)))
                status = "Sẵn sàng."
            } catch {
                let msg = (error as? AIError)?.message ?? error.localizedDescription
                messages.append(AIMessage(isUser: false, text: "⚠ " + msg, time: Date()))
                status = "Lỗi."
            }
            isBusy = false
        }
    }

    func row(for ref: AIOrderRef) -> OrderRow? { tools?.row(forId: ref.id) }

    /// Tình trạng kết nối và danh sách (cho công cụ system_status). Không chứa mã phòng hay khóa.
    private func currentStatus() -> [String: Any] {
        var d: [String: Any] = [:]
        if let e = engine {
            if e.cloudActive {
                d["cloudConnection"] = CloudStatusText.label(e.cloudState)
                d["note"] = "Dữ liệu lấy trực tiếp từ cloud; không cần kết nối máy tính."
            } else {
                d["pcConnection"] = e.channelUp ? "đang kết nối" : "chưa kết nối"
                d["mqttConnected"] = e.mqttConnected
                d["ntfyConnected"] = e.sseConnected
            }
            d["pendingScans"] = e.pendingCount
        }
        if let s = store {
            d["listRows"] = s.rows.count
            d["notificationsAllowed"] = s.notificationsAllowed
            d["demoMode"] = s.isDemoMode
            if let u = s.updatedAt {
                let f = DateFormatter()
                f.locale = Locale(identifier: "vi_VN")
                f.dateFormat = "dd/MM/yyyy HH:mm"
                d["listUpdatedAt"] = f.string(from: u)
            } else {
                d["listUpdatedAt"] = "chưa nhận danh sách"
            }
        }
        d["appVersion"] = Bundle.main.infoDictionary?["CFBundleShortVersionString"] as? String ?? ""
        return d
    }

    /// Các lượt quét gần đây (mới nhất trước) cho công cụ scan_history.
    private func currentScans() -> [[String: Any]] {
        guard let e = engine else { return [] }
        let sorted = e.items.sorted { $0.time > $1.time }
        var out: [[String: Any]] = []
        for it in sorted.prefix(200) {
            var o: [String: Any] = [:]
            o["time"] = it.time
            o["code"] = it.code
            o["kind"] = String(describing: it.kind)
            o["status"] = String(describing: it.status)
            o["detail"] = it.detail
            o["confirmed"] = it.scanConfirmed
            out.append(o)
        }
        return out
    }

    func newChat() {
        messages.removeAll()
        service?.reset()
        status = hasKey ? "Đã bắt đầu cuộc trò chuyện mới." : status
    }

    /// Lưu khóa (nếu nhập) và danh sách mô hình, rồi thử kết nối thật từng mô hình.
    func saveSettings(groqKey: String, geminiKey: String, nvidiaKey: String = "") {
        if !groqKey.trimmingCharacters(in: .whitespaces).isEmpty { AIKeychain.save("groq", groqKey) }
        if !geminiKey.trimmingCharacters(in: .whitespaces).isEmpty { AIKeychain.save("gemini", geminiKey) }
        if !nvidiaKey.trimmingCharacters(in: .whitespaces).isEmpty { AIKeychain.save("nvidia", nvidiaKey) }
        if nvidiaModels.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty { nvidiaModels = AIEndpoint.defaultNvidiaModels }
        if cloudflareModels.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty { cloudflareModels = AIEndpoint.defaultCloudflareModels }
        UserDefaults.standard.set(nvidiaModels, forKey: "ai.models.nvidia")
        UserDefaults.standard.set(cloudflareModels, forKey: "ai.models.cloudflare")
        if groqModels.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty { groqModels = AIEndpoint.defaultGroqModels }
        if geminiModels.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty { geminiModels = AIEndpoint.defaultGeminiModels }
        UserDefaults.standard.set(groqModels, forKey: "ai.models.groq")
        UserDefaults.standard.set(geminiModels, forKey: "ai.models.gemini")
        service = nil
        refreshKeys()
        guard hasKey else { status = "Chưa có khóa API."; return }
        let eps = endpoints()
        isBusy = true
        status = "Đang thử kết nối từng mô hình..."
        Task {
            let t = AIOrderTools(rows: { [] })
            let results = await AIChatService(endpoints: eps, tools: t).testAll()
            let ok = results.filter { $0.error == nil }.count
            let lines = results.map { ($0.error == nil ? "✓ " : "✗ ") + $0.label + ($0.error.map { ": " + $0 } ?? "") }
            status = (ok > 0 ? "Dùng được \(ok)/\(results.count) mô hình." : "Không mô hình nào dùng được.") + "\n" + lines.joined(separator: "\n")

            isBusy = false
        }
    }

    func forgetKeys() {
        AIKeychain.delete("groq")
        AIKeychain.delete("gemini")
        AIKeychain.delete("nvidia")
        service = nil
        refreshKeys()
        status = "Đã xóa các khóa API khỏi điện thoại này."
    }
}

/// Cửa sổ chat dạng popup (bảng trượt) mở từ nút ✨ nổi. Dùng chung một AIChatViewModel của cả app, nên cuộc trò chuyện còn nguyên khi đổi tab.
struct AIChatView: View {
    @EnvironmentObject var store: SnapshotStore
    @EnvironmentObject var vm: AIChatViewModel
    @EnvironmentObject var router: NotificationRouter
    @Environment(\.dismiss) private var dismiss
    @State private var openRow: OrderRow?
    @FocusState private var focused: Bool

    /// Nút hỏi nhanh bằng chữ tắt (chủ dự án 26/11/2026); máy tự đổi thành câu đầy đủ trước khi gửi AI.
    private let suggestions = AIShorthand.quickAsks

    var body: some View {
        NavigationStack {
            VStack(spacing: 0) {
                chatHeader
                messagesScroll
                statusLine
                inputBar
            }
            .background(AIChatStyle.page.ignoresSafeArea())
            .toolbar(.hidden, for: .navigationBar)
            .sheet(item: $openRow) { row in DetailView(row: row) }
            .onAppear { vm.bind(store); Task { await vm.refreshCloudAI() } }
        }
    }

    /// 02/12/2026: đầu khung chat navy giống bản máy tính đã chốt.
    private var chatHeader: some View {
        HStack(spacing: 10) {
            AIAvatar()
            VStack(alignment: .leading, spacing: 1) {
                Text("Trợ lý AI").font(.headline.bold()).foregroundColor(.white)
                HStack(spacing: 5) {
                    Circle().fill(vm.hasKey ? Theme.success : Theme.warning).frame(width: 7, height: 7)
                    Text(vm.hasKey ? "Sẵn sàng · chỉ đọc dữ liệu" : "Chưa có khóa API")
                        .font(.caption).foregroundColor(.white.opacity(0.75))
                }
            }
            Spacer()
            Button { vm.newChat() } label: {
                Image(systemName: "square.and.pencil").font(.system(size: 15, weight: .semibold))
                    .foregroundColor(.white).frame(width: 34, height: 34)
                    .background(Circle().fill(Color.white.opacity(0.14)))
            }
            .disabled(vm.messages.isEmpty)
            .accessibilityLabel("Cuộc trò chuyện mới")
            Button { dismiss() } label: {
                Image(systemName: "xmark").font(.system(size: 14, weight: .bold))
                    .foregroundColor(.white).frame(width: 34, height: 34)
                    .background(Circle().fill(Color.white.opacity(0.14)))
            }
            .accessibilityLabel("Đóng")
        }
        .padding(.horizontal, 16)
        .padding(.vertical, 12)
        .background(
            LinearGradient(colors: [Color(Theme.navyDeep), Color(red: 0.129, green: 0.212, blue: 0.388)],
                           startPoint: .topLeading, endPoint: .bottomTrailing)
                .ignoresSafeArea(edges: .top)
        )
    }

    private var messagesScroll: some View {
        ScrollViewReader { proxy in
            ScrollView {
                LazyVStack(alignment: .leading, spacing: 10) {
                    if !vm.hasKey { keyNotice }
                    if vm.messages.isEmpty { emptyState }
                    ForEach(vm.messages) { m in
                        AIMessageRow(message: m) { ref in
                            if let row = vm.row(for: ref) { openRow = row }
                        }
                        .id(m.id)
                    }
                    if vm.isBusy { AITypingBubble() }
                }
                .padding(14)
            }
            .scrollDismissesKeyboard(.interactively)
            .onChange(of: vm.messages.count) { _ in
                if let last = vm.messages.last {
                    withAnimation { proxy.scrollTo(last.id, anchor: .bottom) }
                }
            }
        }
    }

    private var keyNotice: some View {
        VStack(alignment: .leading, spacing: 8) {
            Text("Chưa có khóa API. Hãy nhập khóa Groq và/hoặc Google trong Cài đặt.")
                .font(.subheadline)
            Button("Mở Cài đặt trợ lý AI") {
                dismiss()
                router.tab = NotificationRouter.settingsTab
            }
            .font(.subheadline.bold())
        }
        .padding(12)
        .frame(maxWidth: .infinity, alignment: .leading)
        .background(Color.yellow.opacity(0.22))
        .clipShape(RoundedRectangle(cornerRadius: 10))
    }

    private var emptyState: some View {
        VStack(alignment: .leading, spacing: 8) {
            Text("AI chỉ ĐỌC dữ liệu, không sửa gì. Tên, số điện thoại, địa chỉ người nhận được ẩn, không gửi ra ngoài. Dữ liệu lấy từ cloud (bản đồng bộ gần nhất).")
                .font(.footnote)
                .foregroundColor(.secondary)
            Text("Hỏi nhanh (chạm để hỏi):")
                .font(.footnote.bold())
                .padding(.top, 6)
            LazyVGrid(columns: [GridItem(.flexible(), spacing: 8), GridItem(.flexible(), spacing: 8)], alignment: .leading, spacing: 8) {
                ForEach(suggestions, id: \.self) { s in
                    suggestionButton(s)
                }
            }
            Text(AIShorthand.inputHint)
                .font(.caption)
                .foregroundColor(.secondary)
                .padding(.top, 4)
        }
    }

    private func suggestionButton(_ s: AIQuickAsk) -> some View {
        Button {
            vm.send(s.short)
        } label: {
            VStack(alignment: .leading, spacing: 1) {
                Text(s.short).font(.subheadline.bold()).foregroundColor(AIChatStyle.ink)
                Text(s.meaning).font(.caption).foregroundColor(.secondary).lineLimit(2)
            }
            .frame(maxWidth: .infinity, minHeight: 46, alignment: .leading)
            .padding(.horizontal, 12)
            .padding(.vertical, 9)
            .background(AIChatStyle.bubble)
            .clipShape(RoundedRectangle(cornerRadius: 14))
            .overlay(RoundedRectangle(cornerRadius: 14).stroke(AIChatStyle.border, lineWidth: 1))
        }
        .disabled(!vm.hasKey || vm.isBusy)
    }

    private var statusLine: some View {
        Text(vm.status)
            .font(.caption)
            .foregroundColor(.secondary)
            .frame(maxWidth: .infinity, alignment: .leading)
            .padding(.horizontal, 14)
            .padding(.top, 4)
    }

    private var inputBar: some View {
        HStack(spacing: 8) {
            TextField("Hỏi về đơn hàng... (gõ tắt: đỏ, về hn, chờ sp)", text: $vm.input)
                .focused($focused)
                .submitLabel(.send)
                .onSubmit { vm.send() }
                .disabled(!vm.hasKey)
                .padding(.horizontal, 16)
                .padding(.vertical, 11)
            Button {
                vm.send()
            } label: {
                Image(systemName: "arrow.up")
                    .font(.system(size: 16, weight: .bold))
                    .foregroundColor(.white)
                    .frame(width: 38, height: 38)
                    .background(Circle().fill(vm.canSend ? AIChatStyle.navy : Color.gray.opacity(0.4)))
            }
            .disabled(!vm.canSend)
            .padding(.trailing, 4)
        }
        .background(AIChatStyle.bubble)
        .clipShape(Capsule())
        .overlay(Capsule().stroke(AIChatStyle.border, lineWidth: 1))
        .shadow(color: .black.opacity(0.06), radius: 6, y: 2)
        .padding(.horizontal, 12)
        .padding(.vertical, 10)
    }
}

/// Cấu hình trợ lý AI nằm trong Cài đặt: khóa API (Keychain) và danh sách mô hình theo thứ tự ưu tiên.
struct AIKeySettingsView: View {
    @EnvironmentObject var vm: AIChatViewModel
    @EnvironmentObject var engine: SyncEngine
    /// Đã ghép cloud: AI dùng khóa trên cloud, ẩn ô nhập khóa ngay (không đợi hỏi được cloud).
    private var cloudKeys: Bool { vm.usesCloud || engine.cloudActive }

    var body: some View {
        Form {
            Section(footer: Text("Khóa AI chỉ nằm trên cloud (chủ cửa hàng đặt), dùng chung cho mọi máy; điện thoại không lưu khóa.")) {
                Label(cloudKeys ? "AI dùng khóa trên cloud. Thứ tự dự phòng và danh sách mô hình do cloud quản lý chung cho mọi máy."
                                : "Chưa ghép cloud: vào Cài đặt → Cloud để ghép, rồi dùng trợ lý AI.",
                      systemImage: cloudKeys ? "icloud" : "icloud.slash")
                    .font(.footnote)
                if !vm.cloudOrderSummary.isEmpty {
                    Text(vm.cloudOrderSummary).font(.footnote.weight(.semibold))
                }
            }
            Section {
                Button("Lưu và thử kết nối") {
                    vm.saveSettings(groqKey: "", geminiKey: "", nvidiaKey: "")
                }
                .disabled(vm.isBusy || !cloudKeys)
                Button("Xóa khóa cũ còn lưu trên điện thoại", role: .destructive) { vm.forgetKeys() }
            }
            if !vm.status.isEmpty {
                Section(header: Text("Trạng thái")) {
                    Text(vm.status).font(.footnote)
                }
            }
        }
        .task { await vm.refreshCloudAI() }
        .navigationTitle("Trợ lý AI")
        .navigationBarTitleDisplayMode(.inline)
    }
}

/// Nút ✨ nổi ở góc phải dưới, có ở mọi tab. Chạm để mở cửa sổ chat.
struct AIFloatingButton: View {
    let action: () -> Void

    var body: some View {
        Button(action: action) {
            Image(systemName: "sparkles")
                .font(.system(size: 18, weight: .semibold))
                .foregroundColor(.white)
                .frame(width: 44, height: 44)
                .background(
                    Circle().fill(LinearGradient(colors: [Color(red: 0.39, green: 0.40, blue: 0.95),
                                                          Color(red: 0.55, green: 0.36, blue: 0.96),
                                                          Color(red: 0.93, green: 0.28, blue: 0.60)],
                                                 startPoint: .topLeading, endPoint: .bottomTrailing))
                )
                .shadow(color: Color.black.opacity(0.28), radius: 8, x: 0, y: 4)
        }
        .accessibilityLabel("Hỏi AI về đơn hàng")
    }
}
