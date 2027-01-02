import SwiftUI

struct TransactionsPage: View {
    @Environment(Ledger.self) private var ledger
    @Environment(\.isWide) private var isWide
    @State private var isChoosingMonth = false
    @State private var opened: String?
    @State private var picking: String?
    /// The rows that are ticked, or nil while the user isn't selecting.
    @State private var chosen: Set<String>?
    @State private var isPickingForChosen = false
    @State private var isPickingEvent = false
    @State private var dialog: PaymentDialog?
    let goToSummary: () -> Void

    var body: some View {
        List(selection: Binding { chosen == nil ? opened : nil } set: { id in
            if chosen == nil { opened = id } else if let id { chosen?.formSymmetricDifference([id]) }
        }) {
            if !ledger.state.months.isEmpty { choices }
            if let page = ledger.page {
                ForEach(page.days) { day in
                    Section(day.title ?? Words.day(day.date)) {
                        ForEach(day.rows) { payment in
                            PaymentRow(payment: payment, picking: $picking, isChosen: chosen?.contains(payment.id))
                                .tag(payment.id)
                                .listRowBackground(background(payment))
                                .swipeActions(edge: .leading) { if chosen == nil { tags(payment) } }
                                .swipeActions(edge: .trailing) {
                                    if chosen == nil {
                                        Button("Category", systemImage: "folder") { picking = payment.id }.tint(.accent)
                                        Button("Split", systemImage: "arrow.branch") { dialog = .split(payment) }.tint(.gray).disabled(payment.isPayingBack || payment.toAccount != nil)
                                    }
                                }
                                .contextMenu { if chosen == nil { menu(payment) } }
                        }
                    }
                }
            }
        }
        .modifier(PullToSync(ledger: ledger))
        .overlay { if ledger.state.months.isEmpty { NoPaymentsYet(ledger: ledger) } else if !ledger.isYear, !ledger.state.months.contains(ledger.month) { NoStatement(ledger: ledger, period: ledger.period) } else if ledger.page?.days.isEmpty == true { empty } }
        .navigationTitle("Transactions")
        .navigationSubtitle(subtitle)
        .toolbar {
            LedgerToolbar(ledger: ledger, isWide: isWide, isChoosing: $isChoosingMonth, hasYear: true)
            if chosen == nil {
                ToolbarItemGroup(placement: .primaryAction) {
                    Button("Add a transaction", systemImage: "plus") { dialog = .add }
                    filterMenu
                    Button("Select", systemImage: "checkmark.circle") { (opened, chosen) = (nil, []) }
                }
            }
            if isWide || chosen != nil {
                ToolbarSpacer(.fixed, placement: .primaryAction)
                ToolbarItem(placement: .primaryAction) {
                    if chosen == nil { mainButton } else { Button("Done") { chosen = nil }.buttonStyle(.glassProminent).tint(.mainButton).keyboardShortcut(.cancelAction) }
                }
            }
        }
        .modifier(BottomBar(isShown: !isWide || chosen != nil) { if chosen == nil { bottomBar } else { selectionBar } })
        .paymentDialogs($dialog)
        .modifier(MenuRequests(chosen: chosen ?? Set([opened].compactMap(\.self)), isPickingEvent: $isPickingEvent, dialog: $dialog, run: run, leaveOut: leaveOut))
        .onChange(of: ledger.opening, initial: true) { if case .payment(let id) = ledger.opening { (chosen, opened, ledger.opening) = (nil, id, nil) } }
        .onChange(of: ledger.period) { if chosen != nil { chosen = [] } }
        .onChange(of: ledger.tab) { if chosen != nil { chosen = [] } }
        // One that left the list, such as with another tag while only Shared is shown, may not be changed unseen with the next choice.
        .onChange(of: chosen == nil ? [] : shownIds) { _, shown in chosen?.formIntersection(shown) }
        .sidePanel(isPresented: Binding { isWide && opened != nil } set: { if !$0, isWide { opened = nil } }) { details }
        // After the panel, as on a Mac that has a white background of its own behind the title.
        .background(Color.page, ignoresSafeAreaEdges: .all)
        .sheet(isPresented: Binding { !isWide && opened != nil } set: { if !$0, !isWide { opened = nil } }) { details }
        #if TRIAL
        .task {
            try? await Task.sleep(for: .seconds(1))
            opened = SelfCheck.payment("--details", ledger); picking = SelfCheck.payment("--category", ledger)
            dialog = SelfCheck.has("--add") ? .add : SelfCheck.payment("--split", ledger).flatMap { ledger.payment($0) }.map { .split($0) }
            if SelfCheck.has("--year") { ledger.isYear = true }
            if SelfCheck.has("--select") { chosen = Set(ledger.page?.toConfirm ?? []) }
        }
        #endif
    }

    /// What the menu bar or a key asks for, about the payments that are open or ticked.
    private func run(_ wanted: AppCommands.Request) -> KeyPress.Result {
        if wanted == .add { dialog = .add; return .handled }
        if wanted == .event { isPickingEvent = true; return .handled }
        if wanted == .category, chosen?.isEmpty == false { isPickingForChosen = true; return .handled }
        guard let payment = ledger.payment(chosen?.count == 1 ? chosen?.first : opened) else { return .ignored }
        switch wanted {
        case .category: picking = payment.id
        case .details: (chosen, opened) = (nil, payment.id)
        case .split: dialog = .split(payment)
        case .regular: dialog = .regular(payment)
        default: return .ignored
        }
        return .handled
    }

    private func leaveOut() -> KeyPress.Result {
        guard chosen == nil, let payment = ledger.payment(opened), !payment.isByHand else { return .ignored }
        Task { await ledger.leaveOut(payment) }
        return .handled
    }

    private func background(_ payment: Payment) -> Color? {
        payment.id == opened ? .accent.opacity(0.18) : payment.asks == nil ? nil : .decide
    }

    @ViewBuilder private var details: some View {
        if let payment = ledger.payment(opened) {
            PaymentDetails(payment: payment) { opened = nil }.id(payment.id)
        }
    }

    // MARK: Above the list

    private var subtitle: String {
        guard let page = ledger.page else { return " " }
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
                    if let filter = ledger.filter {
                        Button { Task { await ledger.show(only: nil) } } label: {
                            HStack(spacing: 6) { Text(filter.name); Image(systemName: "xmark").imageScale(.small) }
                                .font(.subheadline.weight(.medium)).foregroundStyle(Color.accent).lineLimit(1)
                                .padding(.horizontal, 14).frame(minHeight: 32)
                                .background(Color.accent.opacity(0.14), in: .capsule).overlay { Capsule().strokeBorder(Color.accent) }
                        }
                        .buttonStyle(.plain).accessibilityHint("Shows all payments again")
                    }
                }
                if ledger.onlyReview, let page = ledger.page {
                    let says = [isWide && !quietLine.isEmpty ? quietLine + "." : nil, page.suggested > 0 ? "Suggestions that look right need no \(Words.tap.lowercased())." : nil].compactMap { $0 }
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

    private var shownIds: Set<String> { Set(ledger.page?.days.flatMap(\.rows).map(\.id) ?? []) }

    private var selectionBar: some View {
        let chosen = chosen ?? []
        let all = shownIds
        return HStack(spacing: 20) {
            Text("\(chosen.count) selected").fontWeight(.semibold).monospacedDigit()
            Button(chosen == all ? "Select none" : "Select all") { self.chosen = chosen == all ? [] : all }
            Divider().frame(height: 24)
            Group {
                Button("Category", systemImage: "folder") { isPickingForChosen = true }
                    .popover(isPresented: $isPickingForChosen) {
                        CategoryPicker(payment: nil) { choice in
                            isPickingForChosen = false
                            Task { await ledger.file(chosen, as: choice.id) }
                        }
                    }
                if !ledger.state.tags.isEmpty {
                    Menu("Tag", systemImage: "person.2") {
                        ForEach(ledger.state.tags) { tag in Button(tag.name, systemImage: tag.symbol) { Task { await ledger.tag(chosen, tag.id) } } }
                    }
                }
                Menu("Event", systemImage: "airplane") { EventChoices(ids: chosen, dialog: $dialog) }
            }
            .disabled(chosen.isEmpty)
        }
        .menuStyle(.button).buttonStyle(.borderless).fixedSize()
        .padding(.horizontal, 22).padding(.vertical, 14).glassEffect().padding(.bottom, 8)
    }

    private var filterMenu: some View {
        Menu("Group and filter", systemImage: "line.3.horizontal.decrease") {
            Picker("Group by", selection: Binding { ledger.groupBy ?? "" } set: { by in Task { await ledger.group(by: by == "" ? nil : by) } }) {
                Text("Day").tag("")
                ForEach(ledger.state.tags.isEmpty ? ["merchant", "category", "account"] : ["merchant", "category", "tag", "account"], id: \.self) { Text($0.capitalized).tag($0) }
            }
            .pickerStyle(.inline)
            Section("Show only") {
                if !ledger.state.tags.isEmpty {
                    Menu("Tag") {
                        ForEach(ledger.state.tags) { tag in Button(tag.name, systemImage: tag.symbol) { Task { await ledger.show(only: .init(name: tag.name, tag: tag.id)) } } }
                    }
                }
                Menu("Category") {
                    ForEach(ledger.groups) { group in Button(group.name) { Task { await ledger.show(only: .init(name: group.name, category: group.id)) } } }
                }
                if ledger.filter != nil { Button("Show all") { Task { await ledger.show(only: nil) } } }
            }
        }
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
            if ledger.filter != nil { Button("Remove the filter") { Task { await ledger.show(only: nil) } } }
            if ledger.onlyReview { Button("Show all payments") { Task { await ledger.show(onlyReview: false) } } }
        }
    }

    // MARK: A row's actions

    // The tags it doesn't have. A full swipe takes the first.
    private func tags(_ payment: Payment) -> some View {
        ForEach(payment.hasTag && payment.asks == nil ? ledger.state.tags.filter { $0.id != payment.tag } : []) { tag in
            Button(tag.name, systemImage: tag.symbol) { Task { await ledger.tag(payment, tag.id) } }.tint(tag.id == "partner" ? .teal : tag.id == "Private" ? .indigo : .blue)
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
        Button(payment.lines > 0 ? "Change split…" : "Split…", systemImage: "arrow.branch") { dialog = .split(payment) }.disabled(payment.isPayingBack || payment.toAccount != nil)
        Menu("Event", systemImage: "airplane") { EventChoices(ids: [payment.id], isIn: payment.event != nil, dialog: $dialog) }.disabled(payment.toAccount != nil)
        Button("Note and files…", systemImage: "paperclip") { opened = payment.id }
        RegularButton(payment: payment, dialog: $dialog)
        if payment.toAccount == nil, !payment.isPayingBack { Button("Make a rule from this…", systemImage: "arrow.triangle.branch") { ledger.open(.ruleFrom(payment: payment.id), on: .rules) } }
        Divider()
        if payment.isByHand {
            Button("Change…", systemImage: "pencil") { dialog = .change(payment) }
            Button("Delete", systemImage: "trash", role: .destructive) { Task { await ledger.delete(payment) } }
        } else {
            Button("Leave out", systemImage: "eye.slash") { Task { await ledger.leaveOut(payment) } }
        }
    }
}

/// Upright, the main button is within reach at the bottom.
struct BottomBar<Bar: View>: ViewModifier {
    let isShown: Bool
    @ViewBuilder let bar: () -> Bar

    func body(content: Content) -> some View {
        content.safeAreaBar(edge: .bottom) { if isShown { bar() } }
    }
}

/// What the menu bar and the keys do in Transactions.
private struct MenuRequests: ViewModifier {
    @Environment(Ledger.self) private var ledger
    let chosen: Set<String>
    @Binding var isPickingEvent: Bool
    @Binding var dialog: PaymentDialog?
    let run: (AppCommands.Request) -> KeyPress.Result
    let leaveOut: () -> KeyPress.Result

    func body(content: Content) -> some View {
        content
            .confirmationDialog("Add to event", isPresented: $isPickingEvent, titleVisibility: .visible) { EventChoices(ids: chosen, isIn: false, dialog: $dialog) }
            .onKeyPress(.return) { run(.category) }
            .onKeyPress(.delete) { leaveOut() }
            .onChange(of: chosen, initial: true) { ledger.selected = chosen }
            .onChange(of: ledger.requested, initial: true) {
                if let wanted = ledger.take([.add, .details, .category, .split, .event, .regular]) { _ = run(wanted) }
            }
    }
}

/// Pulling the list down syncs at once. Where the data is only on this device there is nothing to pull for.
private struct PullToSync: ViewModifier {
    let ledger: Ledger

    func body(content: Content) -> some View {
        if ledger.setup?.data.folder == nil { content } else { content.refreshable { await ledger.syncWhenAsked() } }
    }
}
