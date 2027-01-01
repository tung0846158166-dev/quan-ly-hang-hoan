import SwiftUI
import ScannerCore

/// Chọn nhanh lý do khiếu nại (02/01/2027): bấm một nút, cần thì gõ thêm, rồi Lưu. Dùng cho một đơn, nhiều đơn và lúc đổi trạng thái.
struct ClaimReasonSheet: View {
    let title: String
    let subtitle: String
    let options: [String]
    let hint: String
    let action: String
    let onSave: (String) -> Void
    @State private var text: String
    @Environment(\.dismiss) private var dismiss

    init(title: String, subtitle: String, options: [String], initial: String = "", hint: String = "Ghi thêm (không bắt buộc)", action: String = "Lưu", onSave: @escaping (String) -> Void) {
        self.title = title; self.subtitle = subtitle; self.options = options; self.hint = hint; self.action = action; self.onSave = onSave
        _text = State(initialValue: initial)
    }

    private var chosen: String { ClaimReasons.split(text, options: options).reason }
    private var extra: Binding<String> {
        Binding(get: { ClaimReasons.split(text, options: options).extra },
                set: { v in text = chosen.isEmpty ? v : v.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty ? chosen : "\(chosen): \(v)" })
    }

    var body: some View {
        NavigationStack {
            Form {
                Section {
                    LazyVGrid(columns: [GridItem(.flexible()), GridItem(.flexible())], spacing: 8) {
                        ForEach(options, id: \.self) { o in
                            Button { Haptics.tap(); text = ClaimReasons.pick(text, o, options: options) } label: {
                                Text(o).font(.subheadline.bold()).multilineTextAlignment(.center).lineLimit(2).minimumScaleFactor(0.8)
                                    .padding(.horizontal, 6).frame(maxWidth: .infinity, minHeight: 48)
                                    .background(chosen == o ? Theme.purple : Theme.purple.opacity(0.10))
                                    .foregroundColor(chosen == o ? .white : Theme.purple)
                                    .clipShape(RoundedRectangle(cornerRadius: 12, style: .continuous))
                            }
                            .buttonStyle(.plain)
                            .accessibilityAddTraits(chosen == o ? .isSelected : [])
                        }
                    }
                } header: { Text("Chọn nhanh") } footer: { Text(subtitle) }
                Section("Ghi thêm") {
                    TextField(chosen.isEmpty ? "Hoặc tự gõ lý do" : hint, text: extra, axis: .vertical).lineLimit(1...4)
                }
                Section {
                    Button { Haptics.tap(); onSave(text.trimmingCharacters(in: .whitespacesAndNewlines)); dismiss() } label: {
                        Text(action).font(.headline).frame(maxWidth: .infinity, minHeight: 36)
                    }
                    .buttonStyle(.borderedProminent).tint(Theme.purple)
                    .disabled(text.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty)
                }
            }
            .navigationTitle(title)
            .navigationBarTitleDisplayMode(.inline)
            .toolbar { ToolbarItem(placement: .navigationBarTrailing) { Button("Hủy") { dismiss() } } }
        }
        .presentationDetents([.large])
    }
}
