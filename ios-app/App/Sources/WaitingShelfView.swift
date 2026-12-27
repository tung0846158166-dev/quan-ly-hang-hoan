import SwiftUI
import ScannerCore

/// "Chờ vào kệ" (27/12/2026): kiện đã nhận mà chưa cho vào kệ / chưa ghi hàng hỏng. Bấm một kiện là hiện thẻ xử lý ngay dưới, xong thì tự rời danh sách.
struct WaitingShelfView: View {
    @EnvironmentObject var engine: SyncEngine
    @EnvironmentObject var store: SnapshotStore
    @State private var shelved: CloudShelved?
    @State private var list: [OrderRow] = []
    @State private var failed = false
    @State private var busyId = ""
    @State private var message: String?
    @State private var query = ""

    private var shown: [OrderRow] {
        let q = query.trimmingCharacters(in: .whitespaces)
        if q.isEmpty { return list }
        return list.filter { r in [r.c, r.o, r.x, r.n, r.co, r.sz].contains { $0.localizedCaseInsensitiveContains(q) } }
    }

    var body: some View {
        List {
            if shelved == nil {
                Text(failed ? "Chưa lấy được sổ kho. Kiểm tra kết nối cloud rồi kéo xuống để thử lại." : "Đang tải…").foregroundStyle(.secondary)
                    .listRowSeparator(.hidden).listRowBackground(Color.clear)
            } else if shown.isEmpty {
                Text(query.isEmpty ? "Mọi kiện đã nhận đều đã vào kệ." : "Không có kiện nào khớp.").foregroundStyle(.secondary)
                    .listRowSeparator(.hidden).listRowBackground(Color.clear)
            }
            if let m = message {
                Text(m).font(Theme.Typography.caption).foregroundColor(Theme.warning)
                    .listRowSeparator(.hidden).listRowBackground(Color.clear)
            }
            ForEach(shown) { r in
                VStack(alignment: .leading, spacing: 8) {
                    Button { open(r) } label: { line(r) }.buttonStyle(.plain)
                    if let card = engine.returnCard, card.parcelId == r.cloudId { ReturnShelfCard(view: card) }
                }
                .card(padding: 12, radius: 16)
                .listRowSeparator(.hidden)
                .listRowBackground(Color.clear)
                .listRowInsets(EdgeInsets(top: 4, leading: 14, bottom: 4, trailing: 14))
            }
        }
        .listStyle(.plain)
        .scrollContentBackground(.hidden)
        .background(Theme.pageBackground.ignoresSafeArea())
        .searchable(text: $query, prompt: "Mã vận đơn, mã đơn, tên, màu, size")
        .navigationTitle(list.isEmpty ? "Chờ vào kệ" : "Chờ vào kệ (\(list.count))")
        .navigationBarTitleDisplayMode(.inline)
        .task { await reload() }
        .refreshable { await reload() }
        .onChange(of: store.revision) { _ in Task { await rebuild() } }
        .onChange(of: engine.returnCard) { card in
            guard let card, !card.needsAttention else { return }   // vừa xử lý xong món cuối
            engine.returnCard = nil
            list.removeAll { $0.cloudId == card.parcelId }
            Task { await reload() }
        }
    }

    private func line(_ r: OrderRow) -> some View {
        HStack(spacing: 10) {
            VStack(alignment: .leading, spacing: 4) {
                Text(r.n.isEmpty ? "Chưa rõ sản phẩm" : r.n).font(Theme.Typography.secondaryBold).lineLimit(2)
                let kind = [r.co, r.sz].filter { !$0.isEmpty }.joined(separator: " · ")
                if !kind.isEmpty { Text(kind).font(Theme.Typography.caption).foregroundStyle(.secondary).lineLimit(1) }
                Text("\(r.c) · nhận \(r.rcd)").font(Theme.Typography.micro).foregroundStyle(.secondary).lineLimit(1)
            }
            Spacer(minLength: 0)
            if busyId == r.cloudId { ProgressView() } else { Text("x\(r.q)").font(Theme.Typography.secondaryBold) }
        }
        .contentShape(Rectangle())
    }

    private func open(_ r: OrderRow) {
        Haptics.tap()
        if engine.returnCard?.parcelId == r.cloudId { engine.returnCard = nil; return }
        busyId = r.cloudId
        message = nil
        Task { @MainActor in
            message = await engine.openReturnCard(parcelId: r.cloudId)
            busyId = ""
        }
    }

    private func reload() async {
        if let s = await engine.stockShelved() { shelved = s; failed = false } else { failed = true }
        await rebuild()
    }

    private func rebuild() async {
        guard let s = shelved else { return }
        let rows = store.rows
        let out = await Task.detached(priority: .userInitiated) { s.waiting(rows) }.value
        guard !Task.isCancelled else { return }
        list = out
    }
}
