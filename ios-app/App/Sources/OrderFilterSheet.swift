import SwiftUI
import ScannerCore

/// Trang Lọc đơn (01/01/2027): chia theo câu hỏi, chọn là danh sách phía sau đổi ngay, nút dưới cùng báo còn bao nhiêu đơn.
struct OrderFilterSheet: View {
    @Binding var status: OrderFilter
    @Binding var kind: OrderKind
    @Binding var platform: String
    @Binding var dateField: OrderDateField
    @Binding var dateRange: OrdersView.DateRangeChoice
    @Binding var customFrom: Date
    @Binding var customTo: Date
    let platforms: [String]
    let counts: [OrderFilter: Int]
    let total: Int
    let clear: () -> Void
    @Environment(\.dismiss) private var dismiss

    private static let places: [OrderFilter] = [.any, .pending, .incoming, .waiting, .received]
    private static let tasks: [(OrderFilter, String)] = [
        (.needClaim, "Chưa nhận được hàng, đang trong hạn khiếu nại"),
        (.overdue, "Hàng đã về mà kho chưa quét nhận"),
        (.suspectLost, "Quá lâu vẫn chưa thấy hàng"),
        (.watch, "Đơn bạn đã gắn sao"),
    ]
    private static let complaints: [(OrderFilter, String)] = [(.complaintOpen, "Đang xử lý"), (.complaintWon, "Thành công"), (.complaintLost, "Thất bại")]

    var body: some View {
        NavigationStack {
            ScrollView {
                VStack(alignment: .leading, spacing: 20) {
                    group("Kiện đang ở đâu?") {
                        pills { ForEach(Self.places, id: \.self) { f in pill(f.rawValue, count: counts[f] ?? 0, on: status == f) { status = f } } }
                    }
                    group("Cần xử lý gì?") {
                        VStack(spacing: 0) {
                            ForEach(Self.tasks, id: \.0) { f, hint in taskRow(f, hint) }
                        }
                        .background(Theme.cardBackground)
                        .clipShape(RoundedRectangle(cornerRadius: 12, style: .continuous))
                    }
                    group("Đã khiếu nại") {
                        pills { ForEach(Self.complaints, id: \.0) { f, name in pill(name, count: counts[f] ?? 0, on: status == f) { status = status == f ? .any : f } } }
                    }
                    group("Loại đơn") {
                        pills { ForEach(OrderKind.allCases, id: \.self) { k in pill(k.rawValue, on: kind == k) { kind = k } } }
                    }
                    if !platforms.isEmpty {
                        group("Sàn") {
                            pills {
                                pill("Mọi sàn", on: platform.isEmpty) { platform = "" }
                                ForEach(platforms, id: \.self) { p in pill(p, on: platform == p) { platform = p } }
                            }
                        }
                    }
                    group("Ngày") {
                        pills { ForEach(OrdersView.DateRangeChoice.allCases, id: \.self) { c in pill(c.rawValue, on: dateRange == c) { dateRange = c } } }
                        if dateRange == .custom {
                            DatePicker("Từ ngày", selection: $customFrom, displayedComponents: .date)
                            DatePicker("Đến ngày", selection: $customTo, displayedComponents: .date)
                        }
                        if dateRange != .all {
                            Text("Tính theo ngày nào?").font(Theme.Typography.secondary).foregroundStyle(.secondary)
                            pills { ForEach(OrderDateField.allCases, id: \.self) { d in pill(d.rawValue, on: dateField == d) { dateField = d } } }
                        }
                    }
                }
                .padding(.horizontal, Theme.screenPadding)
                .padding(.vertical, 14)
            }
            .background(Theme.pageBackground.ignoresSafeArea())
            .navigationTitle("Lọc đơn")
            .navigationBarTitleDisplayMode(.inline)
            .toolbar {
                ToolbarItem(placement: .cancellationAction) { Button("Xóa lọc") { Haptics.tap(); clear() } }
                ToolbarItem(placement: .confirmationAction) { Button("Đóng") { dismiss() } }
            }
            .safeAreaInset(edge: .bottom) {
                Button { Haptics.tap(); dismiss() } label: {
                    Text(total == 0 ? "Không có đơn nào" : "Xem \(total) đơn")
                        .font(.headline).monospacedDigit()
                        .frame(maxWidth: .infinity, minHeight: 50)
                        .background(total == 0 ? Color.secondary : Theme.accent)
                        .foregroundColor(.white)
                        .clipShape(RoundedRectangle(cornerRadius: 14, style: .continuous))
                }
                .buttonStyle(.plain)
                .padding(.horizontal, Theme.screenPadding)
                .padding(.vertical, 10)
                .background(.regularMaterial)
            }
        }
    }

    private func group<Content: View>(_ title: String, @ViewBuilder content: () -> Content) -> some View {
        VStack(alignment: .leading, spacing: 8) {
            Text(title).font(.headline)
            content()
        }
    }

    private func pills<Content: View>(@ViewBuilder content: () -> Content) -> some View {
        LazyVGrid(columns: [GridItem(.adaptive(minimum: 104), spacing: 8)], alignment: .leading, spacing: 8, content: content)
    }

    private func pill(_ title: String, count: Int? = nil, on: Bool, action: @escaping () -> Void) -> some View {
        Button { Haptics.tap(); action() } label: {
            VStack(spacing: 1) {
                Text(title).font(on ? .footnote.bold() : .footnote.weight(.medium)).lineLimit(2).multilineTextAlignment(.center).minimumScaleFactor(0.85)
                if let count {
                    Text("\(count)").font(.caption2.bold()).monospacedDigit().foregroundColor(on ? .white.opacity(0.9) : .secondary)
                }
            }
            .padding(.horizontal, 6)
            .frame(maxWidth: .infinity, minHeight: 46)
            .background(on ? Theme.accent : Theme.cardBackground)
            .foregroundColor(on ? .white : .primary)
            .clipShape(RoundedRectangle(cornerRadius: 12, style: .continuous))
            .overlay(RoundedRectangle(cornerRadius: 12, style: .continuous).stroke(Color.primary.opacity(on ? 0 : 0.08), lineWidth: 0.7))
            .contentShape(Rectangle())
        }
        .buttonStyle(.plain)
        .accessibilityAddTraits(on ? .isSelected : [])
    }

    private func taskRow(_ f: OrderFilter, _ hint: String) -> some View {
        let on = status == f
        let n = counts[f] ?? 0
        return Button { Haptics.tap(); status = on ? .any : f } label: {
            HStack(spacing: 12) {
                Image(systemName: on ? "checkmark.circle.fill" : "circle").font(.title3).foregroundColor(on ? Theme.accent : .secondary)
                VStack(alignment: .leading, spacing: 1) {
                    Text(f.rawValue).font(.subheadline.bold()).foregroundColor(.primary)
                    Text(hint).font(.caption).foregroundStyle(.secondary).fixedSize(horizontal: false, vertical: true)
                }
                Spacer(minLength: 4)
                Text("\(n)").font(.subheadline.bold()).monospacedDigit().foregroundColor(n > 0 ? f.accentColor : .secondary)
            }
            .padding(.horizontal, 12)
            .frame(minHeight: 54)
            .contentShape(Rectangle())
        }
        .buttonStyle(.plain)
        .accessibilityAddTraits(on ? .isSelected : [])
        .overlay(alignment: .bottom) { if f != Self.tasks.last?.0 { Divider().padding(.leading, 46) } }
    }
}
