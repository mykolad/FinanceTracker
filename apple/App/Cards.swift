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
                    Text(!peek.isPartner && (found.sum.hasPrefix("-") || found.kind == "income") || found.kind == "category" && found.sum.hasPrefix("-") ? Words.size(found.sum, found.currency) : Words.amount(found.sum, found.currency, signed: true)).font(.title2.bold()).foregroundStyle(Color.primary)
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

    /// For the list whose scrolling the page's title follows, on a page where something else scrolls too, such as the details beside it.
    /// Without this the system picks one of the two, now this one and now that one. The title then goes over the list, or it and the details push each other up and down many times a second.
    func movesTitle() -> some View {
        #if os(macOS)
        self
        #else
        background { TitleMover().accessibilityHidden(true) }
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
/// Finds the list it lies behind, and keeps the page following that one.
private struct TitleMover: UIViewRepresentable {
    func makeUIView(context: Context) -> Finder { Finder() }
    func updateUIView(_ view: Finder, context: Context) {}

    final class Finder: UIView {
        private weak var found: UIScrollView?
        private var watching: CFRunLoopObserver?

        override init(frame: CGRect) { super.init(frame: frame); isUserInteractionEnabled = false }
        required init?(coder: NSCoder) { nil }

        // SwiftUI picks anew whenever the details open or change, and says so to nobody. So this looks each time the app has handled something, while the page is on screen. Mostly that is one comparison.
        override func didMoveToWindow() {
            super.didMoveToWindow()
            if let watching { CFRunLoopRemoveObserver(CFRunLoopGetMain(), watching, .commonModes) }
            watching = window == nil ? nil : CFRunLoopObserverCreateWithHandler(nil, CFRunLoopActivity.beforeWaiting.rawValue, true, 0) { [weak self] _, _ in MainActor.assumeIsolated { self?.look() } }
            if let watching { CFRunLoopAddObserver(CFRunLoopGetMain(), watching, .commonModes) }
        }

        private func look() {
            if found?.window == nil { found = list }
            guard let found, let page, page.contentScrollView(for: .top) !== found else { return }
            page.setContentScrollView(found, for: .top)
        }

        private var page: UIViewController? {
            var at: UIResponder? = self
            while let now = at {
                if let found = now as? UIViewController, found.parent is UINavigationController { return found }
                at = now.next
            }
            return nil
        }

        private var list: UIScrollView? {
            let middle = convert(CGPoint(x: bounds.midX, y: bounds.midY), to: nil)
            var around = superview
            while let view = around {
                if let found = Self.scroller(in: view, at: middle) { return found }
                around = view.superview
            }
            return nil
        }

        private static func scroller(in view: UIView, at point: CGPoint) -> UIScrollView? {
            if let found = view as? UIScrollView { return found.convert(found.bounds, to: nil).contains(point) ? found : nil }
            for inner in view.subviews { if let found = scroller(in: inner, at: point) { return found } }
            return nil
        }
    }
}
#endif
