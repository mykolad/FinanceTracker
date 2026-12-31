import SwiftUI

/// Payments that belong together. The C# code (EventsPage.cs) adds them up.
struct EventsPage: View {
    @Environment(Ledger.self) private var ledger
    @State private var page: EventsAnswer?
    @State private var shown: String?
    @State private var isAdding = false

    var body: some View {
        ScrollView {
            if let page, !page.events.isEmpty {
                VStack(alignment: .leading, spacing: 14) {
                    LinedCard(items: page.events) { event in
                        Button { shown = event.id } label: { row(event, page) }.buttonStyle(LineStyle())
                    }
                    if page.hasTags { Legend { ColorKey(color: .shared, text: "Shared"); ColorKey(color: .own, text: "Private") }.padding(.horizontal, 16) }
                    Text("Each payment still counts in its own month and category. An event only groups them.").font(.footnote).foregroundStyle(.secondary).padding(.horizontal, 16)
                }
                .padding(.horizontal, 20).padding(.vertical, 14)
            }
        }
        .fillsPage()
        .overlay {
            if page?.events.isEmpty == true {
                ContentUnavailableView {
                    Label("No events yet", systemImage: Place.events.symbol)
                } description: {
                    Text("A trip or a party, for example. An event adds up what it cost, even over months.")
                } actions: { Button("New event") { isAdding = true } }
            }
        }
        .background(Color.page, ignoresSafeAreaEdges: .all)
        .navigationTitle("Events")
        .navigationSubtitle("Payments that belong together, such as a trip, even months apart")
        .toolbar {
            ToolbarItem(placement: .primaryAction) { UndoButton(ledger: ledger) }
            ToolbarItem(placement: .primaryAction) { Button("New event", systemImage: "plus") { isAdding = true } }
        }
        .navigationDestination(item: $shown) { id in EventPage(id: id, name: page?.events.first { $0.id == id }?.name) { shown = $0 }.id(id) }
        .sheet(isPresented: $isAdding) { EventSheet { shown = $0 }.presentationSizing(.form) }
        .task(id: ledger.version) { page = await ledger.read(Question("events"), as: EventsAnswer.self) ?? page; take() }
        .onChange(of: ledger.opening) { take() }
        .onChange(of: ledger.requested, initial: true) { if ledger.take([.newEvent]) != nil { (shown, isAdding) = (nil, true) } }
        #if TRIAL
        .task {
            while page == nil { try? await Task.sleep(for: .milliseconds(100)) }
            if let name = SelfCheck.word(after: "--event") { shown = page?.events.first { $0.name == name }?.id }
            isAdding = SelfCheck.has("--new")
        }
        #endif
    }

    private func take() {
        guard case .event(let id) = ledger.opening else { return }
        ledger.opening = nil
        shown = id
    }

    private func row(_ event: EventsAnswer.Line, _ page: EventsAnswer) -> some View {
        CardLine(icon: AnyView(Image(systemName: Place.events.symbol).foregroundStyle(Color.accent)), title: event.name, detail: Words.span(event.first, event.last, event.count)) {
            if event.count > 0 {
                Bar(part: event.part, shared: event.sharedPart).frame(minWidth: 40, maxWidth: 260).frame(height: 8)
                Text(Words.amount(event.total, page.currency)).monospacedDigit().fixedSize().frame(minWidth: 88, alignment: .trailing)
            }
            Chevron()
        }
        .accessibilityElement(children: .combine)
    }
}

/// One event: when, on what, and each of its payments.
struct EventPage: View {
    private enum Dialog: String, Identifiable { case add, rename, export; var id: String { rawValue } }

    @Environment(Ledger.self) private var ledger
    @Environment(\.isWide) private var isWide
    @Environment(\.dismiss) private var dismiss
    @State private var event: EventDetail?
    @State private var dialog: Dialog?
    @State private var width: CGFloat = 900
    let id: String
    /// As the list has it. A title that comes later isn't a large one.
    let name: String?
    let show: (String) -> Void

    var body: some View {
        ScrollView {
            if let event {
                VStack(alignment: .leading, spacing: 24) {
                    if event.count > 0 { FigureStrip(figures: figures(event), isNarrow: width < 620) }
                    if isWide {
                        HStack(alignment: .top, spacing: 18) { payments(event); VStack(spacing: 24) { aside(event) }.frame(width: 316) }
                    } else {
                        payments(event)
                        aside(event)
                    }
                }
                .padding(.horizontal, 20).padding(.vertical, 14)
            }
        }
        .onGeometryChange(for: CGFloat.self) { $0.size.width } action: { width = $0 }
        .fillsPage()
        .overlay {
            if let event, event.count == 0 {
                ContentUnavailableView { Label("No payments yet", systemImage: Place.events.symbol) } actions: { Button("Add payments") { dialog = .add } }
            }
        }
        .background(Color.page, ignoresSafeAreaEdges: .all)
        .navigationTitle(event?.name ?? name ?? " ").largeTitle()
        .navigationSubtitle(event.map { Words.span($0.first?.date, $0.last?.date, $0.count, isLong: true) } ?? " ")
        .toolbar {
            ToolbarItem(placement: .primaryAction) { UndoButton(ledger: ledger) }
            ToolbarItem(placement: .primaryAction) { Button("Add payments", systemImage: "plus") { dialog = .add } }
            ToolbarItem(placement: .primaryAction) { Menu("More", systemImage: "ellipsis") { more } }
        }
        .sheet(item: $dialog) { dialog in
            switch dialog {
            case .add: EventSheet(event: id, known: event?.name ?? "").presentationSizing(.form)
            case .rename: RenameEventSheet(id: id, name: event?.name ?? "").presentationSizing(.form)
            case .export: ExportSheet(event: id, name: event?.name ?? "")
            }
        }
        .task(id: ledger.version) {
            // It can go by Undo, or on another device.
            if let read = await ledger.read(Question("event", id: id), as: EventDetail.self) { event = read } else if !Task.isCancelled { dismiss() }
        }
        #if TRIAL
        .task { if SelfCheck.has("--add") { dialog = .add } }
        #endif
    }

    @ViewBuilder private var more: some View {
        Button("Rename…", systemImage: "pencil") { dialog = .rename }
        Button("Export to Excel…", systemImage: "square.and.arrow.up") { dialog = .export }.disabled(event?.count == 0)
        if let others = event?.mergeInto, !others.isEmpty {
            Section("Merge into") {
                ForEach(others) { other in
                    Button(other.name) {
                        var question = Question("mergeEvent", id: id)
                        question.event = other.id
                        Task { if await ledger.change(question) { show(other.id) } }
                    }
                }
            }
        }
        Button("Delete event", systemImage: "trash", role: .destructive) { Task { if await ledger.change(Question("deleteEvent", id: id)) { dismiss() } } }
    }

    private func figures(_ event: EventDetail) -> [Figure] {
        var all = [Figure(name: "In all", value: Words.amount(event.total, event.currency), note: event.mine.map { "Your share alone is \(Words.amount($0, event.currency))" } ?? "")]
        if let first = event.first { all.append(Figure(name: "First payment", value: Words.shortDate(first.date), note: about(first))) }
        if let busiest = event.busiest { all.append(Figure(name: "Busiest month", value: Words.monthOnly(busiest.month), note: "\(Words.count(busiest.count, "payment", "payments")), \(Words.amount(busiest.total, event.currency))")) }
        if let last = event.last { all.append(Figure(name: "Last payment", value: Words.shortDate(last.date), note: about(last))) }
        return all
    }

    private func about(_ payment: SearchAnswer.Payment) -> String { "\(payment.title), \(payment.amount.hasPrefix("-") ? "" : "refund ")\(Words.size(payment.amount, payment.currency))" }

    private func payments(_ event: EventDetail) -> some View {
        let years = Set(event.months.map { $0.month.prefix(4) }).count
        return VStack(spacing: 24) {
            ForEach(event.months.filter { $0.count > 0 }) { month in
                VStack(spacing: 12) {
                    HStack {
                        CardTitle(years > 1 ? Words.month(month.month) : Words.monthOnly(month.month))
                        Text(Words.spent(month.total, event.currency)).monospacedDigit().foregroundStyle(.secondary).padding(.trailing, 4)
                    }
                    LinedCard(items: month.payments) { row($0) }
                }
            }
        }
        .frame(maxWidth: .infinity)
    }

    private func row(_ payment: SearchAnswer.Payment) -> some View {
        CardLine(icon: AnyView(CategoryIcon(name: payment.icon)), title: payment.title, detail: "\(Words.shortDate(payment.date)), \(payment.category.components(separatedBy: " › ").last ?? "")") {
            if width > 480, let tag = payment.tag, let name = payment.tagName { TagMark(id: tag, name: name) }
            Text(Words.amount(payment.amount, payment.currency, signed: true)).monospacedDigit().fixedSize().foregroundStyle(payment.amount.hasPrefix("-") ? Color.primary : .moneyIn).frame(minWidth: 88, alignment: .trailing)
            Menu("Actions for \(payment.title)", systemImage: "ellipsis") { actions(payment) }.labelStyle(.iconOnly).menuIndicator(.hidden).buttonStyle(.plain).frame(width: 32, height: 36).contentShape(.rect)
        }
        .contextMenu { actions(payment) }
    }

    @ViewBuilder private func actions(_ payment: SearchAnswer.Payment) -> some View {
        Button("Open in Transactions", systemImage: Place.transactions.symbol) { Task { await ledger.open(payment: payment.id) } }
        Button("Take out of this event", systemImage: "minus.circle") {
            var question = Question("takeOut", ids: [payment.id])
            question.event = id
            Task { await ledger.change(question) }
        }
    }

    @ViewBuilder private func aside(_ event: EventDetail) -> some View {
        if event.count > 0 {
            if !event.categories.isEmpty {
                VStack(spacing: 14) {
                    CardTitle("By category")
                    LinedCard(items: event.categories) { line in
                        CardLine(icon: AnyView(CategoryIcon(name: line.icon)), title: line.name) { Text(Words.spent(line.total, event.currency)).monospacedDigit() }.accessibilityElement(children: .combine)
                    }
                }
            }
            if event.uncategorized > 0 { Text("\(Words.count(event.uncategorized, "payment has", "payments have")) no category yet.").font(.footnote).foregroundStyle(.secondary).frame(maxWidth: .infinity, alignment: .leading).padding(.horizontal, 16) }
            if event.months.count > 1 {
                VStack(spacing: 14) {
                    CardTitle("Month by month")
                    Card {
                        TimeBars(bars: event.months.map { TimeBar(id: $0.month, name: Words.monthName($0.month), spoken: Words.month($0.month), total: Words.number($0.total), shared: Words.number($0.total)) }, currency: event.currency, tall: 96).padding(16)
                    }
                }
            }
            if event.hasTags {
                VStack(spacing: 14) {
                    CardTitle("Shared and private")
                    Card {
                        VStack(alignment: .leading, spacing: 12) {
                            let total = max(Words.number(event.total), 0.01)
                            Bar(part: 1, shared: min(1, max(0, Words.number(event.shared) / total))).frame(height: 8)
                            Legend {
                                ColorKey(color: .shared, text: "Shared \(Words.amount(event.shared, event.currency))")
                                ColorKey(color: .own, text: "Private \(Words.amount(event.private, event.currency))")
                                if Words.number(event.untagged) != 0 { ColorKey(color: .own, text: "Neither yet \(Words.amount(event.untagged, event.currency))") }
                            }
                        }
                        .padding(16)
                    }
                }
            }
            if event.others > 0 { Text("\(Words.count(event.others, "payment", "payments")) in other currencies \(event.others == 1 ? "isn’t" : "aren’t") in the sums.").font(.footnote).foregroundStyle(.secondary).frame(maxWidth: .infinity, alignment: .leading).padding(.horizontal, 16) }
        }
    }
}

/// Makes a new event of payments, or adds payments to one.
struct EventSheet: View {
    @Environment(Ledger.self) private var ledger
    /// Nil for a new one.
    var event: String?
    var known = ""
    /// Ticked at the start, and on top of the list.
    var first: [String] = []
    var done: (String) -> Void = { _ in }

    @State private var name = ""
    @State private var search = EventSearch()
    @State private var ticks: Set<String> = []
    @State private var found: EventFound?
    @State private var isBegun = false
    @FocusState private var isNaming: Bool

    private struct Asked: Equatable { let search: EventSearch; let name: String }

    private var asked: EventSearch {
        var asked = search
        (asked.event, asked.first, asked.chosen) = (event, first, ticks.sorted())
        return asked
    }

    private var isReady: Bool { event == nil ? !name.trimmingCharacters(in: .whitespaces).isEmpty && found?.nameProblem == nil : !ticks.isEmpty }

    var body: some View {
        SheetFrame(title: event == nil ? "New event" : "Add to \(known)", action: event == nil ? "Create" : "Add", isReady: isReady, run: save) {
            if event == nil {
                Section {
                    LabeledContent("Name") { TextField("Name", text: $name, prompt: Text("Weekend in Tartu")).labelsHidden().multilineTextAlignment(.trailing).focused($isNaming) }
                } footer: { if !name.isEmpty, let problem = found?.nameProblem { Text(problem).foregroundStyle(Color.decideText) } }
            }
            Section {
                HStack {
                    Image(systemName: "magnifyingglass").foregroundStyle(.secondary).accessibilityHidden(true)
                    TextField("Search", text: $search.text, prompt: Text("Find a merchant in any month")).labelsHidden()
                    if !search.text.isEmpty { Button("Clear", systemImage: "xmark.circle.fill") { search.text = "" }.labelStyle(.iconOnly).buttonStyle(.borderless).foregroundStyle(Color.secondary) }
                }
            }
            if search.text.isEmpty, let found {
                Section {
                    DatePicker("From", selection: Binding { Words.day(stored: search.from ?? found.from) } set: { search.from = Words.stored($0) }, displayedComponents: .date)
                    DatePicker("To", selection: Binding { Words.day(stored: search.to ?? found.to) } set: { search.to = Words.stored($0) }, displayedComponents: .date)
                } footer: { Text("These dates only fill the list below. Tick what belongs to the event.") }
            }
            if let found {
                Section {
                    ForEach(found.payments) { row($0) }
                } header: {
                    Text(found.count == 0 ? search.text.isEmpty ? "No payments in these days" : "Nothing found" : Words.count(found.count, "payment", "payments") + (search.text.isEmpty ? " in these days" : ""))
                } footer: { if found.payments.count < found.count { Text("The first \(found.payments.count) are shown. Search or choose fewer days to see the others.") } }
            }
        }
        .safeAreaInset(edge: .bottom, spacing: 0) {
            Text(counted).font(.subheadline.weight(.semibold)).monospacedDigit().contentTransition(.numericText())
                .frame(maxWidth: .infinity, alignment: .leading).padding(.horizontal, 28).padding(.vertical, 14).background(.bar)
                .accessibilityAddTraits(.updatesFrequently)
        }
        .task(id: Asked(search: asked, name: name)) {
            if !isBegun { (isBegun, ticks) = (true, Set(first)); if first.isEmpty, event == nil { isNaming = true } }
            var question = Question("findForEvent")
            (question.search, question.name) = (asked, event == nil ? name : nil)
            if let answer = await ledger.read(question, as: EventFound.self), !Task.isCancelled { found = answer }
        }
        #if TRIAL
        .task {
            guard SelfCheck.has("--new") else { return }
            (name, search.from, search.to) = ("Weekend in Tartu", "2026-12-10", "2026-12-18")
            while found?.from != "2026-12-10" { try? await Task.sleep(for: .milliseconds(100)) }
            ticks = Set((found?.payments ?? []).filter { !$0.isRegular && $0.payment.category.hasPrefix("Transport") }.map(\.id))
        }
        #endif
    }

    private var counted: String {
        guard let found, found.chosen > 0, let first = found.firstDay, let last = found.lastDay else { return "Nothing ticked yet" }
        return "\(Words.count(found.chosen, "payment", "payments")), \(Words.spent(found.total, found.currency)), \(Words.range(first, last))"
    }

    private func row(_ candidate: EventFound.Candidate) -> some View {
        let (payment, isTicked) = (candidate.payment, ticks.contains(candidate.id))
        return Button { if isTicked { ticks.remove(candidate.id) } else { ticks.insert(candidate.id) } } label: {
            HStack(spacing: 12) {
                Image(systemName: isTicked ? "checkmark.circle.fill" : "circle").font(.title2).foregroundStyle(isTicked ? Color.accent : .secondary)
                VStack(alignment: .leading, spacing: 2) {
                    HStack(spacing: 8) { Text(payment.title).lineLimit(1); if candidate.isRegular { Badge("Regular") } }
                    Text([Words.dayAndYear(payment.date), payment.category, candidate.now.map { "now in \($0)" }].compactMap { $0 }.joined(separator: ", ")).font(.subheadline).foregroundStyle(.secondary).lineLimit(1)
                }
                Spacer(minLength: 12)
                Text(Words.amount(payment.amount, payment.currency, signed: true)).monospacedDigit().foregroundStyle(payment.amount.hasPrefix("-") ? Color.primary : .moneyIn)
            }
            .contentShape(.rect)
        }
        .buttonStyle(.plain).accessibilityElement(children: .combine).accessibilityAddTraits(isTicked ? .isSelected : [])
    }

    private func save() async -> Bool {
        struct Answer: Decodable { let id: String }
        var question = Question("saveEvent", ids: ticks.sorted())
        (question.event, question.name) = (event, name)
        var made: String?
        await ledger.attempt { made = try await Core.shared.ask(question, as: Answer.self).id; try await ledger.reload() }
        if let made { done(made) }
        return made != nil
    }
}

private struct RenameEventSheet: View {
    @Environment(Ledger.self) private var ledger
    let id: String
    @State var name: String
    @FocusState private var isNaming: Bool

    var body: some View {
        SheetFrame(title: "Rename", action: "Rename", isReady: !name.trimmingCharacters(in: .whitespaces).isEmpty, run: {
            var question = Question("renameEvent", id: id)
            question.name = name
            return await ledger.change(question)
        }) { TextField("Name", text: $name).focused($isNaming).onAppear { isNaming = true } }
    }
}

extension Words {
    /// "14 June to 26 August 2026, 9 payments".
    static func span(_ first: String?, _ last: String?, _ payments: Int, isLong: Bool = false) -> String {
        guard let first, let last else { return "No payments yet" }
        let range = range(first, last, isLong: true)
        return "\(range)\(isLong && first.prefix(4) == last.prefix(4) || !isLong && first.prefix(4) == last.prefix(4) && last.prefix(4) != stored(.now).prefix(4) ? " \(last.prefix(4))" : ""), \(count(payments, "payment", "payments"))"
    }

    /// What was spent, without a sign, or "+€16.00" where more came back.
    static func spent(_ total: String, _ currency: String) -> String { total.hasPrefix("-") && number(total) != 0 ? amount(String(total.dropFirst()), currency, signed: true) : amount(total, currency) }
}
