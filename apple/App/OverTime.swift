import SwiftUI

// What the pages about more than one month share.

/// What is counted, and what there is to choose from. Summary and History have one choice.
struct Counting {
    let choices: SummaryChoices
    let hasTags, hasRatio, hasEvents: Bool
    let ratio, forPartner: String?

    var shown: String {
        let what = choices.tag.map { "Only \($0)" } ?? "All spending"
        let how = hasRatio && choices.tag != "Private" ? choices.mine ? ", your share" : ", whole cost" : ""
        return what + how + (choices.leaveOutEvents ? ", without events" : "")
    }

    func explained(partner: String) -> String {
        guard hasRatio else { return "" }
        if choices.tag == "Private" { return "Every amount is all yours." }
        guard choices.mine else { return "Shared costs count in full, \(partner)’s part included." + (forPartner == nil ? "" : " So does what you bought for \(partner) alone.") }
        return "Shared costs count with your \(ratio ?? "share"). " + (choices.tag == nil ? "What is private is all yours." : "\(partner)’s part is left out.")
            + (forPartner == nil ? "" : " What you bought for \(partner) alone isn’t in it.")
    }
}

struct CountingMenu: View {
    let counting: Counting
    let partner: String
    let isNarrow: Bool
    let change: ((inout SummaryChoices) -> Void) -> Void

    private var choices: SummaryChoices { counting.choices }

    var body: some View {
        if counting.hasTags || counting.hasEvents {
            let layout = isNarrow ? AnyLayout(VStackLayout(alignment: .leading, spacing: 6)) : AnyLayout(HStackLayout(spacing: 14))
            layout {
                Menu {
                    if counting.hasTags {
                        Picker("Show", selection: Binding { choices.tag ?? "" } set: { tag in change { $0.tag = tag.isEmpty ? nil : tag } }) {
                            Text("All spending").tag("")
                            Text("Only Shared").tag("Shared")
                            Text("Only Private").tag("Private")
                        }
                        .pickerStyle(.inline)
                    }
                    if counting.hasRatio {
                        Picker("Count costs as", selection: Binding { choices.mine } set: { mine in change { $0.mine = mine } }) {
                            Text("Whole cost").tag(false)
                            Text("Your share").tag(true)
                        }
                        .pickerStyle(.inline).disabled(choices.tag == "Private")
                    }
                    Toggle("Leave out events", isOn: Binding { choices.leaveOutEvents } set: { isOut in change { $0.leaveOutEvents = isOut } }).disabled(!counting.hasEvents)
                } label: {
                    HStack(spacing: 6) { Text(counting.shown); Image(systemName: "chevron.down").imageScale(.small) }
                        .font(.subheadline.weight(.semibold)).foregroundStyle(Color.accent)
                        .padding(.horizontal, 14).frame(minHeight: 36).background(Color.gray.opacity(0.18), in: .capsule).contentShape(.capsule)
                }
                .buttonStyle(.plain).menuIndicator(.hidden).fixedSize()
                .accessibilityLabel("What is counted: \(counting.shown)")
                let says = counting.explained(partner: partner)
                if !says.isEmpty { Text(says).font(.subheadline).foregroundStyle(.secondary) }
            }
        }
    }
}

struct Figure: Identifiable {
    let name, value: String
    var note = ""
    var id: String { name }
}

/// Figures beside each other, two in a row where there is little room.
struct FigureStrip: View {
    let figures: [Figure]
    let isNarrow: Bool

    var body: some View {
        Card {
            if isNarrow, figures.count > 3 {
                row(Array(figures.prefix(2)))
                Divider()
                row(Array(figures.dropFirst(2)))
            } else {
                row(figures)
            }
        }
    }

    private func row(_ figures: [Figure]) -> some View {
        HStack(alignment: .top, spacing: 0) {
            ForEach(Array(figures.enumerated()), id: \.element.id) { index, figure in
                if index > 0 { Divider().padding(.vertical, 14) }
                VStack(alignment: .leading, spacing: 3) {
                    Text(figure.name).font(.subheadline).foregroundStyle(.secondary)
                    Text(figure.value).font(.title2.bold()).monospacedDigit().lineLimit(1).minimumScaleFactor(0.6).fixedSize(horizontal: false, vertical: true)
                    if !figure.note.isEmpty { Text(figure.note).font(.footnote).foregroundStyle(.secondary).monospacedDigit() }
                }
                .padding(.horizontal, 16).padding(.vertical, 14).frame(maxWidth: .infinity, alignment: .topLeading)
                .accessibilityElement(children: .combine)
            }
        }
        .fixedSize(horizontal: false, vertical: true)
    }
}

/// One bar, a month or a year.
struct TimeBar: Identifiable {
    let id, name, spoken: String
    let total, shared: Double
    var isKnown = true
    /// Not over yet.
    var isOpen = false
}

/// Shared below and private above, with a line at the average. Money back hangs below the line.
struct TimeBars: View {
    let bars: [TimeBar]
    let currency: String
    var tall: CGFloat = 170
    var average: Double?
    var hint = ""
    var show: ((TimeBar) -> Void)?

    var body: some View {
        let most = max(bars.map(\.total).max() ?? 0, average ?? 0, 1)
        VStack(spacing: 4) {
            line { Text(number($0)).font(.caption).foregroundStyle($0.total < 0 ? Color.moneyIn : .secondary).monospacedDigit().lineLimit(1).minimumScaleFactor(0.6) }
            HStack(alignment: .bottom, spacing: 0) {
                ForEach(bars) { bar in
                    Button { show?(bar) } label: {
                        VStack(spacing: 0) {
                            let own = max(0, bar.total - max(0, bar.shared))
                            Color.own.frame(height: tall * own / most)
                            Color.shared.frame(height: tall * max(0, bar.total - own) / most)
                        }
                        .clipShape(UnevenRoundedRectangle(topLeadingRadius: 4, topTrailingRadius: 4))
                        .opacity(bar.isOpen ? 0.45 : 1)
                        .frame(maxWidth: 56).padding(.horizontal, bars.count > 12 ? 1 : 4)
                        .frame(maxWidth: .infinity).frame(height: tall, alignment: .bottom)
                    }
                    .buttonStyle(LineStyle()).disabled(show == nil || !bar.isKnown)
                    .accessibilityLabel(bar.spoken)
                    .accessibilityValue(bar.isKnown ? Words.amount(String(bar.total), currency) + (bar.isOpen ? ", not over yet" : "") : "No statement")
                    .accessibilityHint(hint)
                }
            }
            .overlay(alignment: .bottom) { Divider() }
            .overlay(alignment: .bottom) {
                if let average { Dash().stroke(.secondary, style: StrokeStyle(lineWidth: 1, dash: [4, 3])).frame(height: 1).offset(y: -tall * average / most).accessibilityHidden(true) }
            }
            if bars.contains(where: { $0.total < 0 }) {
                HStack(spacing: 0) {
                    ForEach(bars) { bar in Color.moneyIn.frame(maxWidth: 56).frame(height: bar.total < 0 ? max(3, min(30, tall * -bar.total / most)) : 0).frame(maxWidth: .infinity) }
                }
                .frame(alignment: .top).padding(.top, -4).accessibilityHidden(true)
            }
            line { Text($0.name).font(.caption).foregroundStyle(.secondary).lineLimit(1) }
        }
    }

    private struct Dash: Shape {
        func path(in area: CGRect) -> Path { Path { $0.move(to: CGPoint(x: area.minX, y: area.midY)); $0.addLine(to: CGPoint(x: area.maxX, y: area.midY)) } }
    }

    private func line(@ViewBuilder _ text: @escaping (TimeBar) -> some View) -> some View {
        HStack(spacing: 0) { ForEach(bars) { bar in text(bar).frame(maxWidth: .infinity) } }.accessibilityHidden(true)
    }

    private func number(_ bar: TimeBar) -> String {
        guard bar.isKnown else { return "–" }
        let whole = Int(abs(bar.total).rounded())
        return bar.total < 0 ? "+\(whole.formatted())" : whole.formatted()
    }
}

/// How something went, small beside its sum.
struct MiniBars: View {
    let bars: [Double]

    var body: some View {
        HStack(alignment: .bottom, spacing: 3) {
            ForEach(Array(bars.enumerated()), id: \.offset) { _, bar in RoundedRectangle(cornerRadius: 1.5).fill(Color.goingOut).frame(maxWidth: 8).frame(height: max(1, 26 * bar)) }
        }
        .frame(width: 76, height: 28, alignment: .bottomTrailing).accessibilityHidden(true)
    }
}

/// A line of a card with an icon, two lines of text and an amount.
struct CardLine<Trailing: View>: View {
    var icon: AnyView?
    let title: String
    var detail = ""
    @ViewBuilder let trailing: () -> Trailing

    var body: some View {
        HStack(spacing: 14) {
            if let icon { icon.foregroundStyle(.secondary).frame(width: 26).accessibilityHidden(true) }
            VStack(alignment: .leading, spacing: 2) {
                Text(title).lineLimit(1)
                if !detail.isEmpty { Text(detail).font(.subheadline).foregroundStyle(.secondary).lineLimit(2).monospacedDigit() }
            }
            Spacer(minLength: 8)
            trailing()
        }
        .padding(.horizontal, 16).padding(.vertical, 9).frame(minHeight: 46).contentShape(.rect)
    }
}

/// Lines with a thin line between each two.
struct LinedCard<Item: Identifiable, Line: View>: View {
    let items: [Item]
    var inset: CGFloat = 56
    @ViewBuilder let line: (Item) -> Line

    var body: some View {
        Card {
            ForEach(Array(items.enumerated()), id: \.element.id) { index, item in
                if index > 0 { Divider().padding(.leading, inset).padding(.trailing, 16) }
                line(item)
            }
        }
    }
}

/// "New" or "Regular" behind a name.
struct Badge: View {
    let text: String
    init(_ text: String) { self.text = text }
    var body: some View { Text(text).font(.caption.weight(.semibold)).foregroundStyle(.secondary).padding(.horizontal, 8).padding(.vertical, 2).background(Color.gray.opacity(0.18), in: .capsule).fixedSize() }
}

extension Ledger {
    /// For what a page only shows: Nil when it is gone.
    func read<T: Decodable & Sendable>(_ question: Question, as type: T.Type) async -> T? { try? await Core.shared.ask(question, as: type) }

    func openSummary(_ period: String) async {
        isYear = period.count == 4
        let month = isYear ? state.months.last { $0.hasPrefix(period) } ?? month : period
        await show(month: month)
        goTo = .summary
    }
}
