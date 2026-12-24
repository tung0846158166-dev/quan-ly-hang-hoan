import SwiftUI
import ScannerCore

/// Màn nhập bắt buộc sau khi quét nhận một kiện CHƯA có tên sản phẩm (chủ dự án 24/12/2026):
/// file đơn ngoài sàn không có sản phẩm nên phải nhập tên + màu + size để đồng bộ được vào kho.
/// Hàng đã được ghi nhận trước đó; màn này chỉ bổ sung thông tin. Không vuốt tắt được; chỉ cho "Để sau" khi mất kết nối.
struct ProductInfoSheet: View {
    @EnvironmentObject var engine: SyncEngine
    let request: ProductInfoRequest
    @State private var product = ""
    @State private var color = ""
    @State private var size = ""
    @State private var saving = false
    @State private var error: String?
    @FocusState private var focus: Field?
    private enum Field { case product, color, size }

    var body: some View {
        NavigationStack {
            Form {
                Section {
                    Text("Đã nhận kiện \(request.code). Đơn này chưa có sản phẩm, hãy nhập để đồng bộ vào kho.")
                        .font(Theme.Typography.secondary)
                        .foregroundStyle(.secondary)
                }
                Section("Sản phẩm") {
                    TextField("Tên sản phẩm", text: $product)
                        .focused($focus, equals: .product)
                        .submitLabel(.next)
                        .onSubmit { focus = .color }
                    TextField("Màu", text: $color)
                        .focused($focus, equals: .color)
                        .submitLabel(.next)
                        .onSubmit { focus = .size }
                    TextField("Size", text: $size)
                        .focused($focus, equals: .size)
                        .submitLabel(.done)
                        .onSubmit { Task { await save() } }
                }
                if let error {
                    Section { Text(error).foregroundColor(Theme.danger).font(Theme.Typography.secondary) }
                }
                Section {
                    Button {
                        Task { await save() }
                    } label: {
                        HStack {
                            Spacer()
                            if saving { ProgressView() } else { Text("Lưu sản phẩm").font(.headline) }
                            Spacer()
                        }
                    }
                    .disabled(saving)
                    if !engine.stockCanWrite {
                        Button("Để sau (đang mất kết nối cloud)") { engine.productInfoRequest = nil }
                            .foregroundStyle(.secondary)
                    }
                }
            }
            .navigationTitle("Nhập sản phẩm")
            .navigationBarTitleDisplayMode(.inline)
            .onAppear { focus = .product }
        }
        .interactiveDismissDisabled(true)
    }

    private func save() async {
        guard !saving else { return }
        saving = true
        error = await engine.saveProductInfo(product: product, color: color, size: size)
        saving = false
    }
}
