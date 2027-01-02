import SwiftUI

/// Everything that has the words, of every month.
struct SearchPage: View {
    @Environment(Ledger.self) private var ledger
    @Environment(\.isWide) private var isWide
    @State private var text = ""
    @State private var found: SearchAnswer?
    @State private var recent: [String] = []
    @State private var isAll = false

    private struct Asked: Equatable { let text: String; let isAll: Bool; let version: Int }
    private var isEmpty: Bool { text.trimmingCharacters(in: .whitespaces).isEmpty }

    #if os(macOS)
    private static let field = SearchFieldPlacement.toolbar
    #else
    private static let field = SearchFieldPlacement.navigationBarDrawer(displayMode: .always)
    #endif

    var body: some View {
        List {
            if isEmpty { start } else if let found { results(found) }
        }
        .overlay { if !isEmpty, let found, found.count == 0, found.goTo.isEmpty { ContentUnavailableView.search(text: text) } }
        .navigationTitle("Search")
        .searchable(text: $text, placement: Self.field, prompt: "Merchant, category, event, note or amount")
        .onSubmit(of: .search) { keep() }
        .toolbar { ToolbarItem(placement: .primaryAction) { UndoButton(ledger: ledger) } }
        .onChange(of: text) { isAll = false }
        .task(id: Asked(text: text, isAll: isAll, version: ledger.version)) {
            if isEmpty { found = nil; recent = await ledger.recentSearches(); return }
            // Not for every letter of a word that is being typed.
            try? await Task.sleep(for: .milliseconds(120))
            guard !Task.isCancelled else { return }
            if let answer = await ledger.search(text, isAll: isAll), !Task.isCancelled { found = answer }
        }
        #if TRIAL
        .task { if let word = SelfCheck.word(after: "--find") { text = word }; for word in SelfCheck.has("--recent") ? ["64.35", "Weekend in Riga", "FRESHMART"] : [] { await ledger.keep(search: word) }; recent = await ledger.recentSearches() }
        #endif
    }

    @ViewBuilder private var start: some View {
        if !recent.isEmpty {
            Section {
                ForEach(recent, id: \.self) { word in
                    Button { text = word } label: { Label { Text(word).foregroundStyle(Color.primary) } icon: { Image(systemName: "magnifyingglass").foregroundStyle(Color.secondary) }.frame(maxWidth: .infinity, alignment: .leading).contentShape(.rect) }
                }
            } header: {
                HStack { Text("Recent"); Spacer(); Button("Clear") { Task { await ledger.forgetSearches(); recent = [] } }.font(.subheadline).textCase(nil).buttonStyle(.borderless) }
            } footer: { reach }
            .buttonStyle(.plain)
        }
        // Without the sidebar these pages have no tab.
        if !isWide {
            Section("More") {
                ForEach([Place.history, .events, .regular, .rules, .categories, .settings]) { place in
                    Button { ledger.goTo = place } label: {
                        HStack { Label { Text(place.title(partner: nil)).foregroundStyle(Color.primary) } icon: { Image(systemName: place.symbol).foregroundStyle(Color.accent) }; Spacer(); Chevron() }.contentShape(.rect)
                    }
                    .buttonStyle(.plain)
                }
            }
        }
        if recent.isEmpty { Section {} footer: { reach } }
    }

    @ViewBuilder private var reach: some View {
        if let first = ledger.state.months.first { Text("Searches every month since \(Words.month(first)). Try an amount, such as 64.35.") }
    }

    @ViewBuilder private func results(_ found: SearchAnswer) -> some View {
        if !found.goTo.isEmpty {
            Section("Go to") {
                ForEach(found.goTo, id: \.self.key) { place in
                    Button { go(place) } label: {
                        HStack(spacing: 14) {
                            icon(place).foregroundStyle(.secondary).frame(width: 26)
                            VStack(alignment: .leading, spacing: 2) { Text(place.name); Text(detail(place)).font(.subheadline).foregroundStyle(.secondary) }
                            Spacer()
                            Chevron()
                        }
                        .contentShape(.rect)
                    }
                    .buttonStyle(.plain)
                }
            }
        }
        if found.count > 0 {
            Section {
                FoundPayments(found: found) { keep() }
                if found.payments.count < found.count { Button("Show all \(found.count.formatted())") { isAll = true } }
            } header: {
                HStack {
                    Text(Words.count(found.count, "payment", "payments"))
                    Spacer()
                    Text(Words.amount(found.sum, found.currency, signed: true)).monospacedDigit().foregroundStyle(.secondary)
                }
            } footer: { if found.others > 0 { Text("The sum leaves out \(Words.count(found.others, "payment", "payments")) in other currencies.") } }
        }
    }

    @ViewBuilder private func icon(_ place: SearchAnswer.Place) -> some View {
        switch place.kind {
        case "event": Image(systemName: Place.events.symbol)
        case "rule": Image(systemName: Place.rules.symbol)
        case "regular": Image(systemName: Place.regular.symbol)
        default: CategoryIcon(name: place.icon)
        }
    }

    private func detail(_ place: SearchAnswer.Place) -> String {
        switch place.kind {
        case "event": "Event"
        case "rule": place.group.isEmpty ? "Rule" : "Rule for \(place.group)"
        case "regular": "Regular payment"
        default: place.group.isEmpty ? "Category" : "Subcategory of \(place.group)"
        }
    }

    private func go(_ place: SearchAnswer.Place) {
        keep()
        switch place.kind {
        case "event": ledger.open(.event(place.id), on: .events)
        case "rule": ledger.open(.rule(place.id), on: .rules)
        case "regular": ledger.open(.regular(place.id), on: .regular)
        default: ledger.open(.category(place.id), on: .categories)
        }
    }

    private func keep() { Task { await ledger.keep(search: text) } }
}

extension SearchAnswer.Place { var key: String { kind + id } }

/// Payments of any month. Tapping one opens it where it can be changed.
struct FoundPayments: View {
    @Environment(Ledger.self) private var ledger
    let found: SearchAnswer
    var opened: () -> Void = {}

    var body: some View {
        ForEach(found.payments) { payment in
            Button { open(payment) } label: { FoundRow(payment: payment, partner: ledger.partner) }.buttonStyle(.plain)
        }
    }

    private func open(_ payment: SearchAnswer.Payment) {
        opened()
        Task {
            if payment.isByPartner { await ledger.show(month: String(payment.date.prefix(7))); ledger.goTo = .partner } else { await ledger.open(payment: payment.id) }
        }
    }
}

struct FoundRow: View {
    let payment: SearchAnswer.Payment
    let partner: String

    var body: some View {
        HStack(spacing: 14) {
            CategoryIcon(name: payment.icon).foregroundStyle(.secondary).frame(width: 26)
            VStack(alignment: .leading, spacing: 2) {
                Text(payment.title).lineLimit(1)
                Text([Words.dayAndYear(payment.date), payment.category, payment.isByPartner ? "\(partner) paid" : nil].compactMap { $0 }.joined(separator: ", ")).font(.subheadline).foregroundStyle(.secondary).lineLimit(1)
            }
            Spacer(minLength: 12)
            if let tag = payment.tag, let name = payment.tagName { TagMark(id: tag, name: name) }
            Text(Words.amount(payment.amount, payment.currency, signed: true)).monospacedDigit().foregroundStyle(payment.amount.hasPrefix("-") ? Color.primary : .moneyIn).frame(minWidth: 96, alignment: .trailing)
        }
        .contentShape(.rect).accessibilityElement(children: .combine)
    }
}

/// "Shared" with its two people, in small letters.
struct TagMark: View {
    let id, name: String

    var body: some View {
        HStack(spacing: 4) { if id != "Mixed" { Image(systemName: AppState.Tag.symbol(id)).imageScale(.small) }; Text(name) }.font(.subheadline).foregroundStyle(.secondary).fixedSize()
    }
}

/// The payments behind a category, a rule or an event, over the page that names them.
struct PaymentListSheet: View {
    @Environment(\.dismiss) private var dismiss
    @Environment(Ledger.self) private var ledger
    /// "category Id", "rule Id" or "event Id".
    let what: String
    let title: String
    @State private var found: SearchAnswer?
    @State private var isAll = false

    var body: some View {
        NavigationStack {
            List {
                if let found {
                    Section {
                        FoundPayments(found: found) { dismiss() }
                        if found.payments.count < found.count { Button("Show all \(found.count.formatted())") { isAll = true } }
                    } header: {
                        HStack { Text(Words.count(found.count, "payment", "payments")); Spacer(); Text(Words.amount(found.sum, found.currency, signed: true)).monospacedDigit() }
                    }
                }
            }
            .navigationTitle(title)
            #if !os(macOS)
            .navigationBarTitleDisplayMode(.inline)
            #endif
            .toolbar { ToolbarItem(placement: .confirmationAction) { Button("Done") { dismiss() } } }
        }
        .task(id: isAll) { found = await ledger.payments(of: what, isAll: isAll) }
        #if os(macOS)
        .frame(minWidth: 560, minHeight: 460)
        #endif
    }
}

extension Words {
    /// "15 Dec", and with the year when that is another one than now.
    static func dayAndYear(_ date: String) -> String { date.prefix(4) == stored(.now).prefix(4) ? shortDate(date) : longDay(date) }
}

extension Ledger {
    func search(_ text: String, isAll: Bool) async -> SearchAnswer? {
        var question = Question("search", yes: isAll)
        question.name = text
        return try? await Core.shared.ask(question, as: SearchAnswer.self)
    }

    func payments(of what: String, isAll: Bool) async -> SearchAnswer? {
        var question = Question("paymentsBehind", yes: isAll)
        question.name = what
        return try? await Core.shared.ask(question, as: SearchAnswer.self)
    }

    func recentSearches() async -> [String] {
        struct Answer: Decodable { let recent: [String] }
        return (try? await Core.shared.ask(Question("recentSearches"), as: Answer.self).recent) ?? []
    }

    func keep(search text: String) async {
        var question = Question("keepSearch")
        question.name = text
        await attempt { try await Core.shared.tell(question) }
    }

    func forgetSearches() async { await attempt { try await Core.shared.tell(Question("forgetSearches")) } }
}
