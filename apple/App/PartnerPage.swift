import SwiftUI

/// Who owes whom, how it comes about and what the partner paid. The C# code (PartnerPage.cs) works all of it out.
struct PartnerPage: View {
    enum Dialog: Identifiable {
        case add, settle, start, change(PartnerAnswer.Made)
        var id: String { if case .change(let made) = self { made.id } else { "\(self)" } }
    }

    @Environment(Ledger.self) private var ledger
    @Environment(\.isWide) private var isWide
    @State private var isChoosing = false
    @State private var page: PartnerAnswer?
    @State private var peek: Peek?
    @State private var dialog: Dialog?
    @State private var hasAllMonths = false
    @State private var position = ScrollPosition()

    private struct Reading: Equatable { let period: String; let version: Int }
    private var partner: String { ledger.partner }

    var body: some View {
        ScrollView {
            if let page, page.state == "counted" {
                Group {
                    if isWide {
                        HStack(alignment: .top, spacing: 18) {
                            VStack(spacing: 24) { result(page); sum(page); spending(page) }
                            VStack(spacing: 24) { made(page); months(page) }.frame(width: 316)
                        }
                    } else {
                        VStack(spacing: 24) {
                            // Beside the tabs and the buttons there is no room for the month in the toolbar.
                            MonthControl(ledger: ledger, isWide: true, isChoosing: $isChoosing, hasYear: true)
                                .padding(.horizontal, 6).padding(.vertical, 3).glassEffect().frame(maxWidth: .infinity, alignment: .leading)
                            result(page); sum(page); spending(page); made(page); months(page)
                        }
                    }
                }
                .padding(.horizontal, 20).padding(.vertical, 14)
            }
        }
        .scrollPosition($position)
        .fillsPage()
        .overlay { if let page, page.state != "counted" { nothing(page) } }
        .background(Color.page, ignoresSafeAreaEdges: .all)
        .navigationTitle(Place.partner.title(partner: ledger.state.partner))
        .navigationSubtitle(page?.countedFrom.map { "Shared costs and paying back, counted since \(Words.longDay($0))" } ?? " ")
        .toolbar {
            LedgerToolbar(ledger: ledger, isWide: isWide, isChoosing: $isChoosing, hasYear: true, hasMonth: isWide)
            // Also before the page is read: with items that come later, the month finds no room in an upright toolbar.
            if page == nil || page?.countedFrom != nil {
                ToolbarItemGroup(placement: .primaryAction) {
                    if isWide { Button("Add a payment \(partner) made", systemImage: "plus") { dialog = .add } }
                    Menu("More", systemImage: "ellipsis") {
                        if !isWide { Button("Add a payment \(partner) made…", systemImage: "plus") { dialog = .add } }
                        Button("Change the starting point…", systemImage: "flag") { dialog = .start }
                    }
                    .disabled(page == nil)
                }
                if isWide, page?.isEven == false {
                    ToolbarSpacer(.fixed, placement: .primaryAction)
                    ToolbarItem(placement: .primaryAction) { Button("Settled up…") { dialog = .settle }.buttonStyle(.glassProminent).tint(.mainButton) }
                }
            }
        }
        .sheet(item: $peek) { peek in PaymentsSheet(peek: peek, period: ledger.period, title: Self.title(of: peek.what, partner)).presentationSizing(.form) }
        .sheet(item: $dialog) { dialog in
            if let page {
                Group {
                    switch dialog {
                    case .add: PartnerPaymentSheet(page: page, known: nil)
                    case .change(let made): PartnerPaymentSheet(page: page, known: made)
                    case .settle: SettleSheet(page: page)
                    case .start: StartSheet(page: page)
                    }
                }
                .presentationSizing(.form)
            }
        }
        .task(id: Reading(period: ledger.period, version: ledger.version)) {
            if let read = await ledger.partnerPage(ledger.period), !Task.isCancelled { page = read }
        }
        #if TRIAL
        .task {
            if SelfCheck.has("--year") { ledger.isYear = true }
            while page == nil { try? await Task.sleep(for: .milliseconds(100)) }
            if SelfCheck.has("--stop") { _ = await ledger.stopCounting() }
            if SelfCheck.has("--settled"), let page { _ = await ledger.settle(on: Words.stored(.now), owed: page.now, isLetGo: false) }
            if SelfCheck.has("--paid") { dialog = .add }
            if SelfCheck.has("--settle") { dialog = .settle }
            if SelfCheck.has("--start") { dialog = .start }
            if let line = SelfCheck.word(after: "--line") { peek = Peek(what: line, isPartner: true) }
            if SelfCheck.has("--bottom") { try? await Task.sleep(for: .seconds(2)); position.scrollTo(edge: .bottom) }
        }
        #endif
    }

    private func open(_ what: String) { peek = Peek(what: what, isPartner: true) }

    // MARK: Nothing to count

    @ViewBuilder private func nothing(_ page: PartnerAnswer) -> some View {
        if page.state == "before", let from = page.countedFrom {
            ContentUnavailableView {
                Label("Counted since \(Words.longDay(from))", systemImage: Place.partner.symbol)
            } description: {
                Text("Nobody owes anything for \(Words.period(page.period)). \(Words.owedNow(page.now, page.currency, partner: partner)).")
            } actions: {
                Button("Show the latest month") { if let latest = page.months.first { show(latest.month) } }
                Button("Change the starting point…") { dialog = .start }
            }
        } else {
            ContentUnavailableView {
                Label("Who owes whom isn’t counted", systemImage: Place.partner.symbol)
            } description: {
                Text("Shared and Private still work. Start counting to see what you and \(partner) owe each other.")
            } actions: {
                Button("Start counting…") { dialog = .start }
            }
        }
    }

    // MARK: The result

    private func result(_ page: PartnerAnswer) -> some View {
        VStack(alignment: .leading, spacing: 14) {
            VStack(alignment: .leading, spacing: 4) {
                Text(headline(page)).font(.title.bold()).monospacedDigit().accessibilityAddTraits(.isHeader)
                Text(below(page)).foregroundStyle(.secondary).monospacedDigit()
            }
            .fixedSize(horizontal: false, vertical: true)
            .padding(.horizontal, 16)
            if !isWide, !page.isEven {
                Button("Settled up…") { dialog = .settle }.buttonStyle(.bordered).buttonBorderShape(.capsule).controlSize(.large).padding(.horizontal, 16)
            }
            ForEach(page.asks) { ask in
                let isIn = !ask.amount.hasPrefix("-")
                AskRow(text: isIn ? "\(ask.name) sent you \(Words.size(ask.amount, ask.currency)) on \(Words.shortDay(ask.date))" : "You sent \(ask.name) \(Words.size(ask.amount, ask.currency)) on \(Words.shortDay(ask.date))",
                       detail: isIn ? "If \(partner) is paying you back, it isn’t income, and \(partner) owes you less." : "If you are paying \(partner) back, it isn’t spending, and you owe less.", symbol: Place.partner.symbol) {
                    Button("Paying back") { Task { await ledger.answer(ask.id, isPayingBack: true) } }
                    Button("Something else") { Task { await ledger.answer(ask.id, isPayingBack: false) } }
                }
                .clipShape(.rect(cornerRadius: 24))
            }
            if page.isNow, page.unsorted > 0 {
                let isOne = page.unsorted == 1
                AskRow(text: "\(Words.count(page.unsorted, "payment has", "payments have")) no category yet, \(Words.amount(page.unsortedAmount, page.currency))\(isOne ? "" : " in all")",
                       detail: isOne ? "It’s left out until you sort it." : "They’re left out until you sort them.") {
                    Button(isOne ? "Sort it" : "Sort them") { Task { await ledger.sort(month: page.unsortedMonth ?? ledger.month) } }
                }
                .clipShape(.rect(cornerRadius: 24))
            }
        }
        .frame(maxWidth: .infinity, alignment: .leading)
    }

    private func headline(_ page: PartnerAnswer) -> String {
        if page.isNow { return Words.owed(page.now, page.currency, partner: partner) }
        return "\(Words.owedThen(page.end, page.currency, partner: partner)) at the end of \(page.isYear ? page.period : Words.monthOnly(page.period))"
    }

    private func below(_ page: PartnerAnswer) -> String {
        guard page.isNow else { return "\(Words.owedNow(page.now, page.currency, partner: partner))." }
        if let day = page.settledOn { return "Settled up on \(Words.shortDay(day)). New shared costs count from here." }
        return page.lastPayment.map { "Today, with statements to \(Words.shortDay($0))" } ?? "Today"
    }

    // MARK: How it comes about

    private func sum(_ page: PartnerAnswer) -> some View {
        VStack(alignment: .leading, spacing: 12) {
            heading("How it comes about", page.from.flatMap { from in page.to.map { Words.range(from, $0, isLong: true) } } ?? "")
            Card {
                ForEach(page.lines) { line in
                    if line.kind == "start" {
                        row(name(line, page), detail(line, page), signed(line.amount, page), hasChevron: false)
                    } else {
                        Button { open(line.kind) } label: { row(name(line, page), detail(line, page), signed(line.amount, page), hasChevron: true) }
                            .buttonStyle(LineStyle()).accessibilityHint("Shows its payments")
                    }
                    Divider().padding(.horizontal, 16)
                }
                HStack(alignment: .firstTextBaseline) {
                    Text(resultWords(page))
                    Spacer(minLength: 12)
                    if Words.number(page.end) != 0 { Text(Words.size(page.end, page.currency)).monospacedDigit() }
                }
                .fontWeight(.semibold).padding(.horizontal, 16).frame(minHeight: 46).accessibilityElement(children: .combine)
            }
            VStack(alignment: .leading, spacing: 6) {
                Text("Plus: \(partner) owes you more. Minus: \(partner) owes you less.")
                if let joint = page.joint { Text("Paid from the joint account: \(Words.amount(joint, page.currency)). Shared, so it counts in Summary, but nobody owes anything for it.") }
                if page.otherCurrency > 0 { Text("\(Words.count(page.otherCurrency, "shared payment isn’t", "shared payments aren’t")) in \(page.currency) and left out.") }
            }
            .font(.footnote).foregroundStyle(.secondary).padding(.horizontal, 16)
        }
    }

    private func signed(_ amount: String, _ page: PartnerAnswer) -> String { Words.amount(amount, page.currency, signed: true) }

    private func row(_ name: String, _ detail: String, _ amount: String, hasChevron: Bool) -> some View {
        HStack(spacing: 10) {
            VStack(alignment: .leading, spacing: 2) {
                Text(name)
                if !detail.isEmpty { Text(detail).font(.subheadline).foregroundStyle(.secondary) }
            }
            .multilineTextAlignment(.leading)
            Spacer(minLength: 12)
            Text(amount).monospacedDigit().fixedSize()
                .accessibilityLabel(amount.hasPrefix("+") ? "plus \(amount.dropFirst())" : amount.first.map { "-−".contains($0) } == true ? "minus \(amount.dropFirst())" : amount)
            // The amounts stand below each other, with or without it.
            if hasChevron { Chevron() } else { Chevron().hidden() }
        }
        .padding(.horizontal, 16).padding(.vertical, 8).frame(minHeight: 52)
        .accessibilityElement(children: .combine)
    }

    static func title(of kind: String, _ partner: String) -> String {
        switch kind {
        case "both": "\(partner)’s share of what you paid for both"
        case "partner": "What you bought for \(partner) alone"
        case "made": "Your share of what \(partner) paid"
        case "paidBack": "\(partner) paid you back"
        case "paidPartner": "You paid \(partner)"
        case "settled": "Settled up"
        default: "Payments"
        }
    }

    private func name(_ line: PartnerAnswer.Line, _ page: PartnerAnswer) -> String {
        guard line.kind == "start" else { return Self.title(of: line.kind, partner) }
        let owed = Words.number(line.amount)
        return owed == 0 ? "You were even at the start" : owed > 0 ? "\(partner) owed you at the start" : "You owed \(partner) at the start"
    }

    private func detail(_ line: PartnerAnswer.Line, _ page: PartnerAnswer) -> String {
        let transfers = Words.count(line.count, "transfer", "transfers")
        return switch line.kind {
        case "start": line.date.map(Words.shortDay) ?? ""
        case "both", "partner", "made":
            "\(Words.amount(line.whole ?? "0", page.currency)) in \(Words.count(line.count, "payment", "payments"))" + (line.ratio.map { ", your share \($0)" } ?? "")
        case "paidBack": line.account.map { "\(transfers) to \($0)" } ?? transfers
        case "paidPartner": line.account.map { "\(transfers) from \($0)" } ?? transfers
        default: line.date.map(Words.shortDay) ?? "\(line.count) times"
        }
    }

    private func resultWords(_ page: PartnerAnswer) -> String {
        let owed = Words.number(page.end)
        let when = page.isNow ? "" : " on \(page.to.map(Words.shortDay) ?? "")"
        if owed == 0 { return page.isNow ? "You are even" : "You were even\(when)" }
        if page.isNow { return owed > 0 ? "\(partner) owes you" : "You owe \(partner)" }
        return (owed > 0 ? "\(partner) owed you" : "You owed \(partner)") + when
    }

    private func heading(_ text: String, _ aside: String) -> some View {
        HStack(alignment: .firstTextBaseline) {
            CardTitle(text)
            if !aside.isEmpty { Text(aside).foregroundStyle(.secondary).monospacedDigit().fixedSize().padding(.trailing, 16) }
        }
    }

    // MARK: Shared spending

    @ViewBuilder private func spending(_ page: PartnerAnswer) -> some View {
        if !page.categories.isEmpty {
            VStack(alignment: .leading, spacing: 12) {
                heading("Shared spending", Words.amount(page.spending, page.currency))
                Card {
                    ForEach(Array(page.categories.enumerated()), id: \.element.id) { index, line in
                        if index > 0 { Divider().padding(.leading, 56).padding(.trailing, 16) }
                        Button { open("category \(line.id)") } label: { SharedLine(line: line, currency: page.currency) }.buttonStyle(LineStyle()).accessibilityHint("Shows its payments")
                    }
                }
                Text("Whole costs, whoever paid.").font(.footnote).foregroundStyle(.secondary).padding(.horizontal, 16)
            }
        }
    }

    // MARK: What the partner paid

    private func made(_ page: PartnerAnswer) -> some View {
        VStack(alignment: .leading, spacing: 12) {
            CardTitle("Payments \(partner) made")
            Card {
                ForEach(page.made) { paid in
                    Button { dialog = .change(paid) } label: {
                        row(paid.what, "\(Words.shortDate(paid.date)), \(paid.yours.map { "yours \(Words.amount($0, paid.currency))" } ?? "not counted")", Words.amount("-" + paid.amount, paid.currency), hasChevron: true)
                    }
                    .buttonStyle(LineStyle())
                    Divider().padding(.horizontal, 16)
                }
                Button { dialog = .add } label: {
                    Label("Add a payment \(partner) made…", systemImage: "plus").foregroundStyle(Color.accent).padding(.horizontal, 16).frame(maxWidth: .infinity, minHeight: 46, alignment: .leading)
                }
                .buttonStyle(LineStyle())
            }
            Text("You type these in. Only your own statements are imported.").font(.footnote).foregroundStyle(.secondary).padding(.horizontal, 16)
        }
    }

    // MARK: Month by month

    private func months(_ page: PartnerAnswer) -> some View {
        VStack(alignment: .leading, spacing: 12) {
            CardTitle("Month by month")
            Card {
                let shown = hasAllMonths ? page.months : Array(page.months.prefix(12))
                ForEach(Array(shown.enumerated()), id: \.element.id) { index, month in
                    if index > 0 { Divider().padding(.horizontal, 16) }
                    let isChosen = !page.isYear && month.month == page.period
                    Button { show(month.month) } label: {
                        HStack {
                            VStack(alignment: .leading, spacing: 2) {
                                // The year only where the list goes into another one.
                                Text(month.month.prefix(4) == page.months[0].month.prefix(4) ? Words.monthOnly(month.month) : Words.month(month.month))
                                Text(paidBack(month, isLatest: index == 0, page)).font(.subheadline).foregroundStyle(.secondary)
                            }
                            Spacer()
                            Text(Words.amount(month.end, page.currency, signed: true)).monospacedDigit()
                        }
                        .padding(.horizontal, 16).padding(.vertical, 8).background(isChosen ? Color.accent.opacity(0.14) : .clear)
                    }
                    .buttonStyle(LineStyle()).accessibilityElement(children: .combine).accessibilityAddTraits(isChosen ? .isSelected : [])
                }
                if page.months.count > shown.count {
                    Divider().padding(.horizontal, 16)
                    Button { hasAllMonths = true } label: { Text("Show all \(page.months.count)").foregroundStyle(Color.accent).padding(.horizontal, 16).frame(maxWidth: .infinity, minHeight: 46, alignment: .leading) }.buttonStyle(LineStyle())
                }
            }
            Text("What stood at the end of each month. A minus means you owed \(partner).").font(.footnote).foregroundStyle(.secondary).padding(.horizontal, 16)
        }
    }

    private func paidBack(_ month: PartnerAnswer.Month, isLatest: Bool, _ page: PartnerAnswer) -> String {
        let paid = Words.number(month.paidBack)
        if month.isSettled { return "Settled up" }
        return paid > 0 ? "Paid back \(Words.amount(month.paidBack, page.currency))" : paid < 0 ? "You paid \(Words.size(month.paidBack, page.currency))" : isLatest ? "Nothing paid back yet" : "Nothing paid back"
    }

    private func show(_ month: String) {
        ledger.isYear = false
        Task { await ledger.show(month: month) }
    }
}

private struct SharedLine: View {
    @ScaledMetric private var nameWidth: CGFloat = 152
    @ScaledMetric private var amountWidth: CGFloat = 86
    let line: SummaryAnswer.Line
    let currency: String

    var body: some View {
        HStack(spacing: 12) {
            CategoryIcon(name: line.icon).font(.title3).foregroundStyle(.secondary).frame(width: 28).accessibilityHidden(true)
            Text(line.name).lineLimit(1).frame(width: nameWidth, alignment: .leading)
            Bar(part: line.part, shared: line.part).frame(height: 8)
            Text(Words.amount(line.total, currency)).monospacedDigit().fixedSize().frame(minWidth: amountWidth, alignment: .trailing)
            Chevron()
        }
        .padding(.horizontal, 16).frame(minHeight: 46).accessibilityElement(children: .combine)
    }
}

// MARK: - Sheets

/// Something the partner paid. What it comes to is counted while it is typed.
struct PartnerPaymentSheet: View {
    @Environment(\.dismiss) private var dismiss
    @Environment(Ledger.self) private var ledger
    @State private var amount = ""
    @State private var what = ""
    @State private var date = Date.now
    @State private var category: CategoryChoice?
    /// Only what the user picked. The usual one goes with the category.
    @State private var kind: String?
    @State private var tried: PartnerTry?
    @FocusState private var isOnAmount: Bool
    let page: PartnerAnswer
    let known: PartnerAnswer.Made?

    private var sum: Decimal { Words.typed(amount) ?? 0 }
    private var wish: PartnerWish { PartnerWish(id: known?.id, date: Words.stored(date), what: what.trimmingCharacters(in: .whitespaces), amount: "\(sum)", kind: kind, category: category?.id) }

    var body: some View {
        SheetFrame(title: known == nil ? "Add a payment \(ledger.partner) made" : "A payment \(ledger.partner) made", action: known == nil ? "Add" : "Save", isReady: sum > 0 && wish.what != "", run: { await ledger.save(wish) }) {
            Section {
                LabeledContent("Amount") { AmountField(text: $amount).focused($isOnAmount) }
                LabeledContent("What for") { TextField("What for", text: $what, prompt: Text("Winter shoes")).labelsHidden().multilineTextAlignment(.trailing) }
                DatePicker("Date", selection: $date, in: ...max(Date.now, date), displayedComponents: .date)
                LabeledContent("Category") { CategoryButton(payment: nil, choice: category) { category = $0 } }
            }
            Section {
                Picker("Paid for", selection: Binding { kind ?? tried?.kind ?? "" } set: { kind = $0 }) {
                    ForEach(tried?.kinds ?? page.kinds) { kind in
                        VStack(alignment: .leading, spacing: 2) {
                            Text(kind.name)
                            Text(kind.isForUser ? "You owe \(ledger.partner) all of it" : "You \(kind.mine), \(ledger.partner) \(kind.theirs)").font(.subheadline).foregroundStyle(.secondary)
                        }
                        .tag(kind.id)
                    }
                }
                .pickerStyle(.inline).labelsHidden()
            } header: {
                Text("Paid for")
            } footer: {
                Text(comesTo).monospacedDigit()
            }
            if let known {
                Section { Button("Delete this payment", role: .destructive) { Task { await ledger.delete(partnerPayment: known.id); dismiss() } } }
            }
        }
        .onAppear {
            if let known {
                (amount, what, date, category, kind) = (known.amount, known.what, Words.day(stored: known.date), known.category, known.kind)
            } else {
                // The month that is being looked at, while it is over.
                date = min(Words.day(stored: Words.lastDay(of: ledger.month)), .now)
                isOnAmount = true
            }
        }
        .task(id: wish) { tried = await ledger.tryOut(wish) }
    }

    private var comesTo: String {
        guard let tried else { return "" }
        if tried.why == "private" { return "Its kind of shared was deleted, so it counts nowhere. Choose what it was for." }
        guard sum > 0, let yours = tried.yours else { return "Without a category it counts between you two, but not in Summary." }
        var words = ["Your share is \(Words.amount(yours, page.currency))."]
        switch tried.why {
        case "before": words.append("It was before \(Words.longDay(page.countedFrom ?? "")), where the count starts, so nobody owes anything for it.")
        case "currency": words.append("The count is in \(page.currency), so it isn’t in it.")
        default: if let then = tried.then { words.append(Words.owedAfter(then, now: page.now, page.currency, partner: ledger.partner)) }
        }
        if category == nil { words.append("Without a category it isn’t in Summary.") }
        return words.joined(separator: " ")
    }
}

/// In cash, or let go. What comes by bank is asked about when its statement is imported.
struct SettleSheet: View {
    @Environment(Ledger.self) private var ledger
    @State private var isLetGo = false
    @State private var date = Date.now
    @State private var owed: String?
    let page: PartnerAnswer

    private var isEven: Bool { Words.number(owed ?? "0") == 0 }

    var body: some View {
        let partner = ledger.partner
        SheetFrame(title: "Settled up", action: "Settle", isReady: !isEven, run: { await ledger.settle(on: Words.stored(date), owed: owed ?? "", isLetGo: isLetGo) }) {
            Section {
                VStack(alignment: .leading, spacing: 4) {
                    Text(Words.owed(owed ?? page.now, page.currency, partner: partner)).font(.title2.bold()).monospacedDigit()
                    Text(isEven ? "There is nothing to settle on that day." : "How did you settle it?").foregroundStyle(.secondary)
                }
                .listRowBackground(Color.clear).listRowInsets(EdgeInsets(top: 0, leading: 16, bottom: 0, trailing: 16))
            }
            Section {
                Picker("How", selection: $isLetGo) {
                    let size = Words.size(owed ?? page.now, page.currency)
                    Text(Words.number(owed ?? page.now) < 0 ? "You paid \(partner) \(size) in cash" : "\(partner) paid you \(size) in cash").tag(false)
                    Text("You agreed to let it go").tag(true)
                }
                .pickerStyle(.inline).labelsHidden()
                DatePicker("Date", selection: $date, in: Words.day(stored: page.countedFrom ?? "2000-01-01")...max(Date.now, Words.day(stored: page.countedFrom ?? "2000-01-01")), displayedComponents: .date)
            } footer: {
                Text("You start again at \(Words.amount("0", page.currency)). Nothing is deleted, and Summary doesn’t change. If the money goes by bank, do nothing here: the app asks about the transfer when you import it.")
            }
        }
        .task(id: "\(Words.stored(date)) \(ledger.version)") { owed = await ledger.owed(on: Words.stored(date)) }
    }
}

struct StartSheet: View {
    @Environment(Ledger.self) private var ledger
    @State private var isCounting = true
    @State private var date = Date.now
    @State private var amount = ""
    @State private var isPartner = true
    @State private var then: String?
    let page: PartnerAnswer

    private struct Wish: Hashable { let date, owed: String }
    /// Nil while what is typed is no amount.
    private var wish: Wish? {
        let typed = amount.trimmingCharacters(in: .whitespaces).isEmpty ? 0 : Words.typed(amount)
        return typed.map { Wish(date: Words.stored(date), owed: "\(isPartner ? $0 : -$0)") }
    }

    var body: some View {
        SheetFrame(title: "Starting point", action: "Save", isReady: !isCounting || wish != nil, run: { await save() }) {
            if page.countedFrom != nil { Section { Toggle("Count who owes whom", isOn: $isCounting) } }
            if isCounting {
                Section {
                    DatePicker("From", selection: $date, displayedComponents: .date)
                    LabeledContent("Owed on that day") { AmountField(text: $amount) }
                    Picker("Who owed", selection: $isPartner) {
                        Text("\(ledger.partner) owed you").tag(true)
                        Text("You owed \(ledger.partner)").tag(false)
                    }
                    .pickerStyle(.segmented).labelsHidden().disabled(wish == nil || Words.number(wish!.owed) == 0)
                } footer: {
                    Text("What was paid before that day doesn’t count." + (then.map { " Then \(Words.inside(Words.owed($0, page.currency, partner: ledger.partner)))." } ?? "")).monospacedDigit()
                }
            } else {
                Section {} footer: { Text("Shared and Private keep working. What you added and marked is kept for when you count again.") }
            }
        }
        .onAppear {
            date = Words.day(stored: page.countedFrom ?? page.startsOn)
            if Words.number(page.startOwed) != 0 { amount = page.startOwed.replacing("-", with: "") }
            isPartner = !page.startOwed.hasPrefix("-")
        }
        .task(id: wish) { then = if let wish { await ledger.tryStart(from: wish.date, owed: wish.owed) } else { nil } }
    }

    private func save() async -> Bool {
        guard isCounting else { return await ledger.stopCounting() }
        guard let wish else { return false }
        return await ledger.saveStart(from: wish.date, owed: wish.owed)
    }
}

extension PartnerAnswer {
    var isEven: Bool { Words.number(now) == 0 }
}

extension Words {
    /// "Maya owed you €4.64", of a time that is over.
    static func owedThen(_ amount: String, _ currency: String, partner: String) -> String {
        let value = number(amount)
        return value == 0 ? "You and \(partner) were even" : value > 0 ? "\(partner) owed you \(size(amount, currency))" : "You owed \(partner) \(size(amount, currency))"
    }

    /// "Now Maya owes you €473.33".
    static func owedNow(_ amount: String, _ currency: String, partner: String) -> String { "Now \(inside(owed(amount, currency, partner: partner)))" }

    /// "Then Maya owes you €446.33, now it’s €473.33."
    static func owedAfter(_ then: String, now: String, _ currency: String, partner: String) -> String {
        let (after, before) = (number(then), number(now))
        if after == before { return "Who owes whom stays the same." }
        let said = "Then \(inside(owed(then, currency, partner: partner)))"
        return after * before > 0 ? "\(said), now it’s \(size(now, currency))." : "\(said). \(owedNow(now, currency, partner: partner))."
    }

    /// In the middle of a sentence, where only a name keeps its capital.
    static func inside(_ text: String) -> String { text.hasPrefix("You ") ? "you" + text.dropFirst(3) : text }
}

extension Ledger {
    func partnerPage(_ period: String) async -> PartnerAnswer? {
        var answer: PartnerAnswer?
        await attempt { answer = try await Core.shared.ask(Question("partnerPage", month: period), as: PartnerAnswer.self) }
        return answer
    }

    func partnerPayments(_ what: String, in period: String) async -> SummaryPayments? {
        var question = Question("partnerPayments", month: period)
        question.name = what
        return try? await Core.shared.ask(question, as: SummaryPayments.self)
    }

    func tryOut(_ wish: PartnerWish) async -> PartnerTry? {
        var question = Question("tryPartnerPayment")
        question.paid = wish
        return try? await Core.shared.ask(question, as: PartnerTry.self)
    }

    func save(_ wish: PartnerWish) async -> Bool {
        var question = Question("savePartnerPayment")
        question.paid = wish
        return await change(question)
    }

    func delete(partnerPayment id: String) async { await change(Question("deletePartnerPayment", id: id)) }
    func answer(_ id: String, isPayingBack: Bool, isAlways: Bool = false) async {
        var question = Question("sayPayingBack", id: id, yes: isPayingBack)
        question.always = isAlways
        await change(question)
    }

    private struct Owed: Decodable { let owed: String }

    func owed(on date: String) async -> String? {
        var question = Question("owedOn")
        question.date = date
        return try? await Core.shared.ask(question, as: Owed.self).owed
    }

    func settle(on date: String, owed: String, isLetGo: Bool) async -> Bool {
        var question = Question("settleUp", yes: isLetGo)
        (question.date, question.owed) = (date, owed)
        return await change(question)
    }

    func removeSettled(_ id: String) async { await change(Question("removeSettled", id: id)) }

    func tryStart(from date: String, owed: String) async -> String? {
        var question = Question("tryStart")
        (question.date, question.owed) = (date, owed)
        return try? await Core.shared.ask(question, as: Owed.self).owed
    }

    func saveStart(from date: String, owed: String) async -> Bool {
        var question = Question("saveStart")
        (question.date, question.owed) = (date, owed)
        return await change(question)
    }

    func stopCounting() async -> Bool { await change(Question("stopCounting")) }
}
