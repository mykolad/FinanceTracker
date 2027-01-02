import SwiftUI

/// The parts that the pages without a list share.
struct Card<Content: View>: View {
    var spacing: CGFloat = 0
    @ViewBuilder let content: () -> Content

    var body: some View {
        VStack(alignment: .leading, spacing: spacing) { content() }
            .frame(maxWidth: .infinity, alignment: .leading)
            .background(Color.card)
            .clipShape(.rect(cornerRadius: 24))
    }
}

struct CardTitle: View {
    let text: String

    init(_ text: String) { self.text = text }

    var body: some View {
        Text(text).font(.title3.weight(.semibold)).frame(maxWidth: .infinity, alignment: .leading).padding(.horizontal, 16).accessibilityAddTraits(.isHeader)
    }
}

/// "Something to do", in yellow, with the button that does it.
struct AskRow<Actions: View>: View {
    let text: String
    var detail = ""
    var symbol = "exclamationmark.triangle"
    @ViewBuilder let actions: () -> Actions

    var body: some View {
        ViewThatFits(in: .horizontal) {
            if detail.isEmpty { HStack(spacing: 14) { words; Spacer(minLength: 8); HStack { actions() } } }
            VStack(alignment: .leading, spacing: 10) { words; HStack { actions() }.padding(.leading, detail.isEmpty ? 0 : 36) }
        }
        .buttonStyle(GuessStyle()).foregroundStyle(Color.accent)
        .padding(.horizontal, 16).padding(.vertical, 10)
        .frame(maxWidth: .infinity, alignment: .leading)
        .background(Color.decide)
    }

    private var words: some View {
        HStack(spacing: 12) {
            Image(systemName: symbol).font(.title3).foregroundStyle(Color.decideText).frame(width: 24).accessibilityHidden(true)
            VStack(alignment: .leading, spacing: 2) {
                Text(text).foregroundStyle(Color.primary)
                if !detail.isEmpty { Text(detail).font(.subheadline).foregroundStyle(Color.decideText) }
            }
        }
    }
}

/// What can be tapped in a card, all of its width.
struct LineStyle: ButtonStyle {
    func makeBody(configuration: Configuration) -> some View {
        configuration.label.contentShape(.rect).background(configuration.isPressed ? Color.primary.opacity(0.08) : .clear).hoverEffect()
    }
}

struct Chevron: View {
    var isOpen = false
    var body: some View {
        Image(systemName: "chevron.right").font(.footnote.weight(.semibold)).foregroundStyle(.tertiary).rotationEffect(.degrees(isOpen ? 90 : 0)).accessibilityHidden(true)
    }
}

/// A coloured square and what it stands for.
struct ColorKey: View {
    let color: Color
    let text: String

    var body: some View {
        HStack(spacing: 6) {
            RoundedRectangle(cornerRadius: 3).fill(color).frame(width: 12, height: 12).accessibilityHidden(true)
            Text(text).monospacedDigit()
        }
        .fixedSize()
    }
}

/// Beside each other where there is room, and otherwise below.
struct Legend<Content: View>: View {
    @ViewBuilder let content: () -> Content

    var body: some View {
        ViewThatFits(in: .horizontal) {
            HStack(spacing: 18) { content() }
            VStack(alignment: .leading, spacing: 6) { content() }
        }
        .font(.footnote).foregroundStyle(.secondary)
    }
}

/// Payments behind something that was tapped.
struct Peek: Identifiable {
    let what: String
    var isFact = false
    /// About who owes whom, and not about spending.
    var isPartner = false
    var id: String { what }
}

struct PaymentsSheet: View {
    @Environment(\.dismiss) private var dismiss
    @Environment(Ledger.self) private var ledger
    let peek: Peek
    let period: String
    let title: String
    @State private var found: SummaryPayments?

    var body: some View {
        NavigationStack {
            Group {
                if let found { list(found) } else { ProgressView().frame(maxWidth: .infinity, maxHeight: .infinity) }
            }
            .navigationTitle(found.map(name) ?? title)
            #if !os(macOS)
            .navigationBarTitleDisplayMode(.inline)
            #endif
            .toolbar { ToolbarItem(placement: .confirmationAction) { Button("Done") { dismiss() } } }
        }
        .task(id: ledger.version) {
            found = peek.isPartner ? await ledger.partnerPayments(peek.what, in: period) : await ledger.payments(behind: peek.what, in: period, isFact: peek.isFact)
            // The last of them can be gone now.
            if peek.isPartner, found == nil || found?.payments.isEmpty == true { dismiss() }
        }
        #if os(macOS)
        .frame(minWidth: 520, minHeight: 420)
        #endif
    }

    private func list(_ found: SummaryPayments) -> some View {
        List {
            Section {
                ForEach(found.payments) { payment in
                    HStack(alignment: .firstTextBaseline) {
                        VStack(alignment: .leading, spacing: 2) {
                            Text(payment.title)
                            Text([payment.category, payment.isByPartner ? "\(ledger.partner) paid" : nil].compactMap { $0 }.filter { !$0.isEmpty }.joined(separator: ", ")).font(.subheadline).foregroundStyle(.secondary)
                        }
                        Spacer(minLength: 12)
                        VStack(alignment: .trailing, spacing: 2) {
                            // Where a sum of who owes whom is, each payment says its part of it.
                            Text(Words.amount(payment.effect ?? payment.amount, payment.currency, signed: true)).foregroundStyle(payment.effect != nil || payment.amount.hasPrefix("-") ? Color.primary : .moneyIn)
                            Text([payment.yours.map { "yours \(Words.amount($0, payment.currency))" }, payment.effect == nil || payment.effect == payment.amount || Words.number(payment.effect!) == -Words.number(payment.amount) ? nil : "of \(Words.size(payment.amount, payment.currency))", Words.shortDate(payment.date)].compactMap { $0 }.joined(separator: ", ")).font(.subheadline).foregroundStyle(.secondary)
                        }
                        .monospacedDigit().fixedSize()
                    }
                    .accessibilityElement(children: .combine)
                    if found.kind == "settled" { Button("Take it back") { Task { await ledger.removeSettled(payment.id) } } }
                }
            } header: {
                HStack(alignment: .firstTextBaseline) {
                    if let sum = found.sum {
                        Text(!peek.isPartner && (sum.hasPrefix("-") || found.kind == "income") || found.kind == "category" && sum.hasPrefix("-") ? Words.size(sum, found.currency) : Words.amount(sum, found.currency, signed: true)).font(.title2.bold()).foregroundStyle(Color.primary)
                    }
                    Spacer()
                    Text(Words.count(found.payments.count, "payment", "payments")).font(.subheadline)
                }
                .monospacedDigit().textCase(nil).padding(.bottom, 6)
            }
        }
    }

    private func name(_ found: SummaryPayments) -> String { found.kind == "day" ? Words.day(found.name) : found.name.isEmpty ? title : found.name }
}

extension View {
    /// An empty scroll view has no width of its own, and what stands over it or behind it would have none either. Without a least width, the details beside it always find room.
    func fillsPage() -> some View { frame(minWidth: 0, maxWidth: .infinity, maxHeight: .infinity) }

    /// What stands beside a page's list, where there is room. It is no part of the page on an iPad, but lies beside it, below the toolbar (`besidePages`).
    /// With two things that scroll in one page, the system picks by chance which one the large title follows, and changes its mind when the details open: the title then goes over the list, or the top of the list trembles.
    /// - Parameter list: How wide the list stays. Without it the panel is as wide as details need.
    func sidePanel(isPresented: Binding<Bool>, list: CGFloat? = nil, @ViewBuilder content: () -> some View) -> some View {
        #if os(macOS)
        inspector(isPresented: isPresented) { content().inspectorColumnWidth(336) }
        #else
        modifier(RoomForPanel(isPresented: isPresented.wrappedValue, list: list))
            .preference(key: SidePanel.self, value: isPresented.wrappedValue ? SidePanel.Panel(view: AnyView(content()), list: list) : nil)
        #endif
    }

    /// Shows the panel that a page asks for. Goes around the page's NavigationStack.
    func besidePages() -> some View {
        #if os(macOS)
        self
        #else
        overlayPreferenceValue(SidePanel.self, alignment: .trailing) { panel in PanelBesidePage(panel: panel) }
        #endif
    }

    /// The details beside a list look like the page. By itself the system makes them grey.
    func besideList() -> some View {
        #if os(macOS)
        self
        #else
        scrollContentBackground(.hidden).background(Color.page, ignoresSafeAreaEdges: .all)
        #endif
    }

    /// Also on a page that another one opened.
    func largeTitle(_ isLarge: Bool = true) -> some View {
        #if os(macOS)
        self
        #else
        toolbarTitleDisplayMode(isLarge ? .large : .inline)
        #endif
    }
}

#if os(iOS)
private struct SidePanel: PreferenceKey {
    struct Panel { let view: AnyView; let list: CGFloat? }
    static let width: CGFloat = 336
    static var defaultValue: Panel? { nil }
    static func reduce(value: inout Panel?, nextValue: () -> Panel?) { value = value ?? nextValue() }
}

private struct RoomForPanel: ViewModifier {
    let isPresented: Bool
    let list: CGFloat?
    @State private var width: CGFloat = 0

    func body(content: Content) -> some View {
        // A list that touches the sidebar goes on below it, and its rows lose their margin there.
        content
            .contentMargins(.horizontal, 20, for: .scrollContent)
            .padding(.leading, 1)
            .padding(.trailing, !isPresented ? 0 : list.map { max(0, width - $0) } ?? SidePanel.width)
            .onGeometryChange(for: CGFloat.self) { $0.size.width } action: { width = $0 }
            .animation(.snappy(duration: 0.25), value: isPresented)
    }
}

private struct PanelBesidePage: View {
    /// The toolbar, which the panel leaves free.
    private let toolbar: CGFloat = 54
    let panel: SidePanel.Panel?

    var body: some View {
        GeometryReader { space in
            if let panel {
                panel.view
                    .contentMargins(.horizontal, 20, for: .scrollContent)
                    .frame(width: panel.list.map { max(0, space.size.width - $0) } ?? SidePanel.width)
                    .padding(.top, toolbar)
                    .frame(maxWidth: .infinity, alignment: .trailing)
                    .transition(.move(edge: .trailing))
            }
        }
        .animation(.snappy(duration: 0.25), value: panel == nil)
    }
}
#endif
