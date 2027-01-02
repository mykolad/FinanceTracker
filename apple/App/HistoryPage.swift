import SwiftUI

/// Spending over months. The C# code (HistoryPage.cs) adds it up the way Summary does.
struct HistoryPage: View {
    @Environment(Ledger.self) private var ledger
    @State private var page: HistoryAnswer?
    @State private var range: String?
    @State private var choices: SummaryChoices?
    @State private var part: HistoryAnswer.Row?
    @State private var byAccount = false
    @State private var isExporting = false
    @State private var width: CGFloat = 900

    private struct Reading: Equatable { let range: String?; let version: Int; let choices: SummaryChoices? }

    var body: some View {
        ScrollView {
            if let page, let from = page.from, let to = page.to {
                VStack(alignment: .leading, spacing: 24) {
                    VStack(alignment: .leading, spacing: 14) {
                        CountingMenu(counting: Counting(choices: page.choices, hasTags: page.hasTags, hasRatio: page.hasRatio, hasEvents: page.hasEvents, ratio: page.ratio, forPartner: page.forPartner), partner: ledger.partner, isNarrow: width < 620, change: change)
                        FigureStrip(figures: figures(page, from, to), isNarrow: width < 620)
                        if page.uncategorized > 0 {
                            Card {
                                AskRow(text: "\(Words.count(page.uncategorized, "payment has", "payments have")) no category yet and \(page.uncategorized == 1 ? "is" : "are") left out.") {
                                    Button(page.uncategorized == 1 ? "Sort it" : "Sort them") { Task { await ledger.sort(month: page.uncategorizedMonth ?? ledger.month) } }
                                }
                            }
                        }
                    }
                    VStack(spacing: 14) {
                        HStack {
                            CardTitle(page.periods.first?.id.count == 4 ? "Spending by year" : "Spending by month")
                            Picker("Time", selection: Binding { page.range } set: { range = $0 }) { ForEach(page.ranges, id: \.self) { Text($0 == "6" ? "6 months" : $0 == "all" ? "All" : $0).tag($0) } }
                                .pickerStyle(.segmented).labelsHidden().fixedSize()
                        }
                        HistoryChart(page: page, hint: "\(Words.tap) a month to open its Summary.") { bar in Task { await ledger.openSummary(bar.id) } }
                    }
                    VStack(spacing: 14) {
                        HStack {
                            CardTitle(byAccount ? "By account" : "By category")
                            Picker("By", selection: $byAccount) { Text("Categories").tag(false); Text("Accounts").tag(true) }.pickerStyle(.segmented).labelsHidden().fixedSize()
                        }
                        HistoryRows(rows: byAccount ? page.accounts : page.lines, currency: page.currency, hasAverage: true, partner: ledger.partner) { part = $0 }
                    }
                    if !page.events.isEmpty { events(page) }
                }
                .padding(.horizontal, 20).padding(.vertical, 14)
            }
        }
        .onGeometryChange(for: CGFloat.self) { $0.size.width } action: { width = $0 }
        .fillsPage()
        .overlay { if ledger.state.months.isEmpty { NoPaymentsYet(ledger: ledger) } }
        .background(Color.page, ignoresSafeAreaEdges: .all)
        .navigationTitle("History")
        .navigationSubtitle(page.map(Words.time) ?? " ")
        .toolbar {
            ToolbarItem(placement: .primaryAction) { UndoButton(ledger: ledger) }
            ToolbarItem(placement: .primaryAction) { Button("Export to Excel", systemImage: "square.and.arrow.up") { isExporting = true }.disabled(page?.to == nil) }
        }
        .navigationDestination(item: $part) { HistoryPartPage(what: $0.what, name: $0.name).id($0.what) }
        .onChange(of: ledger.requested, initial: true) { if ledger.place == .history, ledger.take([.export]) != nil { isExporting = true } }
        .sheet(isPresented: $isExporting) { ExportSheet(period: String((page?.to ?? ledger.month).prefix(4)), isMine: page?.choices.mine == true) }
        .task(id: Reading(range: range, version: ledger.version, choices: choices)) {
            if let choices { await ledger.keep(choices) }
            if let read = await ledger.history(range), !Task.isCancelled { page = read }
        }
        // The choice is Summary's too, and may have changed there.
        .onAppear { choices = nil; Task { if let read = await ledger.history(range) { page = read } } }
        #if TRIAL
        .task {
            range = SelfCheck.word(after: "--range")
            byAccount = SelfCheck.has("--accounts")
            while page == nil || range != nil && page?.range != range { try? await Task.sleep(for: .milliseconds(100)) }
            if SelfCheck.has("--without") { change { $0.leaveOutEvents = true } }
            if let name = SelfCheck.word(after: "--part") { part = ((page?.lines ?? []) + (page?.accounts ?? [])).first { $0.name == name } }
        }
        #endif
    }

    private func change(_ change: (inout SummaryChoices) -> Void) {
        guard var next = choices ?? page?.choices else { return }
        change(&next)
        choices = next
    }

    private func figures(_ page: HistoryAnswer, _ from: String, _ to: String) -> [Figure] {
        // The months that are over, which is what the average is of.
        let end = page.open == nil ? to : Words.month(to, plus: -1)
        var all = [Figure(name: page.choices.tag.map { "\($0) spending" } ?? "Spending", value: Words.spent(page.total, page.currency), note: Words.count(page.covers, "month", "months") + (page.open.map { ", \(Words.monthOnly($0)) so far" } ?? ""))]
        if let average = page.average { all.append(Figure(name: page.choices.leaveOutEvents ? "An ordinary month" : "Average month", value: Words.spent(average, page.currency), note: Words.months(from, end))) }
        if let highest = page.highest, let lowest = page.lowest, highest.month != lowest.month {
            let isLong = from.prefix(4) != to.prefix(4)
            all.append(Figure(name: "Highest", value: Words.spent(highest.total, page.currency), note: isLong ? Words.month(highest.month) : Words.monthOnly(highest.month)))
            all.append(Figure(name: "Lowest", value: Words.spent(lowest.total, page.currency), note: isLong ? Words.month(lowest.month) : Words.monthOnly(lowest.month)))
        }
        return all
    }

    private func events(_ page: HistoryAnswer) -> some View {
        VStack(spacing: 14) {
            HStack {
                CardTitle("Events in this time")
                Text(Words.spent(page.eventsTotal, page.currency)).monospacedDigit().foregroundStyle(.secondary).padding(.trailing, 4)
            }
            LinedCard(items: page.events) { event in
                Button { ledger.open(.event(event.id), on: .events) } label: {
                    CardLine(icon: AnyView(Image(systemName: Place.events.symbol).foregroundStyle(Color.accent)), title: event.name) { Text(Words.spent(event.amount, page.currency)).monospacedDigit(); Chevron() }
                }
                .buttonStyle(LineStyle()).accessibilityElement(children: .combine)
            }
            if page.choices.leaveOutEvents { Text("The figures above leave them out.").font(.footnote).foregroundStyle(.secondary).frame(maxWidth: .infinity, alignment: .leading).padding(.horizontal, 16) }
        }
    }
}

/// A category, an account, or what the partner paid, over the same months.
struct HistoryPartPage: View {
    @Environment(Ledger.self) private var ledger
    let what, name: String
    @State private var page: HistoryAnswer?
    @State private var part: HistoryAnswer.Row?
    @State private var month: TimeBar?
    @State private var width: CGFloat = 900

    var body: some View {
        ScrollView {
            if let page {
                VStack(alignment: .leading, spacing: 24) {
                    FigureStrip(figures: figures(page), isNarrow: width < 620)
                    VStack(spacing: 14) {
                        CardTitle(page.periods.first?.id.count == 4 ? "Year by year" : "Month by month")
                        HistoryChart(page: page, hint: "\(Words.tap) a month to see its payments.") { month = $0 }
                    }
                    if !page.lines.isEmpty {
                        VStack(spacing: 14) {
                            CardTitle(what.hasPrefix("category") ? "Subcategories" : "By category")
                            HistoryRows(rows: page.lines, currency: page.currency, hasAverage: false, partner: ledger.partner) { part = $0 }
                        }
                    }
                }
                .padding(.horizontal, 20).padding(.vertical, 14)
            }
        }
        .onGeometryChange(for: CGFloat.self) { $0.size.width } action: { width = $0 }
        .background(Color.page, ignoresSafeAreaEdges: .all)
        .navigationTitle(what == "partner" ? "Paid by \(ledger.partner)" : name).largeTitle()
        .navigationSubtitle(page.map(Words.time) ?? " ")
        .toolbar { ToolbarItem(placement: .primaryAction) { UndoButton(ledger: ledger) } }
        .navigationDestination(item: $part) { HistoryPartPage(what: $0.what, name: $0.name).id($0.what) }
        .sheet(item: $month) { PaymentsSheet(peek: Peek(what: what), period: $0.id, title: name).presentationSizing(.form) }
        .task(id: ledger.version) { if let read = await ledger.history(nil, of: what), !Task.isCancelled { page = read } }
    }

    private func figures(_ page: HistoryAnswer) -> [Figure] {
        var all = [Figure(name: "In all", value: Words.spent(page.total, page.currency), note: Words.count(page.payments, "payment", "payments"))]
        if let average = page.average { all.append(Figure(name: "Average month", value: Words.spent(average, page.currency), note: page.hasRatio && page.choices.tag != "Private" ? page.choices.mine ? "Your share" : "Whole cost" : "")) }
        if let highest = page.highest, let lowest = page.lowest, highest.month != lowest.month {
            all.append(Figure(name: "Highest", value: Words.spent(highest.total, page.currency), note: Words.monthOnly(highest.month)))
            all.append(Figure(name: "Lowest", value: Words.spent(lowest.total, page.currency), note: Words.monthOnly(lowest.month)))
        }
        return all
    }
}

private struct HistoryChart: View {
    let page: HistoryAnswer
    let hint: String
    let show: (TimeBar) -> Void

    var body: some View {
        let isYears = page.periods.first?.id.count == 4
        VStack(alignment: .leading, spacing: 12) {
            Card {
                TimeBars(bars: page.periods.map { TimeBar(id: $0.id, name: isYears ? $0.id : page.periods.count > 12 ? String(Words.monthName($0.id).prefix(1)) : Words.monthName($0.id), spoken: Words.period($0.id), total: Words.number($0.total), shared: page.hasTags ? Words.number($0.shared) : Words.number($0.total), isKnown: $0.hasData, isOpen: $0.isOpen) },
                         currency: page.currency, average: isYears ? nil : page.average.map(Words.number), hint: hint, show: show).padding(16)
            }
            Legend {
                if page.hasTags {
                    if Words.number(page.shared) != 0 { ColorKey(color: .shared, text: "Shared") }
                    if Words.number(page.private) != 0 || Words.number(page.untagged) != 0 { ColorKey(color: .own, text: Words.number(page.untagged) == 0 ? "Private" : "Private or neither yet") }
                }
                if !isYears, let average = page.average {
                    HStack(spacing: 6) { Text("- - -").accessibilityHidden(true); Text("Average \(Words.spent(average, page.currency))").monospacedDigit() }.fixedSize()
                }
                if let open = page.open { Text("\(Words.monthOnly(open)) isn’t over, and isn’t in the average").fixedSize() }
            }
            .padding(.horizontal, 16)
            Text(isYears ? hint.replacing("month", with: "year") : hint).font(.footnote).foregroundStyle(.secondary).padding(.horizontal, 16)
        }
    }
}

private struct HistoryRows: View {
    let rows: [HistoryAnswer.Row]
    let currency: String
    let hasAverage: Bool
    let partner: String
    let open: (HistoryAnswer.Row) -> Void

    var body: some View {
        if rows.isEmpty {
            Card { Text("There is no spending for this choice.").foregroundStyle(.secondary).padding(16) }
        } else {
            LinedCard(items: rows) { row in
                Button { open(row) } label: {
                    CardLine(icon: icon(row), title: row.what == "partner" ? "Paid by \(partner)" : row.name, detail: hasAverage && row.perMonth != nil ? "\(Words.spent(row.perMonth ?? "", currency)) a month" : Words.count(row.payments, "payment", "payments")) {
                        ViewThatFits(in: .horizontal) {
                            HStack(spacing: 14) { if rows.first?.bars.count ?? 0 <= 13 { MiniBars(bars: row.bars) }; sum(row) }
                            sum(row)
                        }
                        Chevron()
                    }
                }
                .buttonStyle(LineStyle()).accessibilityElement(children: .combine)
            }
        }
    }

    private func sum(_ row: HistoryAnswer.Row) -> some View { Text(Words.spent(row.total, currency)).monospacedDigit().fixedSize().frame(minWidth: 96, alignment: .trailing) }

    private func icon(_ row: HistoryAnswer.Row) -> AnyView {
        row.what == "partner" ? AnyView(Image(systemName: AppState.Tag.symbol("partner"))) : row.what.hasPrefix("account") ? AnyView(Image(systemName: "building.columns")) : AnyView(CategoryIcon(name: row.icon))
    }
}

extension Words {
    /// "June to November 2026".
    static func time(_ page: HistoryAnswer) -> String {
        guard let from = page.from, let to = page.to else { return "" }
        return from == to ? month(to) : from.prefix(4) == to.prefix(4) ? "\(monthOnly(from)) to \(month(to))" : "\(month(from)) to \(month(to))"
    }

    /// "June to November", with the years only where they differ.
    static func months(_ from: String, _ to: String) -> String {
        from >= to ? monthOnly(to) : from.prefix(4) == to.prefix(4) ? "\(monthOnly(from)) to \(monthOnly(to))" : "\(month(from, short: true)) to \(month(to, short: true))"
    }
}

extension Ledger {
    /// - Parameter range: Nil for the one that was chosen last.
    func history(_ range: String?, of what: String? = nil) async -> HistoryAnswer? {
        var question = Question("history")
        (question.range, question.name) = (range, what)
        return await read(question, as: HistoryAnswer.self)
    }
}
