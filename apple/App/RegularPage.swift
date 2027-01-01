import SwiftUI

/// What repeats. The C# code (RegularPage.cs) finds it; only what the user says about it is kept.
struct RegularPage: View {
    enum Dialog: Identifiable {
        case mark, payments(RegularAnswer.Line), names(RegularAnswer.Line)
        var id: String { switch self { case .mark: "mark"; case .payments(let line): "payments \(line.id)"; case .names(let line): "names \(line.id)" } }
    }

    @Environment(Ledger.self) private var ledger
    @Environment(\.isWide) private var isWide
    @State private var page: RegularAnswer?
    /// A payment of the one whose details are open.
    @State private var selected: String?
    @State private var details: RegularDetail?
    @State private var dialog: Dialog?
    @State private var width: CGFloat = 900

    private struct Reading: Equatable { let id: String?; let version: Int }
    private var isOpen: Bool { selected != nil && details != nil }

    var body: some View {
        ScrollView {
            if let page, !isEmpty(page) {
                VStack(alignment: .leading, spacing: 24) {
                    if isWide, !isOpen {
                        HStack(alignment: .top, spacing: 18) {
                            VStack(spacing: 24) { figures(page); groups(page) }
                            VStack(spacing: 24) { aside(page) }.frame(width: 316)
                        }
                    } else {
                        figures(page)
                        // What waits for an answer comes first where there is one column.
                        if !isWide { news(page) }
                        groups(page)
                        if !isWide { others(page) }
                    }
                }
                #if os(macOS)
                .padding(.horizontal, 20)
                #endif
                .padding(.vertical, 14)
            }
        }
        .onGeometryChange(for: CGFloat.self) { $0.size.width } action: { width = $0 }
        .fillsPage()
        .overlay { if let page, isEmpty(page) { nothing(page) } }
        .background(Color.page, ignoresSafeAreaEdges: .all)
        .navigationTitle("Regular payments")
        .navigationSubtitle("What repeats at a regular interval, found in your statements")
        .toolbar {
            ToolbarItem(placement: .primaryAction) { UndoButton(ledger: ledger) }
            ToolbarItem(placement: .primaryAction) { Button("Mark a regular payment", systemImage: "plus") { dialog = .mark } }
        }
        .sheet(item: Binding { isWide || !isOpen ? dialog : nil } set: { dialog = $0 }) { sheet($0) }
        .sidePanel(isPresented: Binding { isWide && isOpen } set: { if !$0, isWide { selected = nil } }) { form }
        .background(Color.page, ignoresSafeAreaEdges: .all)
        .sheet(isPresented: Binding { !isWide && isOpen } set: { if !$0, !isWide { selected = nil } }) {
            form.presentationDetents([.medium, .large]).sheet(item: Binding { isWide ? nil : dialog } set: { dialog = $0 }) { sheet($0) }
        }
        .task(id: ledger.version) { page = await ledger.read(Question("regular"), as: RegularAnswer.self) ?? page; take() }
        .task(id: Reading(id: selected, version: ledger.version)) {
            guard let selected else { details = nil; return }
            let read = await ledger.read(Question("regularDetails", id: selected), as: RegularDetail.self)
            guard !Task.isCancelled else { return }
            details = read
            if read == nil { self.selected = nil }
        }
        .onChange(of: ledger.opening) { take() }
        #if TRIAL
        .task {
            while page == nil { try? await Task.sleep(for: .milliseconds(100)) }
            if let name = SelfCheck.word(after: "--regular") { selected = page?.groups.flatMap(\.payments).first { $0.name == name }?.id }
            if SelfCheck.has("--mark") { dialog = .mark }
        }
        #endif
    }

    private func take() {
        guard case .regular(let id) = ledger.opening else { return }
        ledger.opening = nil
        selected = id
    }

    private func isEmpty(_ page: RegularAnswer) -> Bool { page.groups.isEmpty && page.ended.isEmpty && page.turnedDown.isEmpty && page.maybeYearly.isEmpty }

    private func nothing(_ page: RegularAnswer) -> some View {
        ContentUnavailableView {
            Label("Nothing found yet", systemImage: Place.regular.symbol)
        } description: {
            Text(page.isTooEarly ? "It takes about three months of statements to see what repeats. You can also mark a payment yourself." : "Nothing in your statements comes at a regular interval. You can also mark a payment yourself.")
        } actions: {
            if !ledger.state.months.isEmpty { Button("Mark a payment…") { dialog = .mark } }
            Button("Import statements") { ledger.goTo = .importing }
        }
    }

    // MARK: The list

    private func figures(_ page: RegularAnswer) -> some View {
        FigureStrip(figures: [
            Figure(name: "A month", value: Words.amount(page.perMonth, page.currency), note: Words.count(page.count - page.others, "regular payment", "regular payments")),
            Figure(name: "A year", value: Words.amount(page.perYear, page.currency), note: "At today’s prices"),
            Figure(name: "To \(Words.shortDay(page.until))", value: Words.amount(page.expectedTotal, page.currency), note: "\(Words.count(page.expected, "payment", "payments")) expected"),
        ], isNarrow: width < 500)
    }

    private func groups(_ page: RegularAnswer) -> some View {
        VStack(spacing: 24) {
            ForEach(page.groups) { group in
                VStack(spacing: 12) {
                    HStack {
                        CardTitle(Words.every(group.every))
                        Text(Words.amount(group.total, page.currency)).monospacedDigit().foregroundStyle(.secondary).padding(.trailing, 4)
                    }
                    LinedCard(items: group.payments) { line($0) }
                }
            }
            if page.others > 0 { Text("Payments in other currencies aren’t in the sums.").font(.footnote).foregroundStyle(.secondary).frame(maxWidth: .infinity, alignment: .leading).padding(.horizontal, 16) }
        }
        .frame(maxWidth: .infinity)
    }

    private func line(_ line: RegularAnswer.Line) -> some View {
        Button { selected = line.id } label: {
            HStack(spacing: 14) {
                CategoryIcon(name: line.icon).foregroundStyle(.secondary).frame(width: 26).accessibilityHidden(true)
                VStack(alignment: .leading, spacing: 2) {
                    HStack(spacing: 8) { Text(line.name).lineLimit(1); if line.isNew { Badge("New") } }
                    Text(Words.due(line)).font(.subheadline).foregroundStyle(line.when == "late" ? Color.decideText : .secondary)
                }
                Spacer(minLength: 8)
                if width > 480, let tag = line.tag, let name = line.tagName { TagMark(id: tag, name: name).padding(.trailing, 12) }
                VStack(alignment: .trailing, spacing: 2) {
                    Text((line.varies ? "about " : "") + Words.amount(line.amount, line.currency))
                    Text("\(Words.amount(line.perYear, line.currency)) a year").font(.subheadline).foregroundStyle(.secondary)
                }
                .monospacedDigit().fixedSize()
            }
            .padding(.horizontal, 16).padding(.vertical, 9)
        }
        .buttonStyle(LineStyle()).background(line.id == details?.line.id && isOpen ? Color.accent.opacity(0.18) : .clear).accessibilityElement(children: .combine)
    }

    // MARK: Beside it

    @ViewBuilder private func aside(_ page: RegularAnswer) -> some View { news(page); others(page) }

    @ViewBuilder private func news(_ page: RegularAnswer) -> some View {
        if !page.news.isEmpty {
            VStack(spacing: 14) {
                CardTitle("What changed")
                Card {
                    ForEach(Array(page.news.enumerated()), id: \.element.key) { index, news in
                        if index > 0, page.news[index - 1].kind != "notSeen" { Divider().padding(.leading, 56).padding(.trailing, 16) }
                        said(news)
                    }
                }
            }
        }
    }

    @ViewBuilder private func said(_ news: RegularAnswer.News) -> some View {
        let day = Words.shortDate(news.date), amount = Words.amount(news.amount, news.currency)
        switch news.kind {
        case "notSeen":
            AskRow(text: news.name, detail: "Not seen. Usually around \(Words.shortDay(news.date)), \(amount).") {
                Button("It ended") { say(news.id, "ended") }
                Button("Still active") { say(news.id, "active") }
            }
        case "join":
            VStack(alignment: .leading, spacing: 10) {
                CardLine(icon: symbol("arrow.triangle.merge"), title: "\(news.before ?? "") and \(news.name)", detail: "The same payment under another name? \(news.name) began on \(day), when the other stopped.") {}
                HStack { Button("Join") { answer(news, isOne: true) }; Button("Keep apart") { answer(news, isOne: false) } }
                    .buttonStyle(PillStyle()).padding(.leading, 56).padding(.bottom, 12)
            }
        default:
            Button { selected = news.id } label: {
                CardLine(icon: symbol(news.kind == "new" ? Place.regular.symbol : news.kind == "ended" ? "stop.circle" : Words.number(news.amount) < Words.number(news.before ?? "") ? "arrow.down" : "arrow.up"), title: news.name, detail: detail(news, day, amount)) {
                    if news.kind == "new" { Text(amount).monospacedDigit() }
                }
            }
            .buttonStyle(LineStyle()).accessibilityElement(children: .combine)
        }
    }

    private func detail(_ news: RegularAnswer.News, _ day: String, _ amount: String) -> String {
        switch news.kind {
        case "new": "New, first on \(Words.shortDay(news.date))"
        case "ended": "Ended. The last ones didn’t come."
        case "maybe": "\(amount) on \(day), usually \(Words.amount(news.before ?? "", news.currency))"
        default: "\(Words.amount(news.before ?? "", news.currency)) to \(amount) since \(day), \(Words.size(news.perYear ?? "", news.currency)) \(news.perYear?.hasPrefix("-") == true ? "less" : "more") a year"
        }
    }

    private func symbol(_ name: String) -> AnyView { AnyView(Image(systemName: name)) }

    @ViewBuilder private func others(_ page: RegularAnswer) -> some View {
        if !page.maybeYearly.isEmpty {
            VStack(spacing: 14) {
                CardTitle("Maybe yearly")
                LinedCard(items: page.maybeYearly) { once in
                    VStack(alignment: .leading, spacing: 2) {
                        CardLine(icon: AnyView(CategoryIcon(name: once.icon)), title: once.name, detail: "Paid once, on \(Words.shortDate(once.date)), \(Words.amount(once.amount, once.currency))") {}
                        HStack {
                            Button("It’s yearly") { mark(once.id, "Yearly") }
                            Button("It isn’t") { say(once.id, "no") }
                        }
                        .buttonStyle(PillStyle()).padding(.leading, 56).padding(.bottom, 12)
                    }
                }
            }
        }
        list("Ended", page.ended) { "Last on \(Words.dayAndYear($0.date))" }
        list("Not regular", page.turnedDown) { _ in "You said it isn’t one" }
    }

    @ViewBuilder private func list(_ title: String, _ lines: [RegularAnswer.Line], detail: @escaping (RegularAnswer.Line) -> String) -> some View {
        if !lines.isEmpty {
            VStack(spacing: 14) {
                CardTitle(title)
                LinedCard(items: lines) { line in
                    Button { selected = line.id } label: {
                        CardLine(icon: AnyView(CategoryIcon(name: line.icon)), title: line.name, detail: detail(line)) { Text(Words.amount(line.amount, line.currency)).monospacedDigit().foregroundStyle(.secondary); Chevron() }
                    }
                    .buttonStyle(LineStyle()).accessibilityElement(children: .combine)
                }
            }
        }
    }

    // MARK: Details

    @ViewBuilder private var form: some View {
        if let details {
            let line = details.line
            Form {
                Section {
                    VStack(alignment: .leading, spacing: 4) {
                        HStack(alignment: .firstTextBaseline) {
                            Text(line.name).font(.title3.bold())
                            Spacer()
                            Button("Close", systemImage: "xmark") { selected = nil }.labelStyle(.iconOnly).buttonStyle(.borderless).foregroundStyle(Color.secondary).keyboardShortcut(.cancelAction)
                        }
                        Text(Words.every(line.every) + (line.every == "Weekly" ? "" : line.every == "Yearly" ? ", around \(Words.shortDay(line.date))" : ", around the \(Words.ordinal(details.day))")).foregroundStyle(.secondary)
                    }
                    .listRowBackground(Color.clear).listRowInsets(EdgeInsets(top: 0, leading: 16, bottom: 0, trailing: 16))
                }
                Group {
                Section {
                    LabeledContent("Amount") { Text((line.varies ? "about " : "") + Words.amount(line.amount, line.currency)).monospacedDigit() }
                    LabeledContent("A year") { Text(Words.amount(line.perYear, line.currency)).monospacedDigit() }
                    if details.isTurnedDown || details.isEnded { LabeledContent("Last") { Text(Words.dayAndYear(details.paid.last?.date ?? line.date)) } } else { LabeledContent(line.when == "late" ? "Was due" : line.when == "expected" ? "Expected" : "Next") { Text(Words.shortDay(line.date)) } }
                    Picker("How often", selection: Binding { line.every } set: { mark(line.id, $0) }) { ForEach(Words.intervals, id: \.self) { Text(Words.every($0)).tag($0) } }.disabled(details.isTurnedDown)
                }
                Section {
                    bars(details)
                } header: { Text("Every payment") } footer: { Text("\(Words.count(details.paid.count, "payment", "payments")) since \(Words.dayAndYear(details.since)), \(Words.amount(details.total, line.currency)) in all.") }
                if details.prices.count > 1 {
                    Section("Price") {
                        ForEach(Array(details.prices.enumerated()), id: \.offset) { _, price in
                            LabeledContent {
                                Text(Words.count(price.payments, "payment", "payments"))
                            } label: {
                                Text(Words.amount(price.amount, line.currency)).monospacedDigit()
                                Text("Since \(Words.dayAndYear(price.since))")
                            }
                        }
                    }
                }
                Section {
                    Button("Show its payments") { dialog = .payments(line) }
                    if details.isTurnedDown {
                        Button("It is a regular payment") { mark(line.id, line.every) }
                    } else {
                        Button("Other names of this one…") { dialog = .names(line) }
                        if details.isEnded { Button("Still active") { say(line.id, "active") } } else { Button("It ended") { say(line.id, "ended") } }
                        Button("Not a regular payment") { say(line.id, "no") }
                    }
                } footer: { if details.otherNames > 0 { Text(details.otherNames == 1 ? "Another name counts as this one." : "\(details.otherNames) other names count as this one.") } }
                }
                .listRowBackground(Color.card)
            }
            .formStyle(.grouped).besideList().id(line.id)
        }
    }

    private func bars(_ details: RegularDetail) -> some View {
        // The last two years or so: more bars than that can't be told apart.
        let paid = Array(details.paid.suffix(26))
        return VStack(spacing: 6) {
            HStack(alignment: .bottom, spacing: paid.count > 14 ? 2 : 6) {
                ForEach(Array(paid.enumerated()), id: \.offset) { _, bar in
                    UnevenRoundedRectangle(topLeadingRadius: 3, topTrailingRadius: 3).fill(bar.isOld ? Color.own : .shared).frame(maxWidth: 20).frame(height: max(2, 96 * bar.part)).frame(maxWidth: .infinity)
                        .accessibilityElement().accessibilityLabel(Words.longDay(bar.date)).accessibilityValue(Words.amount(bar.amount, details.line.currency))
                }
            }
            .overlay(alignment: .bottom) { Divider() }
            if paid.count <= 14 {
                HStack(spacing: 6) { ForEach(Array(paid.enumerated()), id: \.offset) { _, bar in Text(Words.monthName(String(bar.date.prefix(7))).prefix(1)).font(.caption).foregroundStyle(.secondary).frame(maxWidth: .infinity) } }.accessibilityHidden(true)
            } else {
                HStack { Text(Words.month(String(paid[0].date.prefix(7)), short: true)); Spacer(); Text(Words.month(String(paid[paid.count - 1].date.prefix(7)), short: true)) }.font(.caption).foregroundStyle(.secondary).accessibilityHidden(true)
            }
        }
        .padding(.top, 8)
    }

    @ViewBuilder private func sheet(_ dialog: Dialog) -> some View {
        Group {
            switch dialog {
            case .mark: MarkSheet(start: nil) { selected = $0 }
            case .payments(let line): PaymentListSheet(what: "regular \(line.id)", title: line.name)
            case .names(let line): NamesSheet(id: line.id, name: line.name)
            }
        }
        .presentationSizing(.form)
    }

    // MARK: What the user says

    private func say(_ id: String, _ what: String) {
        var question = Question("sayRegular", id: id)
        question.name = what
        Task { await ledger.change(question) }
    }

    private func mark(_ id: String, _ every: String) {
        var question = Question("markRegular", id: id)
        question.every = every
        Task { await ledger.change(question) }
    }

    private func answer(_ news: RegularAnswer.News, isOne: Bool) {
        var question = Question("answerJoin", id: news.id, yes: isOne)
        question.other = news.other
        Task { await ledger.change(question) }
    }
}

/// An answer in a plain card.
struct PillStyle: ButtonStyle {
    func makeBody(configuration: Configuration) -> some View {
        configuration.label.font(.subheadline.weight(.medium)).foregroundStyle(Color.accent).padding(.horizontal, 14).frame(minHeight: 34)
            .background(Color.gray.opacity(0.2), in: .capsule).opacity(configuration.isPressed ? 0.6 : 1).contentShape(.capsule).hoverEffect()
    }
}

/// Says of a payment that it repeats. The amount comes from its payments.
struct MarkSheet: View {
    @Environment(Ledger.self) private var ledger
    /// A payment, or nil to choose a merchant first.
    let start: String?
    var done: (String) -> Void = { _ in }
    @State private var guess: RegularGuess?
    @State private var every = "Monthly"
    @State private var isChoosing = false
    @State private var text = ""
    @State private var choices: [RegularGuess] = []

    var body: some View {
        SheetFrame(title: "Regular payment", action: "Add", isReady: guess != nil && !isChoosing, run: save) {
            if let guess, !isChoosing {
                Section {
                    HStack {
                        VStack(alignment: .leading, spacing: 2) { Text(guess.name); Text("\(Words.count(guess.payments, "payment", "payments")) since \(Words.dayAndYear(guess.since))").font(.subheadline).foregroundStyle(.secondary) }
                        Spacer()
                        Button("Change") { isChoosing = true }.buttonStyle(.borderless)
                    }
                }
                Section {
                    ForEach(Words.intervals, id: \.self) { interval in
                        Button { every = interval } label: {
                            HStack { Text(Words.every(interval)); Spacer(); if interval == every { Image(systemName: "checkmark").fontWeight(.semibold).foregroundStyle(Color.accent) } }.contentShape(.rect)
                        }
                        .buttonStyle(.plain).accessibilityAddTraits(interval == every ? .isSelected : [])
                    }
                } header: { Text("How often") } footer: { Text("The amount comes from its payments: the latest one, or a typical one when it varies.") }
            } else {
                Section { TextField("Search", text: $text, prompt: Text("Find a merchant")).labelsHidden() }
                Section("Merchants") {
                    ForEach(choices) { choice in
                        Button { take(choice) } label: {
                            HStack {
                                VStack(alignment: .leading, spacing: 2) { Text(choice.name); Text("\(Words.count(choice.payments, "payment", "payments")) since \(Words.dayAndYear(choice.since))").font(.subheadline).foregroundStyle(.secondary) }
                                Spacer()
                                Text(Words.amount(choice.amount, choice.currency)).monospacedDigit().foregroundStyle(.secondary)
                            }
                            .contentShape(.rect)
                        }
                        .buttonStyle(.plain)
                    }
                    if choices.isEmpty { Text("Nothing found").foregroundStyle(.secondary) }
                }
            }
        }
        .task { if let start, let read = await ledger.read(Question("regularGuess", id: start), as: RegularGuess.self) { take(read) } }
        .task(id: text) {
            struct Answer: Decodable { let choices: [RegularGuess] }
            var question = Question("regularChoices")
            question.name = text
            if let read = await ledger.read(question, as: Answer.self), !Task.isCancelled { choices = read.choices }
            #if TRIAL
            if SelfCheck.has("--mark"), guess == nil, let parking = choices.first(where: { $0.name == "CITY PARKING" }) { take(parking) }
            #endif
        }
    }

    private func take(_ choice: RegularGuess) { (guess, every, isChoosing) = (choice, choice.every, false) }

    private func save() async -> Bool {
        guard let guess else { return false }
        var question = Question("markRegular", id: guess.id)
        (question.every, question.varies) = (every, guess.varies)
        guard await ledger.change(question) else { return false }
        done(guess.id)
        return true
    }
}

/// The other names that one service has in the statements.
private struct NamesSheet: View {
    @Environment(Ledger.self) private var ledger
    let id, name: String
    @State private var text = ""
    @State private var found: [RegularNames.Name] = []
    @State private var ticks: Set<String> = []
    @State private var before: Set<String>?

    var body: some View {
        SheetFrame(title: "Other names of \(name)", action: ticks.isEmpty && before?.isEmpty == false ? "Keep apart" : "Join", isReady: before != nil && ticks != before, run: save) {
            Section { TextField("Search", text: $text, prompt: Text("Find another name")).labelsHidden() }
            Section {
                ForEach(found) { other in
                    let isTicked = ticks.contains(other.key)
                    Button { if isTicked { ticks.remove(other.key) } else { ticks.insert(other.key) } } label: {
                        HStack(spacing: 12) {
                            Image(systemName: isTicked ? "checkmark.circle.fill" : "circle").font(.title2).foregroundStyle(isTicked ? Color.accent : .secondary)
                            VStack(alignment: .leading, spacing: 2) {
                                Text(other.name)
                                Text(Words.span(other.first, other.last, other.payments)).font(.subheadline).foregroundStyle(.secondary)
                            }
                            Spacer()
                        }
                        .contentShape(.rect)
                    }
                    .buttonStyle(.plain).accessibilityAddTraits(isTicked ? .isSelected : [])
                }
                if found.isEmpty { Text(text.isEmpty ? "No other name looks like it. Search for one." : "Nothing found").foregroundStyle(.secondary) }
            } footer: { Text("Ticked names count as one regular payment. Each payment keeps its own text in Transactions.") }
        }
        .task(id: text) {
            var question = Question("regularNames", id: id)
            question.name = text
            guard let read = await ledger.read(question, as: RegularNames.self), !Task.isCancelled else { return }
            found = read.names
            if before == nil {
                before = Set(read.names.filter(\.isJoined).map(\.key))
                ticks = before!.union(read.names.filter(\.isLikely).map(\.key))
            }
        }
    }

    private func save() async -> Bool { await ledger.change(Question("joinRegular", id: id, ids: ticks.sorted())) }
}

extension Words {
    static let intervals = ["Weekly", "Monthly", "Quarterly", "Yearly"]

    static func every(_ interval: String) -> String {
        switch interval { case "Weekly": "Every week"; case "Monthly": "Every month"; case "Quarterly": "Every 3 months"; default: "Every year" }
    }

    static func due(_ line: RegularAnswer.Line) -> String {
        switch line.when {
        case "late": "Was due \(shortDay(line.date))"
        case "expected": "Expected \(shortDay(line.date))"
        case "ended": "Ended"
        default: "Next \(line.every == "Yearly" ? dayAndYear(line.date) : shortDay(line.date))"
        }
    }

    static func ordinal(_ day: Int) -> String {
        let ending = (11...13).contains(day) ? "th" : [1: "st", 2: "nd", 3: "rd"][day % 10] ?? "th"
        return "\(day)\(ending)"
    }
}
