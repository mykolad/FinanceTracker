import SwiftUI

// MARK: - Table

struct SpendingTable: View {
    @ScaledMetric private var nameWidth: CGFloat = 152
    @ScaledMetric private var amountWidth: CGFloat = 86
    let page: SummaryAnswer
    let partner: String
    @Binding var opened: Set<String>
    let open: (String) -> Void

    var body: some View {
        VStack(alignment: .leading, spacing: 12) {
            Card {
                if page.lines.isEmpty { Text("There is no spending for this choice.").foregroundStyle(.secondary).padding(16) }
                ForEach(Array(page.lines.enumerated()), id: \.element.id) { index, line in
                    if index > 0 { Divider().padding(.leading, 56).padding(.trailing, 16) }
                    row(line)
                    if opened.contains(line.id) {
                        ForEach(line.children) { child in
                            Divider().padding(.leading, 56).padding(.trailing, 16)
                            Button { open("category \(child.id)") } label: { part(child) }.buttonStyle(LineStyle()).accessibilityHint("Shows its payments")
                        }
                    }
                }
            }
            if page.hasTags {
                Legend {
                    if page.choices.tag != "Private" {
                        ColorKey(color: .shared, text: "Shared \(Words.amount(page.shared, page.currency))" + (page.forPartner.map { page.choices.mine ? "" : ", of it \(Words.amount($0, page.currency)) for \(partner)" } ?? ""))
                    }
                    if page.choices.tag != "Shared" { ColorKey(color: .own, text: "Private \(Words.amount(page.private, page.currency))") }
                    if Words.number(page.untagged) != 0 { ColorKey(color: .own, text: "Neither yet \(Words.amount(page.untagged, page.currency))") }
                }
                .padding(.horizontal, 16)
            }
        }
    }

    private func row(_ line: SummaryAnswer.Line) -> some View {
        let isOpen = opened.contains(line.id)
        return Button { withAnimation(.snappy) { if isOpen { opened.remove(line.id) } else { opened.insert(line.id) } } } label: {
            HStack(spacing: 12) {
                CategoryIcon(name: line.icon).font(.title3).foregroundStyle(.secondary).frame(width: 28).accessibilityHidden(true)
                Text(line.name).lineLimit(1).frame(width: nameWidth, alignment: .leading)
                if line.isRefund {
                    Text("More refunded than spent").font(.subheadline).foregroundStyle(.secondary).lineLimit(1).frame(maxWidth: .infinity, alignment: .leading)
                } else {
                    Bar(part: line.part, shared: line.sharedPart).frame(height: 8)
                    Text(line.percent, format: .percent).foregroundStyle(.secondary).monospacedDigit().fixedSize().frame(minWidth: 40, alignment: .trailing)
                }
                amount(line)
                Chevron(isOpen: isOpen)
            }
            .padding(.horizontal, 16).frame(minHeight: 46)
        }
        .buttonStyle(LineStyle())
        .accessibilityElement(children: .combine).accessibilityValue(isOpen ? "Open" : "Closed")
    }

    private func part(_ line: SummaryAnswer.Line) -> some View {
        HStack(alignment: .firstTextBaseline, spacing: 10) {
            Text(line.name).lineLimit(1)
            Text(Words.count(line.payments, "payment", "payments")).font(.subheadline).foregroundStyle(.secondary).lineLimit(1)
            Spacer()
            amount(line)
        }
        .padding(.leading, 56).padding(.trailing, 39).frame(minHeight: 44)
    }

    private func amount(_ line: SummaryAnswer.Line) -> some View {
        Text(line.isRefund ? Words.amount(line.total.replacing("-", with: ""), page.currency, signed: true) : Words.amount(line.total, page.currency))
            .foregroundStyle(line.isRefund ? Color.moneyIn : .primary).monospacedDigit().fixedSize().frame(minWidth: amountWidth, alignment: .trailing)
    }
}

extension SummaryAnswer.Line {
    var isRefund: Bool { total.hasPrefix("-") }
}

/// The shared part first, then the private one.
struct Bar: View {
    let part, shared: Double

    var body: some View {
        GeometryReader { area in
            HStack(spacing: 0) {
                Color.shared.frame(width: area.size.width * shared)
                Color.own.frame(width: area.size.width * max(0, part - shared))
            }
            .frame(minWidth: part > 0 ? 3 : 0, alignment: .leading).clipShape(.capsule)
        }
        .accessibilityHidden(true)
    }
}

// MARK: - Calendar

struct SpendingCalendar: View {
    let page: SummaryAnswer
    let open: (String) -> Void

    private var calendar: SummaryAnswer.Calendar { page.calendar }
    private var columns: [GridItem] { Array(repeating: GridItem(.flexible(), spacing: 4), count: page.isYear ? 4 : 7) }

    var body: some View {
        Card {
            VStack(alignment: .leading, spacing: 12) {
                LazyVGrid(columns: columns, spacing: 4) {
                    if !page.isYear {
                        ForEach(Words.weekdays, id: \.self) { Text($0).font(.caption.weight(.medium)).foregroundStyle(.secondary).padding(.bottom, 2) }
                        ForEach(0..<calendar.before, id: \.self) { _ in Color.clear }
                    }
                    ForEach(calendar.cells) { cell in
                        Button { open(cell.id) } label: { label(cell) }
                            .buttonStyle(.plain).disabled(!cell.isKnown || (!page.isYear && Words.number(cell.spent) == 0))
                            .accessibilityLabel(page.isYear ? Words.month(cell.id) : Words.shortDay(cell.id))
                            .accessibilityValue(cell.isKnown ? "\(Words.whole(cell.spent, page.currency)) spent" : "Not known yet")
                    }
                }
                legend.padding(.horizontal, 4)
            }
            .padding(12)
        }
    }

    private func label(_ cell: SummaryAnswer.Calendar.Cell) -> some View {
        let shape = RoundedRectangle(cornerRadius: 10)
        let ink: Color = cell.level == 4 ? .white : cell.isKnown ? .primary : .secondary
        return ZStack {
            if !cell.isKnown { shape.strokeBorder(Color.gray.opacity(0.35)) } else { shape.fill(cell.level == 0 ? Color.gray.opacity(0.14) : Color.shades[min(cell.level, 4) - 1]) }
            Text(page.isYear ? Words.monthName(cell.id) : String(Int(cell.id.suffix(2)) ?? 0)).font(.footnote).padding(8).frame(maxWidth: .infinity, maxHeight: .infinity, alignment: .topLeading)
            if cell.isKnown, cell.level > 0 || Words.number(cell.spent) < 0 {
                Text(Words.whole(cell.spent, page.currency)).font(.footnote.weight(.semibold)).monospacedDigit().lineLimit(1).minimumScaleFactor(0.6)
                    .padding(8).frame(maxWidth: .infinity, maxHeight: .infinity, alignment: .bottomTrailing)
            }
        }
        .foregroundStyle(ink)
        .frame(height: page.isYear ? 84 : 62)
        .contentShape(shape)
    }

    private var legend: some View {
        let limits = calendar.limits.map { Words.whole($0, page.currency) }
        return Legend {
            Text(page.isYear ? "Spent in the month" : "Spent on the day").fixedSize()
            ForEach(Array(limits.enumerated()), id: \.offset) { index, limit in
                // Two limits can be the same in a month with few payments.
                if index == 0 || limits[index - 1] != limit { ColorKey(color: Color.shades[index], text: "\(index == 0 ? "under" : "to") \(limit)") }
            }
            ColorKey(color: Color.shades[3], text: "more")
        }
    }
}

// MARK: - Flow

struct FlowChart: View {
    let page: SummaryAnswer
    let partner: String
    let open: (String) -> Void

    private static let (bar, gap, least): (CGFloat, CGFloat, CGFloat) = (8, 46, 44)
    /// How high all the money is.
    private static let height: CGFloat = 330

    private struct Slot: Sendable { let top, block: CGFloat; let end: SummaryAnswer.Flow.End }

    private var flow: SummaryAnswer.Flow { page.flow }

    var body: some View {
        Card {
            if flow.targets.isEmpty {
                Text("There is no spending to draw for this choice.").foregroundStyle(.secondary).padding(16)
            } else {
                let total = flow.sources.reduce(0) { $0 + Words.number($1.amount) }
                let scale = Self.height / CGFloat(max(total, 0.01))
                let (sources, targets, height) = place(scale)
                HStack(alignment: .top, spacing: 6) {
                    ZStack(alignment: .topLeading) {
                        Canvas { context, size in draw(context, size, sources, targets, scale) }.accessibilityHidden(true)
                        ForEach(Array(sources.enumerated()), id: \.offset) { _, slot in
                            VStack(alignment: .leading, spacing: 0) {
                                Text(name(slot.end)).font(.subheadline)
                                Text(Words.amount(slot.end.amount, page.currency)).fontWeight(.semibold).monospacedDigit()
                            }
                            .fixedSize().accessibilityElement(children: .combine)
                            .frame(height: max(slot.block, 40)).offset(x: Self.bar + 8, y: slot.top + min(0, (slot.block - 40) / 2))
                        }
                    }
                    .frame(height: height)
                    VStack(spacing: 0) {
                        ForEach(Array(targets.enumerated()), id: \.offset) { _, slot in label(slot.end).frame(height: max(slot.block + 8, Self.least)) }
                    }
                    .frame(width: 208)
                }
                .padding(16)
            }
        }
    }

    // The targets below each other, each with room for its name. The sources beside them, in the middle.
    private func place(_ scale: CGFloat) -> ([Slot], [Slot], CGFloat) {
        var y: CGFloat = 0
        let targets = flow.targets.map { end in
            let block = max(1, CGFloat(Words.number(end.amount)) * scale), room = max(block + 8, Self.least)
            defer { y += room }
            return Slot(top: y + (room - block) / 2, block: block, end: end)
        }
        let height = y
        let blocks = flow.sources.map { max(1, CGFloat(Words.number($0.amount)) * scale) }
        let all = blocks.reduce(0, +) + Self.gap * CGFloat(max(0, blocks.count - 1))
        y = max(0, (height - all) / 2)
        let sources = zip(flow.sources, blocks).map { end, block in
            defer { y += block + Self.gap }
            return Slot(top: y, block: block, end: end)
        }
        return (sources, targets, max(height, all))
    }

    private func draw(_ context: GraphicsContext, _ size: CGSize, _ sources: [Slot], _ targets: [Slot], _ scale: CGFloat) {
        let (left, right) = (Self.bar + 4, size.width - Self.bar - 4)
        var from = sources.map(\.top)
        for target in targets {
            var to = target.top
            for (index, amount) in target.end.bands.enumerated() where amount > 0 && index < sources.count {
                let thick = CGFloat(amount) * scale, middle = (left + right) / 2, start = from[index]
                var band = Path()
                band.move(to: CGPoint(x: left, y: start))
                band.addCurve(to: CGPoint(x: right, y: to), control1: CGPoint(x: middle, y: start), control2: CGPoint(x: middle, y: to))
                band.addLine(to: CGPoint(x: right, y: to + thick))
                band.addCurve(to: CGPoint(x: left, y: start + thick), control1: CGPoint(x: middle, y: to + thick), control2: CGPoint(x: middle, y: start + thick))
                band.closeSubpath()
                context.fill(band, with: .color(color(target.end).opacity(sources[index].end.kind == "partner" ? 0.16 : target.end.kind == "category" && !target.end.isShared ? 0.6 : 0.34)))
                from[index] += thick
                to += thick
            }
            context.fill(Path(CGRect(x: size.width - Self.bar, y: target.top, width: Self.bar, height: target.block)), with: .color(color(target.end)))
        }
        for source in sources { context.fill(Path(CGRect(x: 0, y: source.top, width: Self.bar, height: source.block)), with: .color(.goingOut)) }
    }

    private func color(_ end: SummaryAnswer.Flow.End) -> Color { end.kind != "category" ? .goingOut : end.isShared ? .shared : .own }

    @ViewBuilder private func label(_ end: SummaryAnswer.Flow.End) -> some View {
        let what = end.kind == "category" ? "category \(end.id ?? "")" : end.kind == "invested" ? "invested" : nil
        let content = HStack(spacing: 6) {
            Text(name(end)).lineLimit(1).minimumScaleFactor(0.8)
            Spacer(minLength: 0)
            Text(Words.amount(end.amount, page.currency)).monospacedDigit().fixedSize()
        }
        .font(.subheadline).frame(maxHeight: .infinity)
        if let what { Button { open(what) } label: { content }.buttonStyle(LineStyle()).accessibilityHint("Shows its payments") } else { content.accessibilityElement(children: .combine) }
    }

    private func name(_ end: SummaryAnswer.Flow.End) -> String {
        switch end.kind {
        case "income": "Income"
        case "partner": "\(partner)’s part"
        case "you": page.choices.tag == "Private" ? "Private" : "Your part"
        case "refunds": "Refunds"
        case "investments": "From investments"
        case "earlier": "From earlier months"
        case "invested": "Invested"
        case "left": "Left over"
        case "events": "Events, left out"
        case "returned": "Income returned"
        default: end.name
        }
    }
}

// MARK: - Facts

struct FactsCard: View {
    let facts: SummaryAnswer.Facts
    let currency: String
    let open: (String) -> Void

    var body: some View {
        Card {
            ForEach(Array(facts.facts.enumerated()), id: \.offset) { index, fact in
                if index > 0 { Divider().padding(.horizontal, 16) }
                if let opens = fact.opens {
                    Button { open(opens) } label: { row(fact) }.buttonStyle(LineStyle()).accessibilityHint("Shows its payments")
                } else {
                    row(fact).accessibilityElement(children: .combine)
                }
            }
            if facts.isWaiting { note(waiting) }
            if facts.isWhole, !facts.facts.isEmpty { note("These go by whole costs, not by your share.") }
        }
    }

    private func note(_ text: String) -> some View {
        VStack(alignment: .leading, spacing: 0) {
            if !facts.facts.isEmpty { Divider().padding(.horizontal, 16) }
            Text(text).font(.footnote).foregroundStyle(.secondary).padding(.horizontal, 16).padding(.vertical, 10)
        }
    }

    private var waiting: String {
        let behind = facts.behind.map { "\($0.account) has nothing after \(Words.shortDay($0.date))." }.joined(separator: " ")
        return (behind.isEmpty ? "The month isn’t complete yet." : behind) + " Then it is compared with the months before."
    }

    private func row(_ fact: SummaryAnswer.Facts.Fact) -> some View {
        HStack(alignment: .firstTextBaseline, spacing: 10) {
            Image(systemName: symbol(fact)).foregroundStyle(.secondary).frame(width: 22).accessibilityHidden(true)
            VStack(alignment: .leading, spacing: 2) {
                HStack(alignment: .firstTextBaseline) {
                    Text(fact.name.isEmpty ? Words.count(fact.count, "regular payment", "regular payments") : fact.name).fontWeight(.medium).lineLimit(1)
                    Spacer(minLength: 8)
                    Text(Words.amount(fact.amount, currency)).fontWeight(.medium).monospacedDigit().fixedSize()
                }
                Text(says(fact)).font(.subheadline).foregroundStyle(.secondary).multilineTextAlignment(.leading).fixedSize(horizontal: false, vertical: true)
            }
        }
        .padding(.horizontal, 16).padding(.vertical, 10)
    }

    private func symbol(_ fact: SummaryAnswer.Facts.Fact) -> String {
        switch fact.kind {
        case "average": fact.percent >= 0 ? "arrow.up" : "arrow.down"
        case "highest": "arrow.up"
        case "lowest": "arrow.down"
        case "price": Words.number(fact.amount) > Words.number(fact.before ?? "") ? "arrow.up" : "arrow.down"
        case "missing": "exclamationmark.circle"
        default: "repeat"
        }
    }

    private func says(_ fact: SummaryAnswer.Facts.Fact) -> String {
        let date = fact.date ?? ""
        return switch fact.kind {
        case "average": "\(abs(fact.percent).formatted(.percent)) \(fact.percent >= 0 ? "above" : "below") your 6-month average of \(Words.amount(fact.before ?? "", currency))"
        case "lowest", "highest": "\(fact.kind == "lowest" ? "Lowest" : "Highest") \(date.isEmpty ? "in \(fact.count) months" : "since \(Words.month(date))")"
        case "new": "New regular payment, first on \(Words.shortDay(date))"
        case "price": "It was \(Words.amount(fact.before ?? "", currency)) in \(Words.monthOnly(date))"
        case "missing": "Usually comes around \(Words.shortDay(date)) and isn’t in your statements"
        default: "Still expected this month, \(fact.count == 1 ? "on" : "from") \(Words.shortDay(date))"
        }
    }
}

// MARK: - Money in and out, investing

struct InOutCard: View {
    private static let tall: CGFloat = 114
    let page: SummaryAnswer
    let show: (String) -> Void

    var body: some View {
        let most = page.inOut.map { max(Words.number($0.income), Words.number($0.out)) }.max() ?? 0
        Card {
            VStack(alignment: .leading, spacing: 12) {
                Text(says).font(.subheadline).foregroundStyle(.secondary).monospacedDigit()
                HStack(alignment: .bottom, spacing: 0) {
                    ForEach(page.inOut) { month in
                        Button { show(month.month) } label: { column(month, most) }.buttonStyle(LineStyle()).disabled(!month.hasData)
                            .accessibilityLabel(Words.month(month.month))
                            .accessibilityValue(month.hasData ? "\(Words.whole(month.income, page.currency)) in, \(Words.whole(month.out, page.currency)) out" : "No statement")
                    }
                }
                Legend {
                    ColorKey(color: .moneyIn, text: Set(page.inOut.map(\.income)).count == 1 ? "In, \(Words.whole(page.inOut[0].income, page.currency)) each month" : "In")
                    ColorKey(color: .goingOut, text: "Out")
                }
            }
            .padding(16)
        }
    }

    private func column(_ month: SummaryAnswer.Month, _ most: Double) -> some View {
        let isShown = !page.isYear && month.month == page.period
        return VStack(spacing: 6) {
            if page.inOut.count <= 8 {
                Text(month.hasData ? Int(Words.number(month.out).rounded()).formatted() : "–").font(.caption2.weight(isShown ? .bold : .regular)).foregroundStyle(isShown ? .primary : .secondary)
                    .monospacedDigit().lineLimit(1).minimumScaleFactor(0.7)
            }
            HStack(alignment: .bottom, spacing: 2) {
                bar(month.income, most, Color.moneyIn)
                bar(month.out, most, .goingOut)
            }
            .frame(height: Self.tall, alignment: .bottom).opacity(isShown ? 1 : 0.5)
            .overlay(alignment: .bottom) { Divider() }
            Text(page.inOut.count > 8 ? String(Words.monthName(month.month).prefix(1)) : Words.monthName(month.month)).font(.caption.weight(isShown ? .bold : .regular)).foregroundStyle(isShown ? .primary : .secondary)
        }
        .frame(maxWidth: .infinity)
    }

    private func bar(_ amount: String, _ most: Double, _ color: Color) -> some View {
        UnevenRoundedRectangle(topLeadingRadius: 3, topTrailingRadius: 3).fill(color).frame(maxWidth: 14).frame(height: most <= 0 ? 0 : Self.tall * max(0, Words.number(amount)) / most)
    }

    private var says: String {
        let shown = page.isYear ? page.inOut : page.inOut.filter { $0.month == page.period }
        let sum = { (part: KeyPath<SummaryAnswer.Month, String>) in Words.whole("\(shown.reduce(0) { $0 + Words.number($1[keyPath: part]) })", page.currency) }
        return "\(page.isYear ? page.period : Words.monthOnly(page.period))\(page.isSoFar ? " so far" : ""): \(sum(\.income)) in, \(sum(\.out)) out"
    }
}

struct InvestingCard: View {
    let investing: SummaryAnswer.Investing
    let currency: String
    let isYear: Bool

    var body: some View {
        Card {
            VStack(alignment: .leading, spacing: 10) {
                if let goal = investing.goal {
                    Text("Goal: \(investing.percent.map { "\($0.formatted(.percent)) of income, " } ?? "")\(Words.amount(goal, currency))").monospacedDigit()
                    ProgressView(value: investing.reached).tint(.mainButton).accessibilityLabel("Reached")
                }
                HStack {
                    if investing.goal != nil { Text(Words.number(investing.missing) == 0 ? "Reached" : "\(Words.amount(investing.missing, currency)) to go") } else { Text("No goal set") }
                    Spacer()
                    Text("\(Words.amount(investing.total, currency)) since \(Words.monthOnly(investing.since))")
                }
                .font(.subheadline).foregroundStyle(.secondary).monospacedDigit()
            }
            .padding(16)
        }
    }
}

// MARK: - Export

struct ExportSheet: View {
    private enum Span: String, CaseIterable { case month, year, dates }

    @Environment(Ledger.self) private var ledger
    @Environment(\.dismiss) private var dismiss
    @State private var span: Span
    @State private var month = ""
    @State private var first = Date.now
    @State private var last = Date.now
    @State private var isMine: Bool
    @State private var file: URL?
    @State private var problem = ""
    @State private var isSaving = false
    private let period: String
    /// Only the payments of one event, whatever their dates.
    private var event: (id: String, name: String)?

    init(event: String, name: String) {
        self.init(period: "", isMine: false)
        self.event = (event, name)
    }

    init(period: String, isMine: Bool) {
        self.period = period
        _span = State(initialValue: period.count == 4 ? .year : .month)
        _isMine = State(initialValue: isMine)
    }

    #if os(macOS)
    private static let device = "Mac"
    #else
    private static let device = "iPad"
    #endif

    private var wish: ExportWish {
        let year = String(month.prefix(4))
        return switch span {
        case .month: ExportWish(from: month + "-01", to: Words.lastDay(of: month), mine: isMine)
        case .year: ExportWish(from: year + "-01-01", to: year + "-12-31", mine: isMine)
        case .dates: ExportWish(from: Words.stored(first), to: Words.stored(last), mine: isMine)
        }
    }

    var body: some View {
        NavigationStack {
            Form {
                if event == nil {
                    Section {
                        Picker("Which payments", selection: $span) { ForEach(Span.allCases, id: \.self) { Text($0.rawValue.capitalized) } }.pickerStyle(.segmented).labelsHidden()
                    }
                    .listRowBackground(Color.clear).listRowInsets(EdgeInsets())
                }
                Section {
                    if let event { LabeledContent("Event", value: event.name) }
                    switch event == nil ? span : nil {
                    case nil: EmptyView()
                    case .month: Picker("Month", selection: $month) { ForEach(ledger.state.months.reversed(), id: \.self) { Text(Words.month($0)).tag($0) } }
                    case .year: Picker("Year", selection: $month) { ForEach(years, id: \.self) { Text($0.prefix(4)).tag($0) } }
                    case .dates:
                        DatePicker("From", selection: $first, displayedComponents: .date)
                        DatePicker("To", selection: $last, displayedComponents: .date)
                    }
                    if !ledger.state.tags.isEmpty, ledger.state.partner != nil {
                        LabeledContent("Shared costs") {
                            Picker("Shared costs", selection: $isMine) { Text("Whole cost").tag(false); Text("Your share").tag(true) }.pickerStyle(.segmented).labelsHidden().fixedSize()
                        }
                    }
                } footer: {
                    Text(problem.isEmpty ? "Every payment, and the sums by category. The file is made on this \(Self.device). Then you choose where it goes." : problem)
                        .foregroundStyle(problem.isEmpty ? Color.secondary : .decideText)
                }
            }
            .formStyle(.grouped)
            .navigationTitle("Export to Excel")
            #if !os(macOS)
            .navigationBarTitleDisplayMode(.inline)
            #endif
            .toolbar {
                ToolbarItem(placement: .cancellationAction) { Button("Cancel") { dismiss() } }
                #if os(macOS)
                ToolbarItem { if let file { ShareLink(item: file) } }
                ToolbarItem(placement: .confirmationAction) { Button("Save…") { isSaving = true }.disabled(file == nil) }
                #else
                ToolbarItem(placement: .confirmationAction) {
                    if let file { ShareLink(item: file) { Text("Share…") } } else if problem.isEmpty { ProgressView() } else { Button("Share…") {}.disabled(true) }
                }
                #endif
            }
        }
        .fileMover(isPresented: $isSaving, file: file) { result in if case .success = result { dismiss() } }
        .onAppear {
            guard event == nil else { return }
            // Of a year, its latest month that has something, as the list goes by those.
            month = years.first { $0.hasPrefix(period.prefix(4)) && span == .year } ?? (period.count == 4 ? ledger.month : period)
            (first, last) = (Words.day(stored: wish.from), Words.day(stored: wish.to))
        }
        .onChange(of: span) { if span == .year { month = years.first { $0.hasPrefix(month.prefix(4)) } ?? month } }
        .task(id: wish) {
            (file, problem) = (nil, "")
            // The dates can still be changing.
            guard !month.isEmpty || event != nil, (try? await Task.sleep(for: .milliseconds(300))) != nil else { return }
            let made = await ledger.report(wish, ofEvent: event?.id)
            guard !Task.isCancelled else { return }
            switch made {
            case .success(let url): file = url
            case .failure(let error): problem = error.localizedDescription
            }
        }
        .presentationSizing(.form)
        #if os(macOS)
        .frame(minWidth: 520, minHeight: 320)
        #endif
    }

    /// The latest month of each year.
    private var years: [String] {
        var found: [String] = []
        for month in ledger.state.months.reversed() where found.last?.prefix(4) != month.prefix(4) { found.append(month) }
        return found
    }
}
