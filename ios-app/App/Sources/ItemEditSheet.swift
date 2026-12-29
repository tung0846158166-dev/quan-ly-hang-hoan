import SwiftUI
import ScannerCore

/// Mở màn sửa món: `index` nil = mọi món của đơn (từ chi tiết đơn), có số = đúng một món (từ thẻ "Cho vào kệ").
struct ItemEditRequest: Identifiable {
    let parcelId: String
    var index: Int?
    var id: String { parcelId + "#" + String(index ?? -1) }
}

/// Tự gõ tên + màu + size cho hàng không có mã, hoặc sửa tên trong chi tiết đơn (29/12/2026).
struct ItemEditSheet: View {
    @EnvironmentObject var engine: SyncEngine
    @Environment(\.dismiss) private var dismiss
    let request: ItemEditRequest
    var saved: () -> Void = {}
    @State private var lines: [Line] = []
    @State private var known: [ItemText] = []
    @State private var loaded = false
    @State private var saving = false
    @State private var error: String?
    @FocusState private var focused: Int?

    private struct Line: Identifiable {
        let id: Int          // vị trí món trên đơn; -1 = đơn chưa có món nào
        var was: ItemText
        var now: ItemText
        var qty: Int
    }

    private var changed: [Line] { lines.filter { $0.now.cleaned != $0.was.cleaned } }

    var body: some View {
        NavigationStack {
            Form {
                ForEach($lines) { $line in
                    Section {
                        TextField("Tên sản phẩm", text: $line.now.product, axis: .vertical)
                            .focused($focused, equals: line.id)
                        TextField("Màu (không có thì bỏ trống)", text: $line.now.color)
                        TextField("Size (không có thì bỏ trống)", text: $line.now.size)
                        if focused == line.id {
                            ForEach(ItemEdit.suggest(line.now, in: known), id: \.self) { s in
                                Button {
                                    Haptics.tap()
                                    line.now = s
                                    focused = nil
                                } label: {
                                    Label(s.label, systemImage: "clock.arrow.circlepath").lineLimit(2)
                                }
                                .font(Theme.Typography.secondary)
                            }
                        }
                    } header: {
                        Text(lines.count > 1 ? "Món \(line.id + 1) · \(line.qty) cái" : "Sản phẩm · \(line.qty) cái")
                    }
                }
                if loaded && lines.isEmpty {
                    Section { Text("Không tìm thấy đơn này trên máy. Đợi đồng bộ xong rồi mở lại.").font(Theme.Typography.secondary) }
                }
                if let error {
                    Section { Text(error).foregroundColor(Theme.danger).font(Theme.Typography.secondary) }
                }
                Section {
                    Button { Task { await save() } } label: {
                        HStack {
                            Spacer()
                            if saving { ProgressView() } else { Text("Lưu").font(.headline) }
                            Spacer()
                        }
                    }
                    .disabled(saving || changed.isEmpty)
                } footer: {
                    Text("Tên mới thay tên cũ trên mọi máy. Hàng không có mã chỉ lưu tên trên đơn, không cộng vào số lượng trên kệ.")
                }
            }
            .navigationTitle(request.index == nil ? "Sửa sản phẩm" : "Tự gõ tên")
            .navigationBarTitleDisplayMode(.inline)
            .toolbar {
                ToolbarItem(placement: .navigationBarLeading) { Button("Đóng") { dismiss() }.disabled(saving) }
            }
            .onAppear(perform: load)
        }
        .interactiveDismissDisabled(saving || !changed.isEmpty)
    }

    private func load() {
        guard !loaded else { return }
        known = engine.typedItems
        if let p = engine.cloudParcel(id: request.parcelId) {
            for (i, item) in p.items.enumerated() where request.index == nil || request.index == i {
                let t = ItemText(product: item.product, color: item.color, size: item.size)
                lines.append(Line(id: i, was: t, now: t, qty: max(1, item.qty)))
            }
            if p.items.isEmpty { lines = [Line(id: -1, was: ItemText(), now: ItemText(), qty: 1)] }
        }
        loaded = true
        if lines.count == 1 { focused = lines[0].id }
    }

    private func save() async {
        guard !saving else { return }
        for line in changed { if let e = ItemEdit.validate(line.now) { error = e; return } }
        saving = true
        defer { saving = false }
        error = nil
        for line in changed {
            if let e = await engine.saveItemText(parcelId: request.parcelId, index: line.id, was: line.was, now: line.now) { error = e; return }
            // món đã lưu thì không gửi lại nếu món sau bị lỗi
            if let i = lines.firstIndex(where: { $0.id == line.id }) { lines[i].was = line.now.cleaned; lines[i].now = line.now.cleaned }
        }
        saved()
        dismiss()
    }
}
