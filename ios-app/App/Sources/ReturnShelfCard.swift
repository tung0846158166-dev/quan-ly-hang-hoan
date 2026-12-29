import SwiftUI
import ScannerCore

/// Thẻ sau khi quét hàng hoàn: cho vào kệ / hàng lỗi (rách, bẩn, sai, thiếu, túi rỗng) / đổi mã. Nằm dưới camera, không chặn lượt quét tiếp theo.
struct ReturnShelfCard: View {
    let view: CloudReturnView
    @EnvironmentObject var engine: SyncEngine
    @EnvironmentObject var store: SnapshotStore
    @State private var problem: OrderRow?
    @State private var choosing: Target?
    @State private var typing: ItemEditRequest?
    @State private var busy = false

    private struct Target: Identifiable {
        let id: Int        // vị trí món trên đơn (-1 = thêm món mới)
        let title: String
        var offerModel = false   // cho chọn "áp cho cả mẫu"
    }

    var body: some View {
        VStack(alignment: .leading, spacing: 10) {
            HStack {
                Text("Cho vào kệ").font(Theme.Typography.sectionTitle)
                Spacer()
                Button("Để sau") { engine.returnCard = nil }
                    .font(Theme.Typography.captionBold)
            }
            if view.damaged {
                Text("Đơn này đã được đánh dấu có vấn đề: kiểm tra kỹ trước khi cho vào kệ.")
                    .font(Theme.Typography.caption)
                    .foregroundColor(Theme.warning)
                Button {
                    Haptics.tap()
                    if let row = store.rows.first(where: { $0.cloudId == view.parcelId }) { problem = row }
                    else { engine.banner = Banner(code: "", text: "Chưa mở được đơn này, thử lại sau vài giây", color: Theme.warning) }
                } label: { Label("Thêm ảnh, video, khiếu nại", systemImage: "camera.fill") }
                    .buttonStyle(.bordered)
                    .tint(Theme.danger)
                    .font(Theme.Typography.captionBold)
            }
            ForEach(view.lines, id: \.sub) { line in
                VStack(alignment: .leading, spacing: 6) {
                    HStack {
                        Text(line.sub).font(Theme.Typography.code)
                        Spacer()
                        Text("x\(line.qty)").font(Theme.Typography.secondaryBold)
                    }
                    if line.done.isEmpty {
                        if !line.shelf.isEmpty {
                            Text("Kệ \(line.shelf)").font(Theme.Typography.captionBold).foregroundColor(Theme.accent)
                        }
                        HStack(spacing: 8) {
                            Button("Sạch đẹp, vào kệ") { run { await engine.decideReturn(sub: line.sub, outcome: "clean") } }
                                .buttonStyle(.borderedProminent)
                                .tint(Theme.success)
                            defectMenu(sub: line.sub)
                            if let index = line.indexes.first {
                                Button("Đổi mã") { choosing = Target(id: index, title: line.sub) }
                                    .buttonStyle(.bordered)
                            }
                        }
                        .font(Theme.Typography.captionBold)
                        .disabled(busy)
                    } else {
                        Text(line.done == "clean" ? "Đã vào kệ \(line.shelf)" : ReturnDefect.doneText(line.done))
                            .font(Theme.Typography.captionBold)
                            .foregroundColor(line.done == "clean" ? Theme.success : Theme.danger)
                    }
                }
            }
            ForEach(view.unknown, id: \.index) { item in
                VStack(alignment: .leading, spacing: 6) {
                    Text("\(item.product) \(item.color) \(item.size) x\(item.qty)")
                        .font(Theme.Typography.caption)
                        .lineLimit(2)
                    Button("Chưa nhận ra mã: chọn") { choosing = Target(id: item.index, title: "\(item.color) \(item.size)", offerModel: !(item.color.isEmpty && item.size.isEmpty)) }
                        .buttonStyle(.bordered)
                        .font(Theme.Typography.captionBold)
                        .disabled(busy)
                    HStack(spacing: 8) {
                        Button("Không có mã: tự gõ tên") { typing = ItemEditRequest(parcelId: view.parcelId, index: item.index) }
                            .buttonStyle(.bordered)
                        defectMenu(sub: nil)
                    }
                    .font(Theme.Typography.captionBold)
                    .disabled(busy)
                }
            }
            // File Viettel Post chỉ ghi 1 dòng dù đơn có 2+ sản phẩm: thêm món còn thiếu bằng cách chọn mã
            Button { choosing = Target(id: -1, title: "Thêm sản phẩm khác") } label: {
                Label("Đơn còn sản phẩm khác: thêm", systemImage: "plus.circle")
            }
            .buttonStyle(.bordered)
            .font(Theme.Typography.captionBold)
            .disabled(busy)
        }
        .padding(12)
        .frame(maxWidth: .infinity, alignment: .leading)
        .background(Color(.secondarySystemBackground), in: RoundedRectangle(cornerRadius: Theme.cardRadius, style: .continuous))
        .sheet(item: $problem) { ProblemSheet(row: $0) }
        .sheet(item: $typing) { ItemEditSheet(request: $0).environmentObject(engine) }
        .sheet(item: $choosing) { target in
            SkuPicker(title: target.title, offerModel: target.offerModel, typeName: target.id < 0 ? nil : {
                choosing = nil
                // chờ màn chọn mã đóng hẳn rồi mới mở màn gõ tên (hai màn không mở chồng nhau được)
                let request = ItemEditRequest(parcelId: view.parcelId, index: target.id)
                Task { @MainActor in
                    try? await Task.sleep(nanoseconds: 600_000_000)
                    typing = request
                }
            }) { sku, wholeModel in
                choosing = nil
                if target.id < 0 { run { await engine.addReturnItem(sku: sku) } }
                else { run { await engine.chooseReturnCode(index: target.id, sku: sku, model: wholeModel) } }
            }
        }
    }

    /// Chọn đúng loại lỗi thay cho một nút "Hàng hỏng" chung (chủ dự án 29/12/2026).
    private func defectMenu(sub: String?) -> some View {
        Menu {
            ForEach(CloudOps.defects, id: \.self) { kind in
                Button(kind) { run { await engine.markReturnDefect(sub: sub, kind: kind) } }
            }
        } label: { Label("Hàng lỗi", systemImage: "chevron.down") }
            .buttonStyle(.bordered)
            .tint(Theme.danger)
    }

    private func run(_ work: @escaping () async -> Void) {
        Haptics.tap()
        busy = true
        Task { @MainActor in
            await work()
            busy = false
        }
    }
}

/// Chọn mã phụ trong bảng mã (gõ mã, màu hoặc tên để tìm).
private struct SkuPicker: View {
    let title: String
    let offerModel: Bool
    var typeName: (() -> Void)?
    let pick: (CloudSku, Bool) -> Void
    @State private var wholeModel = false
    @EnvironmentObject var engine: SyncEngine
    @Environment(\.dismiss) private var dismiss
    @State private var query = ""
    @State private var skus: [CloudSku] = []

    var body: some View {
        NavigationStack {
            List {
                if let typeName {
                    Section { Button { typeName() } label: { Label("Không có mã: tự gõ tên", systemImage: "keyboard") } }
                }
                if offerModel {
                    Section {
                        Toggle("Áp cho cả mẫu", isOn: $wholeModel)
                    } footer: {
                        Text("Bật: mọi màu và size của tên đăng bán này tự nhận mã cùng mẫu (chỉ khi màu + size khớp đúng một mã). Không khớp thì vẫn chờ bạn chọn.")
                    }
                }
                Section {
                    ForEach(Array(skus.filter { $0.matches(query) }.prefix(200))) { sku in
                        Button {
                            pick(sku, offerModel && wholeModel)
                        } label: {
                            VStack(alignment: .leading, spacing: 2) {
                                Text(sku.sub).font(Theme.Typography.code)
                                Text(sku.name).font(Theme.Typography.micro).foregroundStyle(.secondary).lineLimit(1)
                            }
                        }
                    }
                }
            }
            .searchable(text: $query, placement: .navigationBarDrawer(displayMode: .always), prompt: "Mã, màu, size, tên")
            .navigationTitle("Chọn mã \(title)")
            .navigationBarTitleDisplayMode(.inline)
            .toolbar {
                ToolbarItem(placement: .navigationBarLeading) { Button("Đóng") { dismiss() } }
            }
            .task { skus = await engine.returnCodes() }
        }
    }
}
