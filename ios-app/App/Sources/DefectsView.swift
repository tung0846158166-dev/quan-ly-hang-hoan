import SwiftUI
import ScannerCore

/// Bảng HÀNG BẨN / RÁCH trên iPhone (chủ dự án 09/12/2026): giống bảng trên máy tính — lọc theo ngày đánh dấu,
/// bấm đơn để xem / đổi, xuất file gộp theo mẫu (tên + màu + size + loại lỗi) cho kế toán trừ kho.
struct DefectsView: View {
    @EnvironmentObject var engine: SyncEngine
    @EnvironmentObject var store: SnapshotStore
    enum Range: String, CaseIterable { case month = "Tháng này", last = "Tháng trước", d30 = "30 ngày", all = "Tất cả" }
    @State private var range: Range = .month
    @State private var list: [OrderRow] = []
    @State private var detail: OrderRow?
    @State private var exportURL: URL?

    private var dataToken: String { "\(store.revision)|\(store.rows.count)|\(range.rawValue)" }

    private func bounds(_ now: Date = Date()) -> (Date?, Date?) {
        var cal = Calendar(identifier: .gregorian); cal.timeZone = TimeZone(identifier: "Asia/Ho_Chi_Minh") ?? .current
        let startMonth = cal.date(from: cal.dateComponents([.year, .month], from: now)) ?? now
        switch range {
        case .month: return (startMonth, nil)
        case .last: return (cal.date(byAdding: .month, value: -1, to: startMonth), startMonth)
        case .d30: return (cal.date(byAdding: .day, value: -29, to: cal.startOfDay(for: now)), nil)
        case .all: return (nil, nil)
        }
    }

    var body: some View {
        VStack(spacing: 10) {
            Picker("", selection: $range) {
                ForEach(Range.allCases, id: \.self) { Text($0.rawValue).tag($0) }
            }
            .pickerStyle(.segmented)
            .padding(.horizontal, 14)
            .padding(.top, 6)

            let dirty = list.filter { $0.df == "Bẩn" }.count
            Text(list.isEmpty ? "Chưa có đơn bẩn / rách. Mở một đơn → thẻ \"Hàng bẩn / rách\" → Đánh dấu."
                              : "\(list.count) đơn • Bẩn \(dirty) • Rách \(list.count - dirty)")
                .font(.footnote).foregroundStyle(.secondary)
                .frame(maxWidth: .infinity, alignment: .leading)
                .padding(.horizontal, 16)

            if let b = engine.banner { BannerStrip(banner: b).padding(.horizontal, 14) }

            List(list) { r in
                Button { Haptics.tap(); detail = r } label: { line(r) }
                    .buttonStyle(.plain)
                    .card(padding: 12, radius: 16)
                    .listRowSeparator(.hidden)
                    .listRowBackground(Color.clear)
                    .listRowInsets(EdgeInsets(top: 4, leading: 14, bottom: 4, trailing: 14))
                    .swipeActions(edge: .trailing) {
                        Button("Bỏ") { engine.sendDefect(r, value: "") }.tint(.gray)
                        Button(r.df == "Rách" ? "Bẩn" : "Rách") { engine.sendDefect(r, value: r.df == "Rách" ? "Bẩn" : "Rách") }
                            .tint(r.df == "Rách" ? Theme.warning : Theme.danger)
                    }
            }
            .listStyle(.plain)
            .scrollContentBackground(.hidden)
        }
        .background(Theme.pageBackground.ignoresSafeArea())
        .navigationTitle("Hàng bẩn / rách")
        .navigationBarTitleDisplayMode(.inline)
        .toolbar {
            ToolbarItem(placement: .navigationBarTrailing) {
                if let url = exportURL, !list.isEmpty {
                    ShareLink(item: url) { Label("Xuất file", systemImage: "square.and.arrow.up") }
                }
            }
        }
        .sheet(item: $detail) { DetailView(row: $0) }
        .task(id: dataToken) {
            let rows = store.rows
            let (from, to) = bounds()
            let label = range.rawValue
            let (found, url) = await Task.detached(priority: .userInitiated) { () -> ([OrderRow], URL?) in
                let found = DefectReport.rows(rows, from: from, to: to)
                guard !found.isEmpty else { return (found, nil) }
                let f = DateFormatter(); f.dateFormat = "dd-MM-yyyy"
                let name = "hang-ban-rach-\(label.lowercased().replacingOccurrences(of: " ", with: "-"))-\(f.string(from: Date())).csv"
                let url = FileManager.default.temporaryDirectory.appendingPathComponent(name)
                return (found, (try? DefectReport.csv(DefectReport.summary(found)).write(to: url, options: .atomic)) != nil ? url : nil)
            }.value
            guard !Task.isCancelled else { return }
            list = found
            exportURL = url
        }
    }

    private func line(_ r: OrderRow) -> some View {
        VStack(alignment: .leading, spacing: 4) {
            HStack(spacing: 6) {
                StatusPill(text: r.df, color: r.df == "Rách" ? Theme.danger : Theme.warning)
                Text(r.o.isEmpty ? r.c : r.o).font(.subheadline.bold()).lineLimit(1)
                Spacer()
                Text(String(r.dfa.prefix(16))).font(.caption2).foregroundStyle(.secondary)
            }
            Text(r.n.replacingOccurrences(of: " | ", with: " • ")).font(.footnote).foregroundStyle(.secondary).lineLimit(2)
        }
        .frame(maxWidth: .infinity, alignment: .leading)
        .contentShape(Rectangle())
    }
}
