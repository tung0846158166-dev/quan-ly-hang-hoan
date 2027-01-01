import SwiftUI
import ScannerCore

/// Tab Kho (24/12/2026): xem sổ kho từ cloud, quét số kệ để tìm mã hàng, nhập / xuất / đếm lại trên kệ, xem bao và cho hàng từ bao lên kệ.
struct StockView: View {
    @EnvironmentObject var engine: SyncEngine
    @State private var snapshot: CloudStockSnapshot?
    @State private var loading = false
    @State private var failed = false
    @State private var query = ""
    @State private var section = Part.skus
    @State private var showScan = false
    @State private var selected: CloudStockSku?
    @State private var selectedBag: CloudStockBag?
    @State private var notFound: String?
    /// Cài đặt > Kho: mặc định tắt (chủ dự án 27/12/2026: làm xong nhưng chưa bật ra).
    @AppStorage("stockFull") private var stockFull = false
    private var parts: [Part] { Part.allCases.filter { stockFull || $0 != .count } }
    private var nowMs: Int { Int(Date().timeIntervalSince1970 * 1000) }

    enum Part: String, CaseIterable, Identifiable {
        case skus = "Mã hàng", pick = "Cần lấy", bags = "Bao", count = "Kiểm kê"
        var id: String { rawValue }
    }

    private var skus: [CloudStockSku] {
        guard let s = snapshot else { return [] }
        let base = section == .count ? s.shelvesToCount(now: nowMs) : section == .pick ? s.skus.filter { $0.toPick > 0 } : s.skus.filter { $0.total > 0 || $0.damaged > 0 || $0.toPick > 0 || !$0.shelfCode.isEmpty }
        let q = query.trimmingCharacters(in: .whitespaces)
        return q.isEmpty ? base : base.filter { $0.matches(q) }
    }

    var body: some View {
        NavigationStack {
            VStack(spacing: 8) {
                Picker("", selection: $section) {
                    ForEach(parts) { Text($0.rawValue).tag($0) }
                }
                .pickerStyle(.segmented)
                .padding(.horizontal, Theme.screenPadding)
                if section != .bags {
                    HStack(spacing: 8) {
                        TextField("Tìm mã, màu, size, số kệ", text: $query)
                            .padding(.horizontal, 12)
                            .frame(minHeight: Theme.minTapTarget)
                            .background(Theme.cardBackground)
                            .overlay(RoundedRectangle(cornerRadius: Theme.smallRadius).stroke(Theme.glassBorder, lineWidth: 1))
                            .clipShape(RoundedRectangle(cornerRadius: Theme.smallRadius))
                            .textInputAutocapitalization(.never)
                            .autocorrectionDisabled()
                        Button { showScan = true } label: { Image(systemName: "barcode.viewfinder").font(.title2) }
                            .frame(minWidth: Theme.minTapTarget, minHeight: Theme.minTapTarget)
                    }
                    .padding(.horizontal, Theme.screenPadding)
                }
                NavigationLink { WaitingShelfView() } label: {
                    HStack {
                        Label("Kiện đã nhận chờ vào kệ", systemImage: "tray.and.arrow.down").font(Theme.Typography.secondaryBold)
                        Spacer()
                        Image(systemName: "chevron.right").font(.caption.bold()).foregroundStyle(.secondary)
                    }
                    .padding(.horizontal, 12)
                    .frame(minHeight: Theme.minTapTarget)
                    .background(Theme.cardBackground)
                    .clipShape(RoundedRectangle(cornerRadius: Theme.smallRadius))
                }
                .buttonStyle(.plain)
                .padding(.horizontal, Theme.screenPadding)
                if section == .count, let p = snapshot?.countProgress(now: nowMs) {
                    Text("Đã đếm \(p.done)/\(p.total) kệ trong \(CloudStockSnapshot.countEveryDays) ngày. Bấm vào kệ, gõ số đếm được rồi chọn Đếm lại.")
                        .font(Theme.Typography.caption).foregroundStyle(.secondary).padding(.horizontal, Theme.screenPadding)
                }
                if let n = notFound {
                    Text("Không thấy mã/kệ \(n) trong kho.").font(Theme.Typography.caption).foregroundColor(Theme.warning)
                }
                content
            }
            .background(Theme.pageBackground.ignoresSafeArea())
            .navigationTitle("Kho")
            .navigationBarTitleDisplayMode(.inline)
            .toolbar {
                ToolbarItem(placement: .navigationBarTrailing) {
                    Button { Task { await reload() } } label: { Image(systemName: "arrow.clockwise") }.disabled(loading)
                }
                AIToolbarButton()
            }
            .task { if !stockFull && section == .count { section = .skus }; await reload() }
            .sheet(isPresented: $showScan) {
                ScanSearchSheet(onCode: { code in
                    showScan = false
                    if let hit = snapshot?.find(code: code) { notFound = nil; selected = hit }
                    else { notFound = code; query = code }
                }, title: "Quét số kệ / mã hàng", hint: "Đưa mã vạch trên kệ hoặc nhãn hàng vào khung")
            }
            .sheet(item: $selected) { sku in
                StockSkuSheet(sku: sku) { await reload() }.environmentObject(engine)
            }
            .sheet(item: $selectedBag) { bag in
                StockBagSheet(bag: bag, skus: snapshot?.skus ?? []) { await reload() }.environmentObject(engine)
            }
        }
    }

    @ViewBuilder private var content: some View {
        if snapshot == nil {
            VStack(spacing: 8) {
                Spacer()
                if loading { ProgressView() }
                Text(failed ? "Chưa lấy được sổ kho. Kiểm tra kết nối cloud rồi bấm làm mới." : "Đang tải sổ kho...")
                    .font(Theme.Typography.secondary).foregroundStyle(.secondary).multilineTextAlignment(.center).padding()
                Spacer()
            }
        } else if section == .bags {
            List {
                if snapshot?.bags.isEmpty ?? true { Text("Chưa có bao nào.").foregroundStyle(.secondary) }
                ForEach(snapshot?.bags ?? []) { bag in
                    Button { selectedBag = bag } label: {
                        HStack {
                            VStack(alignment: .leading, spacing: 2) {
                                Text("Bao \(bag.no)").font(Theme.Typography.primaryBold)
                                Text(bag.location.isEmpty ? "Chưa ghi vị trí" : bag.location).font(Theme.Typography.caption).foregroundStyle(.secondary)
                            }
                            Spacer()
                            Text("\(bag.total) cái").font(Theme.Typography.secondaryBold)
                        }
                    }
                    .buttonStyle(.plain)
                }
            }
            .scrollContentBackground(.hidden)
            .refreshable { await reload() }
        } else {
            List {
                if skus.isEmpty { Text(section == .count ? "Không còn kệ nào cần đếm." : section == .pick ? "Không có mã nào đang cần lấy." : "Không có mã nào khớp.").foregroundStyle(.secondary) }
                ForEach(skus) { sku in
                    Button { selected = sku } label: { StockSkuRow(sku: sku) }.buttonStyle(.plain)
                }
            }
            .scrollContentBackground(.hidden)
            .refreshable { await reload() }
        }
    }

    private func reload() async {
        loading = true
        let s = await engine.stockSnapshot()
        loading = false
        if let s { snapshot = s; failed = false } else { failed = snapshot == nil }
        // làm mới mục đang mở để số mới hiện ngay
        if let cur = selected, let fresh = snapshot?.skus.first(where: { $0.sub == cur.sub }) { selected = fresh }
        if let cur = selectedBag, let fresh = snapshot?.bags.first(where: { $0.no == cur.no }) { selectedBag = fresh }
    }
}

private struct StockSkuRow: View {
    let sku: CloudStockSku
    var body: some View {
        HStack(alignment: .top, spacing: 10) {
            VStack(alignment: .leading, spacing: 3) {
                Text(sku.sub).font(Theme.Typography.code)
                Text([sku.name, sku.color, sku.size].filter { !$0.isEmpty }.joined(separator: " · "))
                    .font(Theme.Typography.caption).foregroundStyle(.secondary)
                HStack(spacing: 6) {
                    if !sku.shelfCode.isEmpty { chip("Kệ \(sku.shelfCode)", Theme.accent) }
                    if sku.loose > 0 { chip("Lẻ \(sku.loose)", Theme.info) }
                    if sku.bagged > 0 { chip("Bao \(sku.bagged)", Theme.teal) }
                    if sku.damaged > 0 { chip("Hỏng \(sku.damaged)", Theme.danger) }
                    if sku.toPick > 0 { chip("Cần lấy \(sku.toPick)", sku.short ? Theme.danger : Theme.warning) }
                }
            }
            Spacer()
            VStack(alignment: .trailing) {
                Text("\(sku.shelf)").font(Theme.Typography.metricNumber).foregroundColor(sku.short ? Theme.danger : .primary)
                Text("trên kệ").font(Theme.Typography.micro).foregroundStyle(.secondary)
            }
        }
    }
    private func chip(_ text: String, _ color: Color) -> some View {
        Text(text).font(Theme.Typography.microBold).padding(.horizontal, 6).padding(.vertical, 2)
            .background(color.opacity(0.18)).foregroundColor(color).clipShape(Capsule())
    }
}

/// Chi tiết một mã hàng: nhập thêm / xuất không theo đơn / đếm lại số trên kệ.
private struct StockSkuSheet: View {
    let sku: CloudStockSku
    let onChanged: () async -> Void
    @EnvironmentObject var engine: SyncEngine
    @Environment(\.dismiss) private var dismiss
    @State private var qty = ""
    @State private var note = ""
    @State private var busy = false
    @State private var message: String?
    @State private var isError = false

    var body: some View {
        NavigationStack {
            Form {
                Section("Số lượng") {
                    row("Trên kệ", sku.shelf); row("Lẻ", sku.loose); row("Trong bao", sku.bagged)
                    row("Hàng hỏng", sku.damaged); row("Đơn đang cần lấy", sku.toPick)
                    if !sku.shelfCode.isEmpty { HStack { Text("Số kệ"); Spacer(); Text(sku.shelfCode).bold() } }
                }
                Section("Ghi sổ trên kệ") {
                    TextField("Số lượng", text: $qty).keyboardType(.numberPad)
                    TextField("Ghi chú (khi xuất: làm mẫu, tặng...)", text: $note)
                    Button("Nhập thêm vào kệ") { run(["type": "shelfAdd", "sub": sku.sub, "qty": number]) }
                    Button("Xuất không theo đơn") { run(["type": "shelfRemove", "sub": sku.sub, "qty": number, "note": note]) }
                    Button("Đếm lại: số trên kệ thực tế là số trên") { run(["type": "shelfCount", "sub": sku.sub, "qty": number]) }
                }
                .disabled(busy || number < 0 || !engine.stockCanWrite)
                if !engine.stockCanWrite { Text("Chưa kết nối cloud hoặc chỉ được xem: chưa ghi được.").font(Theme.Typography.caption).foregroundColor(Theme.warning) }
                if let m = message { Text(m).font(Theme.Typography.secondaryBold).foregroundColor(isError ? Theme.danger : Theme.success) }
            }
            .navigationTitle(sku.sub)
            .navigationBarTitleDisplayMode(.inline)
            .toolbar { ToolbarItem(placement: .cancellationAction) { Button("Đóng") { dismiss() } } }
        }
    }

    private var number: Int { Int(qty.trimmingCharacters(in: .whitespaces)) ?? -1 }

    private func row(_ title: String, _ value: Int) -> some View {
        HStack { Text(title); Spacer(); Text("\(value)").bold() }
    }

    @MainActor private func run(_ op: [String: Any]) {
        busy = true; message = nil
        Task {
            let err = await engine.stockOperation(op)
            busy = false
            isError = err != nil
            message = err ?? "Đã ghi sổ kho."
            if err == nil { qty = ""; note = ""; Haptics.tap(); await onChanged() }
        }
    }
}

/// Chi tiết một bao: đổi vị trí, cho hàng từ bao lên kệ.
private struct StockBagSheet: View {
    let bag: CloudStockBag
    let skus: [CloudStockSku]
    let onChanged: () async -> Void
    @EnvironmentObject var engine: SyncEngine
    @Environment(\.dismiss) private var dismiss
    @State private var location = ""
    @State private var busy = false
    @State private var message: String?
    @State private var isError = false

    var body: some View {
        NavigationStack {
            Form {
                Section("Vị trí bao") {
                    TextField("Vị trí", text: $location)
                    Button("Lưu vị trí") { run(["type": "bagLocation", "bag": bag.no, "location": location]) }
                        .disabled(busy || !engine.stockCanWrite)
                }
                Section("Hàng trong bao") {
                    if bag.lines.isEmpty { Text("Bao đã hết hàng.").foregroundStyle(.secondary) }
                    ForEach(bag.lines, id: \.sub) { line in
                        HStack {
                            VStack(alignment: .leading) {
                                Text(line.sub).font(Theme.Typography.code)
                                if let s = skus.first(where: { $0.sub == line.sub }), !s.shelfCode.isEmpty {
                                    Text("Kệ \(s.shelfCode)").font(Theme.Typography.caption).foregroundStyle(.secondary)
                                }
                            }
                            Spacer()
                            Text("x\(line.qty)").font(Theme.Typography.secondaryBold)
                            Button("Lên kệ hết") { run(["type": "bagToShelf", "bag": bag.no, "sub": line.sub, "qty": line.qty]) }
                                .buttonStyle(.bordered).font(Theme.Typography.captionBold)
                                .disabled(busy || !engine.stockCanWrite)
                        }
                    }
                }
                if let m = message { Text(m).font(Theme.Typography.secondaryBold).foregroundColor(isError ? Theme.danger : Theme.success) }
            }
            .navigationTitle("Bao \(bag.no)")
            .navigationBarTitleDisplayMode(.inline)
            .toolbar { ToolbarItem(placement: .cancellationAction) { Button("Đóng") { dismiss() } } }
            .onAppear { location = bag.location }
        }
    }

    @MainActor private func run(_ op: [String: Any]) {
        busy = true; message = nil
        Task {
            let err = await engine.stockOperation(op)
            busy = false
            isError = err != nil
            message = err ?? "Đã ghi sổ kho."
            if err == nil { Haptics.tap(); await onChanged() }
        }
    }
}
