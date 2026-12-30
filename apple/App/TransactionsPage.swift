import SwiftUI

struct TransactionsPage: View {
    @Environment(Ledger.self) private var ledger
    @Environment(\.isWide) private var isWide
    @State private var isChoosingMonth = false
    @State private var opened: String?
    @State private var picking: String?
    let goToSummary: () -> Void

    var body: some View {
        List(selection: $opened) {
            choices
            if let page = ledger.page {
                ForEach(page.days) { day in
                    Section(Words.day(day.date)) {
                        ForEach(day.rows) { payment in
                            PaymentRow(payment: payment, picking: $picking)
                                .tag(payment.id)
                                .listRowBackground(background(payment))
                                .swipeActions(edge: .leading) { tags(payment) }
                                .swipeActions(edge: .trailing) { Button("Category", systemImage: "folder") { picking = payment.id }.tint(.accent) }
                                .contextMenu { menu(payment) }
                        }
                    }
                }
            }
        }
        .overlay { if ledger.page?.days.isEmpty == true { empty } }
        .background(Color.page, ignoresSafeAreaEdges: .all)
        .navigationTitle("Transactions")
        .navigationSubtitle(subtitle)
        .toolbar {
            LedgerToolbar(ledger: ledger, isWide: isWide, isChoosing: $isChoosingMonth)
            if isWide {
                ToolbarSpacer(.fixed, placement: .primaryAction)
                ToolbarItem(placement: .primaryAction) { mainButton }
            }
        }
        .modifier(BottomBar(isWide: isWide) { bottomBar })
        .inspector(isPresented: Binding { isWide && opened != nil } set: { if !$0, isWide { opened = nil } }) { details.inspectorColumnWidth(336) }
        .sheet(isPresented: Binding { !isWide && opened != nil } set: { if !$0, !isWide { opened = nil } }) { details }
        #if TRIAL
        .task {
            try? await Task.sleep(for: .seconds(1))
            opened = SelfCheck.payment("--details", ledger); picking = SelfCheck.payment("--category", ledger)
        }
        #endif
    }

    private func background(_ payment: Payment) -> Color? {
        payment.id == opened ? .accent.opacity(0.18) : payment.asks == nil ? nil : .decide
    }

    @ViewBuilder private var details: some View {
        if let payment = ledger.payment(opened) {
            PaymentDetails(payment: payment) { opened = nil }
        }
    }

    // MARK: Above the list

    private var subtitle: String {
        guard let page = ledger.page else { return "" }
        return Words.count(page.transactions, "transaction", "transactions") + (page.lastDay.map { ", statements to \(Words.shortDay($0))" } ?? "")
    }

    private var quietLine: String {
        guard let page = ledger.page else { return "" }
        let parts = [page.done > 0 ? "\(page.done) done" : nil, page.suggested > 0 ? "\(page.suggested) suggested" : nil, page.toDecide > 0 ? "\(page.toDecide) for you to decide" : nil,
                     page.possibleTransfers > 0 ? Words.count(page.possibleTransfers, "possible transfer", "possible transfers") : nil]
        return parts.compactMap { $0 }.joined(separator: ", ")
    }

    private var choices: some View {
        Section {
            VStack(alignment: .leading, spacing: 10) {
                HStack(spacing: 10) {
                    Picker("Show", selection: Binding { ledger.tab } set: { tab in Task { await ledger.show(tab) } }) {
                        Text("Money in and out").tag(Ledger.Tab.money)
                        Text("Transfers").tag(Ledger.Tab.transfers)
                    }
                    .pickerStyle(.segmented).labelsHidden().fixedSize()
                    if let page = ledger.page, page.toReview > 0 || page.done > 0 {
                        Button { Task { await ledger.show(onlyReview: !ledger.onlyReview) } } label: {
                            Text(page.toReview > 0 ? "Needs review (\(page.toReview))" : "Reviewed (\(page.done))")
                                .font(.subheadline.weight(.medium)).foregroundStyle(ledger.onlyReview ? Color.accent : .primary)
                                .padding(.horizontal, 14).frame(minHeight: 32)
                                .background(ledger.onlyReview ? Color.accent.opacity(0.14) : .gray.opacity(0.16), in: .capsule)
                                .overlay { if ledger.onlyReview { Capsule().strokeBorder(Color.accent) } }
                        }
                        .buttonStyle(.plain).accessibilityAddTraits(ledger.onlyReview ? .isSelected : [])
                    }
                }
                if ledger.onlyReview, let page = ledger.page {
                    let says = [isWide && !quietLine.isEmpty ? quietLine + "." : nil, page.suggested > 0 ? "Suggestions that look right need no tap." : nil].compactMap { $0 }
                    if !says.isEmpty { Text(says.joined(separator: " ")).font(.subheadline).foregroundStyle(.secondary) }
                }
            }
            .listRowBackground(Color.clear)
            .listRowInsets(EdgeInsets(top: 4, leading: 4, bottom: 10, trailing: 4))
            .selectionDisabled()
        }
        .listSectionSeparator(.hidden)
    }

    private var bottomBar: some View {
        HStack {
            if ledger.onlyReview, !quietLine.isEmpty { Text(quietLine).font(.subheadline).padding(.horizontal, 18).padding(.vertical, 12).glassEffect() }
            Spacer()
            mainButton.controlSize(.large)
        }
        .padding(.horizontal, 20).padding(.bottom, 8)
    }

    private var mainButton: some View {
        let suggested = ledger.page?.suggested ?? 0
        return Button(suggested > 0 ? "Confirm \(suggested) and see summary" : "See summary") {
            Task {
                opened = nil
                await ledger.confirm()
                goToSummary()
            }
        }
        .buttonStyle(.glassProminent).tint(.mainButton)
    }

    private var empty: some View {
        ContentUnavailableView {
            Label(ledger.onlyReview ? "Nothing to review" : "No payments", systemImage: ledger.onlyReview ? "checkmark.circle" : "tray")
        } actions: {
            if ledger.onlyReview { Button("Show all payments") { Task { await ledger.show(onlyReview: false) } } }
        }
    }

    // MARK: A row's actions

    // The tags it doesn't have. A full swipe takes the first.
    private func tags(_ payment: Payment) -> some View {
        ForEach(payment.hasTag && payment.asks == nil ? ledger.state.tags.filter { $0.id != payment.tag } : []) { tag in
            Button(tag.name, systemImage: tag.symbol) { Task { await ledger.tag(payment, tag.id) } }.tint(tag.id == "Shared" ? .blue : tag.id == "Private" ? .indigo : .teal)
        }
    }

    @ViewBuilder private func menu(_ payment: Payment) -> some View {
        Button("Details", systemImage: "info.circle") { opened = payment.id }
        Button("Category…", systemImage: "folder") { picking = payment.id }
        Menu("Tag", systemImage: "person.2") {
            ForEach(ledger.state.tags) { tag in
                Button(tag.name, systemImage: tag.id == payment.tag ? "checkmark" : tag.symbol) { Task { await ledger.tag(payment, tag.id) } }
            }
        }
        .disabled(!payment.hasTag)
        Divider()
        Button("Leave out", systemImage: "eye.slash") { Task { await ledger.leaveOut(payment) } }
    }
}

/// Upright, the main button is within reach at the bottom.
struct BottomBar<Bar: View>: ViewModifier {
    let isWide: Bool
    @ViewBuilder let bar: () -> Bar

    func body(content: Content) -> some View {
        #if TRIAL
        // Which of these leaves the white band at the top?
        if SelfCheck.has("--try-inset") {
            content.safeAreaInset(edge: .bottom) { if !isWide { bar() } }
        } else if SelfCheck.has("--try-none") {
            content
        } else if SelfCheck.has("--try-colour") {
            content.safeAreaBar(edge: .bottom) { if !isWide { bar() } }.toolbarBackground(Color.page, for: .automatic)
        } else {
            content.safeAreaBar(edge: .bottom) { if !isWide { bar() } }
        }
        #else
        content.safeAreaBar(edge: .bottom) { if !isWide { bar() } }
        #endif
    }
}

struct PaymentRow: View {
    @Environment(Ledger.self) private var ledger
    let payment: Payment
    @Binding var picking: String?

    var body: some View {
        HStack(alignment: .top, spacing: 14) {
            Group {
                if payment.asks != nil { Image(systemName: "exclamationmark.triangle").foregroundStyle(Color.decideText) }
                else if payment.isPayingBack { Image(systemName: "arrow.turn.up.left") }
                else if payment.lines > 0 { Image(systemName: "arrow.branch") }
                else { CategoryIcon(name: payment.icon) }
            }
            .font(.title3).foregroundStyle(.secondary).frame(width: 28).padding(.top, 2).accessibilityHidden(true)
            VStack(alignment: .leading, spacing: 6) {
                HStack(alignment: .firstTextBaseline, spacing: 8) {
                    Text(payment.title).lineLimit(1)
                    if !payment.second.isEmpty { Text(payment.second).font(.subheadline).foregroundStyle(.secondary).lineLimit(1) }
                }
                secondLine
            }
            Spacer(minLength: 12)
            VStack(alignment: .trailing, spacing: 6) {
                Text(payment.toAccount == nil ? Words.amount(payment.amount, payment.currency, signed: true) : Words.amount(payment.amount.replacing("-", with: ""), payment.currency))
                    .foregroundStyle(payment.toAccount == nil && !payment.amount.hasPrefix("-") ? Color.moneyIn : .primary)
                if let part = payment.partnerPart, let partner = ledger.state.partner { Text("\(partner) \(Words.amount(part, payment.currency))").font(.subheadline).foregroundStyle(.secondary) }
            }
            .monospacedDigit().lineLimit(1).fixedSize()
        }
        .frame(minHeight: 52)
        .contentShape(.rect)
        // The row whose details are open has a light background, so its text stays dark.
        .foregroundStyle(Color.primary, Color.secondary)
        .environment(\.backgroundProminence, .standard)
    }

    @ViewBuilder private var secondLine: some View {
        switch payment.asks {
        case "category":
            ViewThatFits(in: .horizontal) {
                HStack { guesses }
                VStack(alignment: .leading) { guesses }
            }
        case "transfer":
            question("Looks like a transfer to your own account", "Transfer", "Not a transfer") { await ledger.answer(payment, isTransfer: $0) }
        case "payingBack":
            question(payment.amount.hasPrefix("-") ? "Is it you paying \(ledger.state.partner ?? "") back?" : "Is it \(ledger.state.partner ?? "") paying you back?", "Paying back", "Something else") { await ledger.answer(payment, isPayingBack: $0) }
        default:
            HStack(spacing: 14) {
                categoryButton
                if let tag = payment.tag, let name = payment.tagName { small(name, AppState.Tag.symbol(tag)) }
                if payment.how == "suggested" { HStack(spacing: 5) { Text("Suggested"); StrengthBars(strength: payment.strength) } }
                if payment.how == "you" { small("You", "person") }
                if payment.how == "confirmed" { small("Confirmed", "checkmark") }
                if let event = payment.event { small(event, "airplane") }
                if let to = payment.toAccount { Text("\(payment.account) → \(to)").lineLimit(1) }
            }
            .font(.subheadline).foregroundStyle(.secondary)
        }
    }

    private func small(_ text: String, _ symbol: String) -> some View {
        HStack(spacing: 4) { Image(systemName: symbol).imageScale(.small); Text(text).lineLimit(1) }
    }

    private var categoryButton: some View {
        Button { picking = payment.id } label: {
            HStack(spacing: 4) {
                if !payment.group.isEmpty { Text(payment.group + " ›").foregroundStyle(Color.secondary) }
                // The category is what the row is about, so its group gives way first.
                Text(payment.category).layoutPriority(1).foregroundStyle(Color.primary).fontWeight(.medium)
                Image(systemName: "chevron.up.chevron.down").imageScale(.small).foregroundStyle(Color.secondary)
            }
            .lineLimit(1)
        }
        .layoutPriority(1)
        .buttonStyle(.borderless).disabled(payment.lines > 0 || payment.isPayingBack)
        .popover(isPresented: isPicking) { CategoryPicker(payment: payment) { picking = nil } }
    }

    @ViewBuilder private var guesses: some View {
        ForEach(payment.guesses) { guess in
            Button { Task { await ledger.file(payment, as: guess.id) } } label: { HStack(spacing: 6) { CategoryIcon(name: guess.icon); Text(guess.name) }.lineLimit(1).foregroundStyle(Color.primary) }
        }
        .buttonStyle(GuessStyle())
        Button(payment.guesses.isEmpty ? "Choose a category…" : "Other…") { picking = payment.id }
            .foregroundStyle(Color.accent)
            .buttonStyle(GuessStyle())
            .popover(isPresented: isPicking) { CategoryPicker(payment: payment) { picking = nil } }
    }

    private func question(_ text: String, _ yes: String, _ no: String, answer: @escaping (Bool) async -> Void) -> some View {
        VStack(alignment: .leading, spacing: 8) {
            Text(text).font(.subheadline).foregroundStyle(Color.decideText)
            HStack {
                Button(yes) { Task { await answer(true) } }
                Button(no) { Task { await answer(false) } }
            }
            .buttonStyle(GuessStyle())
        }
    }

    private var isPicking: Binding<Bool> { Binding { picking == payment.id } set: { if !$0, picking == payment.id { picking = nil } } }
}

struct CategoryPicker: View {
    @Environment(Ledger.self) private var ledger
    @State private var categories: Categories?
    @State private var search = ""
    let payment: Payment
    let done: () -> Void

    var body: some View {
        NavigationStack {
            List {
                if let categories {
                    if search.isEmpty {
                        if !categories.guesses.isEmpty { Section("Best guesses") { ForEach(categories.guesses) { choice($0) } } }
                        if !categories.recent.isEmpty { Section("Recently used") { ForEach(categories.recent) { choice($0) } } }
                        ForEach(sections(categories), id: \.self) { section in
                            Section(section) {
                                ForEach(categories.groups.filter { $0.section == section }) { group in
                                    NavigationLink(value: group) { Label { Text(group.name) } icon: { CategoryIcon(name: group.icon).foregroundStyle(Color.secondary) } }
                                }
                            }
                        }
                    } else {
                        ForEach(found(categories)) { choice($0) }
                    }
                }
            }
            .overlay { if let categories, !search.isEmpty, found(categories).isEmpty { ContentUnavailableView.search(text: search) } }
            #if os(macOS)
            // In a popover on a Mac, a title and .searchable end up in the window's own toolbar.
            .safeAreaInset(edge: .top) {
                TextField("Search categories", text: $search).textFieldStyle(.roundedBorder).padding([.horizontal, .top], 12).onSubmit { fileFirst() }
            }
            #else
            .searchable(text: $search, prompt: "Search categories")
            .onSubmit(of: .search) { fileFirst() }
            .navigationTitle("Category")
            #endif
            .navigationDestination(for: Categories.Group.self) { group in
                List(group.categories) { choice($0) }
                    #if !os(macOS)
                    .navigationTitle(group.name)
                    #endif
            }
            #if !os(macOS)
            .navigationBarTitleDisplayMode(.inline)
            #endif
        }
        .frame(minWidth: 380, minHeight: 576)
        .task { categories = await ledger.categories(for: payment) }
    }

    private func sections(_ categories: Categories) -> [String] {
        categories.groups.map(\.section).reduce(into: []) { if !$0.contains($1) { $0.append($1) } }
    }

    private func found(_ categories: Categories) -> [CategoryChoice] {
        let all = categories.groups.flatMap(\.categories).filter { $0.name.localizedStandardContains(search) || $0.group.localizedStandardContains(search) }
        return all.filter { $0.name.localizedStandardContains(search) } + all.filter { !$0.name.localizedStandardContains(search) }
    }

    private func fileFirst() {
        if let first = categories.map(found)?.first { file(first) }
    }

    private func choice(_ choice: CategoryChoice) -> some View {
        Button { file(choice) } label: {
            HStack(spacing: 12) {
                CategoryIcon(name: choice.icon).frame(width: 26).foregroundStyle(Color.secondary)
                HStack(spacing: 4) {
                    if !choice.group.isEmpty { Text(choice.group + " ›").foregroundStyle(Color.secondary) }
                    Text(choice.name).foregroundStyle(Color.primary)
                }
                .lineLimit(1)
                Spacer()
                if choice.strength > 0 { StrengthBars(strength: choice.strength).foregroundStyle(Color.secondary) }
                if choice.id == payment.categoryId { Image(systemName: "checkmark").foregroundStyle(Color.accent) }
            }
            .contentShape(.rect)
        }
        #if os(macOS)
        .buttonStyle(.plain)
        #endif
    }

    private func file(_ choice: CategoryChoice) {
        done()
        Task { await ledger.file(payment, as: choice.id) }
    }
}

struct PaymentDetails: View {
    @Environment(Ledger.self) private var ledger
    @State private var picking = false
    let payment: Payment
    let done: () -> Void

    var body: some View {
        Form {
            Section {
                VStack(alignment: .leading, spacing: 4) {
                    HStack(alignment: .firstTextBaseline) {
                        Text(payment.title).font(.title3.bold())
                        Spacer()
                        // Not in a toolbar: beside the list, that would be the page's own.
                        Button("Close", systemImage: "xmark", action: done).labelStyle(.iconOnly).buttonStyle(.borderless).foregroundStyle(Color.secondary).keyboardShortcut(.cancelAction)
                    }
                    if !payment.second.isEmpty { Text(payment.second).foregroundStyle(.secondary) }
                    Text(Words.amount(payment.amount, payment.currency, signed: true)).font(.title2.bold()).monospacedDigit().foregroundStyle(payment.amount.hasPrefix("-") ? Color.primary : .moneyIn)
                    Text("\(Words.longDay(payment.date)), \(payment.account)").font(.subheadline).foregroundStyle(.secondary)
                }
                .listRowBackground(Color.clear).listRowInsets(EdgeInsets(top: 0, leading: 16, bottom: 0, trailing: 16))
            }
            Section("Category") {
                Button { picking = true } label: {
                    HStack {
                        if payment.categoryId == nil { Text(payment.isPayingBack || payment.lines > 0 ? payment.category : "Choose a category") } else {
                            CategoryIcon(name: payment.icon)
                            Text(payment.group.isEmpty ? payment.category : "\(payment.group) › \(payment.category)")
                        }
                        Spacer()
                        Image(systemName: "chevron.up.chevron.down").imageScale(.small).foregroundStyle(Color.secondary)
                    }
                }
                .foregroundStyle(Color.primary).disabled(payment.isPayingBack || payment.lines > 0)
                .popover(isPresented: $picking) { CategoryPicker(payment: payment) { picking = false } }
            }
            if payment.hasTag, payment.asks == nil {
                Section {
                    Picker("Tag", selection: Binding { payment.tag ?? "" } set: { tag in Task { await ledger.tag(payment, tag) } }) {
                        ForEach(ledger.state.tags) { Text($0.name).tag($0.id) }
                    }
                    .pickerStyle(.segmented).labelsHidden()
                } header: { Text("Tag") } footer: {
                    if let part = payment.partnerPart, let partner = ledger.state.partner {
                        Text(payment.tag == "Shared" ? "\(partner)’s share is \(Words.amount(part, payment.currency))." : "\(partner) owes you all of it, \(Words.amount(part, payment.currency)).")
                    }
                }
            }
            if !payment.why.isEmpty { Section("Why it is filed like this") { Text(payment.why).foregroundStyle(.secondary) } }
            Section {
                Button("Leave out", systemImage: "eye.slash") {
                    done()
                    Task { await ledger.leaveOut(payment) }
                }
            }
        }
        .formStyle(.grouped)
    }
}
