import SwiftUI

/// A month or a year at a glance. Every figure comes from the C# code (SummaryPage.cs); this only draws them.
struct SummaryPage: View {
    @Environment(Ledger.self) private var ledger
    @Environment(\.isWide) private var isWide
    @State private var isChoosing = false
    @State private var isExporting = false
    @State private var page: SummaryAnswer?
    /// What was chosen since the page was read.
    @State private var choices: SummaryChoices?
    @State private var peek: Peek?
    @State private var opened: Set<String> = []
    @State private var width: CGFloat = 900
    @State private var position = ScrollPosition()

    private struct Reading: Equatable { let period: String; let version: Int; let choices: SummaryChoices? }

    var body: some View {
        ScrollView {
            if let page, page.hasData {
                VStack(alignment: .leading, spacing: 14) {
                    counted(page)
                    Card { Figures(page: page, partner: ledger.partner, isNarrow: width < 620, open: open) { ledger.goTo = .events } }
                    notes(page)
                    if isWide {
                        HStack(alignment: .top, spacing: 18) {
                            spending(page)
                            VStack(spacing: 24) { facts(page); inOut(page); investing(page) }.frame(width: 316)
                        }
                        .padding(.top, 10)
                    } else {
                        VStack(spacing: 24) { facts(page); spending(page); inOut(page); investing(page) }.padding(.top, 10)
                    }
                }
                .padding(.horizontal, 20).padding(.bottom, 24)
            }
        }
        .scrollPosition($position)
        .onGeometryChange(for: CGFloat.self) { $0.size.width } action: { width = $0 }
        .overlay { if ledger.state.months.isEmpty { NoPaymentsYet(ledger: ledger) } else if page?.hasData == false { NoStatement(ledger: ledger, period: ledger.period) } }
        .background(Color.page, ignoresSafeAreaEdges: .all)
        .navigationTitle("Summary")
        .navigationSubtitle(subtitle)
        .toolbar {
            LedgerToolbar(ledger: ledger, isWide: isWide, isChoosing: $isChoosing, hasYear: true)
            ToolbarItem(placement: .primaryAction) {
                Button("Export to Excel", systemImage: "square.and.arrow.up") { isExporting = true }.keyboardShortcut("e").disabled(page?.hasData != true)
            }
        }
        .sheet(item: $peek) { peek in
            PaymentsSheet(peek: peek, period: ledger.period, title: title(of: peek.what)).presentationSizing(.form)
        }
        .sheet(isPresented: $isExporting) { ExportSheet(period: ledger.period, isMine: page?.choices.mine == true) }
        .task(id: Reading(period: ledger.period, version: ledger.version, choices: choices)) {
            if let choices { await ledger.keep(choices) }
            if let read = await ledger.summary(ledger.period), !Task.isCancelled { page = read }
        }
        #if TRIAL
        .task {
            if SelfCheck.has("--year") { ledger.isYear = true }
            while page == nil { try? await Task.sleep(for: .milliseconds(100)) }
            if let view = SelfCheck.word(after: "--view") { change { $0.view = view } }
            if SelfCheck.has("--mine") { change { $0.mine = true } }
            if SelfCheck.has("--without") { change { $0.leaveOutEvents = true } }
            if SelfCheck.has("--open"), let second = page?.lines.dropFirst().first { opened = [second.id] }
            if SelfCheck.has("--peek"), let event = page?.events.first { peek = Peek(what: "event \(event.id)") }
            isExporting = SelfCheck.has("--export")
            if SelfCheck.has("--bottom") { try? await Task.sleep(for: .seconds(2)); position.scrollTo(edge: .bottom) }
        }
        #endif
    }

    private func open(_ what: String) { peek = Peek(what: what) }

    private func change(_ change: (inout SummaryChoices) -> Void) {
        guard var next = choices ?? page?.choices else { return }
        change(&next)
        choices = next
    }

    // MARK: Above the figures

    private var subtitle: String {
        guard let page, page.hasData, let to = page.to, let from = page.from else { return "" }
        if page.isYear { return "\(page.period)\(page.isSoFar ? " so far" : ""), statements from \(Words.shortDay(from)) to \(Words.shortDay(to))" }
        if page.isSoFar { return "\(Words.monthOnly(page.period)) so far, statements to \(Words.shortDay(to))" }
        return "\(Words.month(page.period)), \(Words.count(page.transactions, "transaction", "transactions"))"
            + (page.byPartner == 0 ? "" : " and \(Words.count(page.byPartner, "payment", "payments")) \(ledger.partner) made")
    }

    @ViewBuilder private func counted(_ page: SummaryAnswer) -> some View {
        if page.hasTags || page.hasEvents {
            let layout = width < 620 ? AnyLayout(VStackLayout(alignment: .leading, spacing: 6)) : AnyLayout(HStackLayout(spacing: 14))
            layout {
                Menu {
                    if page.hasTags {
                        Picker("Show", selection: Binding { page.choices.tag ?? "" } set: { tag in change { $0.tag = tag.isEmpty ? nil : tag } }) {
                            Text("All spending").tag("")
                            Text("Only Shared").tag("Shared")
                            Text("Only Private").tag("Private")
                        }
                        .pickerStyle(.inline)
                    }
                    if page.hasRatio {
                        Picker("Count costs as", selection: Binding { page.choices.mine } set: { mine in change { $0.mine = mine } }) {
                            Text("Whole cost").tag(false)
                            Text("Your share").tag(true)
                        }
                        .pickerStyle(.inline).disabled(page.choices.tag == "Private")
                    }
                    Toggle("Leave out events", isOn: Binding { page.choices.leaveOutEvents } set: { isOut in change { $0.leaveOutEvents = isOut } }).disabled(!page.hasEvents)
                } label: {
                    HStack(spacing: 6) { Text(shown(page)); Image(systemName: "chevron.down").imageScale(.small) }
                        .font(.subheadline.weight(.semibold)).foregroundStyle(Color.accent)
                        .padding(.horizontal, 14).frame(minHeight: 36).background(Color.gray.opacity(0.18), in: .capsule).contentShape(.capsule)
                }
                .buttonStyle(.plain).menuIndicator(.hidden).fixedSize()
                .accessibilityLabel("What is counted: \(shown(page))")
                let says = explained(page)
                if !says.isEmpty { Text(says).font(.subheadline).foregroundStyle(.secondary) }
            }
        }
    }

    private func shown(_ page: SummaryAnswer) -> String {
        let what = page.choices.tag.map { "Only \($0)" } ?? "All spending"
        let how = page.hasRatio && page.choices.tag != "Private" ? page.choices.mine ? ", your share" : ", whole cost" : ""
        return what + how + (page.choices.leaveOutEvents ? ", without events" : "")
    }

    private func explained(_ page: SummaryAnswer) -> String {
        guard page.hasRatio else { return "" }
        let partner = ledger.partner
        if page.choices.tag == "Private" { return "Every amount is all yours." }
        guard page.choices.mine else { return "Shared costs count in full, \(partner)’s part included." + (page.forPartner == nil ? "" : " So does what you bought for \(partner) alone.") }
        return "Shared costs count with your \(page.ratio ?? "share"). " + (page.choices.tag == nil ? "What is private is all yours." : "\(partner)’s part is left out.")
            + (page.forPartner == nil ? "" : " What you bought for \(partner) alone isn’t in it.")
    }

    // MARK: Below them

    @ViewBuilder private func notes(_ page: SummaryAnswer) -> some View {
        if page.owed != nil || page.uncategorized > 0 || !page.checks.isEmpty {
            Card {
                if let owed = page.owed {
                    Button { ledger.goTo = .partner } label: {
                        HStack(spacing: 12) {
                            Image(systemName: Place.partner.symbol).foregroundStyle(Color.accent).accessibilityHidden(true)
                            Text(Words.owed(owed, page.currency, partner: ledger.partner)).fontWeight(.semibold).monospacedDigit()
                            Text("today").font(.subheadline).foregroundStyle(.secondary)
                            Spacer()
                            Chevron()
                        }
                        .padding(.horizontal, 16).frame(minHeight: 44)
                    }
                    .buttonStyle(LineStyle())
                }
                if page.uncategorized > 0 {
                    AskRow(text: page.uncategorized == 1 ? "1 payment has no category yet, \(Words.amount(page.uncategorizedAmount, page.currency)). It’s left out until you sort it."
                        : "\(page.uncategorized) payments have no category yet, \(Words.amount(page.uncategorizedAmount, page.currency)) in all. They’re left out until you sort them.") {
                        Button(page.uncategorized == 1 ? "Sort it" : "Sort them") { Task { await ledger.sort(month: page.uncategorizedMonth ?? ledger.month) } }
                    }
                }
                ForEach(page.checks) { check in
                    AskRow(text: Self.says(check, page.currency)) { Button(check.count == 1 ? "Show it" : "Show them") { open(check.kind) } }
                }
            }
        }
    }

    private static func says(_ check: SummaryAnswer.Check, _ currency: String) -> String {
        let isOne = check.count == 1
        return switch check.kind {
        case "otherCurrency": isOne ? "1 payment isn’t in \(currency) and is left out." : "\(check.count) payments aren’t in \(currency) and are left out."
        case "cardTwice": isOne ? "1 credit card repayment counts, and so do payments with a card it can be for." : "\(check.count) credit card repayments count, and so do payments with cards they can be for."
        case "noTag": isOne ? "1 payment is neither Shared nor Private." : "\(check.count) payments are neither Shared nor Private."
        default: isOne ? "1 transfer has no other side. A statement may be missing." : "\(check.count) transfers have no other side. A statement may be missing."
        }
    }

    private func title(of what: String) -> String {
        switch what {
        case "income": "Income"
        case "invested": "Invested"
        case "spending": page?.choices.tag.map { "\($0) spending" } ?? "Spending"
        case "otherCurrency": "In other currencies"
        case "cardTwice": "Credit card repayments"
        case "noTag": "Neither Shared nor Private"
        case "oneSided": "Transfers without their other side"
        default: "Payments"
        }
    }

    // MARK: The cards

    private func spending(_ page: SummaryAnswer) -> some View {
        let view = choices?.view ?? page.choices.view ?? "table"
        return VStack(spacing: 14) {
            let title = view == "table" ? "Spending by category" : view == "flow" ? "Where the money went" : page.isYear ? "Spending by month" : "Spending by day"
            let picker = Picker("Show as", selection: Binding { view } set: { next in change { $0.view = next } }) {
                Text("Table").tag("table")
                Text("Calendar").tag("calendar")
                Text("Flow").tag("flow")
            }
            .pickerStyle(.segmented).labelsHidden().fixedSize()
            ViewThatFits(in: .horizontal) {
                HStack { CardTitle(title).fixedSize(); Spacer(); picker }
                VStack(alignment: .leading, spacing: 10) { CardTitle(title); picker }
            }
            switch view {
            case "calendar": SpendingCalendar(page: page) { cell in
                if page.isYear { ledger.isYear = false; Task { await ledger.show(month: cell) } } else { open("day \(cell)") }
            }
            case "flow": FlowChart(page: page, partner: ledger.partner, open: open)
            default: SpendingTable(page: page, partner: ledger.partner, opened: $opened, open: open)
            }
        }
        .frame(maxWidth: .infinity)
    }

    @ViewBuilder private func facts(_ page: SummaryAnswer) -> some View {
        if let facts = page.facts, !facts.facts.isEmpty || facts.isWaiting {
            VStack(spacing: 14) {
                CardTitle("Noticed in \(Words.monthOnly(page.period))")
                FactsCard(facts: facts, currency: page.currency) { peek = Peek(what: $0, isFact: true) }
            }
        }
    }

    private func inOut(_ page: SummaryAnswer) -> some View {
        VStack(spacing: 14) {
            CardTitle("Money in and out")
            InOutCard(page: page) { month in
                ledger.isYear = false
                Task { await ledger.show(month: month) }
            }
        }
    }

    private func investing(_ page: SummaryAnswer) -> some View {
        VStack(spacing: 14) {
            CardTitle("Investing")
            InvestingCard(investing: page.investing, currency: page.currency, isYear: page.isYear)
        }
    }
}

/// Income, Spending, Invested and Net.
struct Figures: View {
    let page: SummaryAnswer
    let partner: String
    let isNarrow: Bool
    let open: (String) -> Void
    let showEvents: () -> Void

    var body: some View {
        Group {
            if isNarrow {
                VStack(spacing: 0) {
                    HStack(alignment: .top, spacing: 0) { income; line; spending }.fixedSize(horizontal: false, vertical: true)
                    Divider()
                    HStack(alignment: .top, spacing: 0) { invested; line; net }.fixedSize(horizontal: false, vertical: true)
                }
            } else {
                HStack(alignment: .top, spacing: 0) { income; line; spending; line; invested; line; net }.fixedSize(horizontal: false, vertical: true)
            }
        }
    }

    private var line: some View { Divider().padding(.vertical, 14) }

    private var income: some View {
        figure("Income", Words.amount(page.income, page.currency, signed: true), isGreen: Words.number(page.income) > 0, opens: "income") {
            if let before = page.incomeBefore { Text(compared(page.income, before)) } else if page.isYear { Text(Words.count(page.months, "month", "months")) }
        }
    }

    private var spending: some View {
        VStack(alignment: .leading, spacing: 0) {
            figure(page.choices.tag.map { "\($0) spending" } ?? "Spending", Words.amount(page.spending, page.currency, signed: true), isGreen: Words.number(page.spending) > 0, opens: "spending") {
                if let other = page.otherSpending { Text("\(page.choices.mine ? "The whole cost" : "Your share alone") is \(Words.amount(other, page.currency))") }
                if let before = page.spendingBefore { Text(compared(page.spending, before, isOut: true)) }
            }
            if let first = page.events.first {
                Button { page.events.count == 1 ? open("event \(first.id)") : showEvents() } label: {
                    HStack(alignment: .firstTextBaseline, spacing: 6) {
                        Image(systemName: "airplane").imageScale(.small).accessibilityHidden(true)
                        Text(page.events.count == 1 ? Words.amount(first.amount, page.currency) + " for \(first.name)" : "\(sumOfEvents) for \(page.events.count) events").multilineTextAlignment(.leading)
                    }
                    .font(.footnote).foregroundStyle(Color.accent).padding(.horizontal, 16).padding(.bottom, 14).contentShape(.rect)
                }
                .buttonStyle(.plain)
            }
        }
    }

    private var sumOfEvents: String {
        Words.amount("\(page.events.reduce(Decimal(0)) { $0 + (Decimal(string: $1.amount) ?? 0) })", page.currency)
    }

    private var invested: some View {
        let (invested, income) = (Words.number(page.invested), Words.number(page.income))
        return figure("Invested", Words.amount(page.invested, page.currency), opens: "invested") {
            if invested < 0 { Text("More taken out than put in") } else if income > 0 { Text("\((invested / income).formatted(.percent.precision(.fractionLength(1)))) of income") }
            if let outside = page.investedOutside { Text("\(Words.amount(outside, page.currency)) outside your bank accounts") }
        }
    }

    private var net: some View {
        figure("Net", Words.amount(page.net, page.currency), opens: nil) {
            Text(page.net.hasPrefix("-") ? "More went out than came in" + (page.hasRatio ? ", with your share of spending" : "") : "Left over after \(page.hasRatio ? "your share of " : "")spending and investing")
        }
    }

    private func figure(_ name: String, _ amount: String, isGreen: Bool = false, opens: String?, @ViewBuilder notes: () -> some View) -> some View {
        let content = VStack(alignment: .leading, spacing: 3) {
            HStack { Text(name).font(.subheadline).foregroundStyle(.secondary); Spacer(); if opens != nil { Chevron() } }
            Text(amount).font(.title2.bold()).monospacedDigit().lineLimit(1).minimumScaleFactor(0.6).fixedSize(horizontal: false, vertical: true).foregroundStyle(isGreen ? Color.moneyIn : .primary)
            VStack(alignment: .leading, spacing: 2) { notes() }.font(.footnote).foregroundStyle(.secondary).multilineTextAlignment(.leading)
        }
        .padding(.horizontal, 16).padding(.vertical, 14).frame(maxWidth: .infinity, alignment: .topLeading)
        return Group {
            if let opens { Button { open(opens) } label: { content }.buttonStyle(LineStyle()).accessibilityHint("Shows its payments") } else { content.accessibilityElement(children: .combine) }
        }
    }

    private func compared(_ now: String, _ then: String, isOut: Bool = false) -> String {
        guard let now = Decimal(string: now), let then = Decimal(string: then), let before = page.before else { return "" }
        let name = !page.isYear ? Words.monthOnly(before) : page.months == 12 ? before : "the same months of \(before)"
        let more = isOut ? then - now : now - then
        return more == 0 ? "Same as \(name)" : "\(Words.amount("\(abs(more))", page.currency)) \(more > 0 ? "more" : "less") than \(name)"
    }
}
