import SwiftUI

@main
struct OffworldApp: App {
    @State private var ledger = Ledger()

    init() {
        #if TRIAL
        SelfCheck.runIfAsked()
        #endif
    }

    var body: some Scene {
        WindowGroup {
            RootView().environment(ledger).tint(.accent).task { await ledger.start() }
                // A statement that another app or the Finder opens with this one.
                .onOpenURL { file in
                    guard file.isFileURL else { return }
                    Task {
                        while ledger.page == nil, ledger.error == nil { try? await Task.sleep(for: .milliseconds(50)) }
                        ledger.goTo = .importing
                        await ledger.add(statements: [file])
                    }
                }
                .handlesExternalEvents(preferring: ["*"], allowing: ["*"])
        }
        .commands {
            CommandGroup(after: .newItem) {
                Button("Import statements…") { (ledger.goTo, ledger.isChoosingFiles) = (.importing, true) }.keyboardShortcut("i")
            }
        }
        #if os(macOS)
        .defaultSize(width: 1280, height: 800)
        #endif
    }
}

enum Place: String, CaseIterable, Identifiable {
    case summary, transactions, importing, partner, search, history, events, regular, rules, categories, settings
    var id: String { rawValue }

    var symbol: String {
        switch self {
        case .summary: "chart.bar"
        case .transactions: "list.bullet"
        case .importing: "square.and.arrow.down"
        case .partner: "person.line.dotted.person"
        case .search: "magnifyingglass"
        case .history: "clock.arrow.circlepath"
        case .events: "airplane"
        case .regular: "repeat"
        case .rules: "arrow.triangle.branch"
        case .categories: "folder"
        case .settings: "gearshape"
        }
    }

    func title(partner: String?) -> String {
        switch self {
        case .importing: "Import"
        case .partner: "You and \(partner ?? "partner")"
        case .regular: "Regular payments"
        default: rawValue.capitalized
        }
    }
}

/// Which way the window is used: from about 1000 points on, the main button is in the toolbar and the details stand beside the list.
extension EnvironmentValues {
    @Entry var isWide = true
}

struct RootView: View {
    @Environment(Ledger.self) private var ledger
    @State private var place = Place.transactions
    @State private var isWide = true

    var body: some View {
        // Nothing before there is a month: a subtitle that comes later leaves the large title half under the toolbar.
        Group { if ledger.page == nil { ProgressView().frame(maxWidth: .infinity, maxHeight: .infinity) } else { tabs } }
            .environment(\.isWide, isWide)
            .onGeometryChange(for: Bool.self) { $0.size.width >= 1000 } action: { isWide = $0 }
            .onChange(of: ledger.goTo, initial: true) { if let next = ledger.goTo { (place, ledger.goTo) = (next, nil) } }
            .alert("Something went wrong", isPresented: Binding { ledger.error != nil } set: { if !$0 { ledger.error = nil } }) { Button("OK") {} } message: { Text(ledger.error ?? "") }
            #if TRIAL
            .task { await SelfCheck.open(ledger) { place = $0 } }
            #endif
    }

    private var tabs: some View {
        TabView(selection: $place) {
            tab(.summary) { SummaryPage() }
            tab(.transactions) { TransactionsPage(goToSummary: { place = .summary }) }.badge(ledger.state.toReview)
            tab(.importing) { ImportPage() }
            if ledger.state.partner != nil { tab(.partner) { ComingPage(place: .partner) } }
            Tab(value: Place.search, role: .search) { NavigationStack { ComingPage(place: .search) } }
            TabSection("Over time") {
                ForEach([Place.history, .events, .regular]) { later($0) }
            }
            .defaultVisibility(.hidden, for: .tabBar)
            TabSection("Manage") {
                ForEach([Place.rules, .categories, .settings]) { later($0) }
            }
            .defaultVisibility(.hidden, for: .tabBar)
        }
        .tabViewStyle(.sidebarAdaptable)
        #if !os(macOS)
        .defaultAdaptableTabBarPlacement(isWide ? .sidebar : .tabBar)
        #endif
    }

    private func tab(_ place: Place, @ViewBuilder page: @escaping () -> some View) -> some TabContent<Place> {
        Tab(place.title(partner: ledger.state.partner), systemImage: place.symbol, value: place) { NavigationStack { page() } }
    }

    private func later(_ place: Place) -> some TabContent<Place> { tab(place) { ComingPage(place: place) } }
}

struct ComingPage: View {
    @Environment(Ledger.self) private var ledger
    let place: Place

    var body: some View {
        ContentUnavailableView("Not here yet", systemImage: place.symbol, description: Text("This page comes in a later version."))
            .navigationTitle(place.title(partner: ledger.state.partner))
    }
}

/// The month and Undo, in the toolbar of every page that has a month.
struct LedgerToolbar: ToolbarContent {
    let ledger: Ledger
    let isWide: Bool
    @Binding var isChoosing: Bool

    #if os(macOS)
    private static let leading = ToolbarItemPlacement.navigation
    #else
    private static let leading = ToolbarItemPlacement.topBarLeading
    #endif

    var body: some ToolbarContent {
        // One item: upright there is so little room beside the tabs that its parts would go into the menu one by one.
        ToolbarItem(placement: Self.leading) {
            HStack(spacing: 0) {
                step(-1, "Previous month", "chevron.left", "[")
                Button(Words.month(ledger.month, short: !isWide)) { isChoosing = true }
                    .fontWeight(.semibold).foregroundStyle(Color.primary).lineLimit(1).fixedSize()
                    .popover(isPresented: $isChoosing) { MonthGrid(ledger: ledger) { isChoosing = false } }
                step(1, "Next month", "chevron.right", "]")
            }
            .buttonStyle(.borderless)
        }
        ToolbarItem(placement: .primaryAction) { UndoButton(ledger: ledger) }
    }

    private func step(_ by: Int, _ name: String, _ symbol: String, _ key: KeyEquivalent) -> some View {
        Button(name, systemImage: symbol) { if let next = ledger.neighbour(by) { Task { await ledger.show(month: next) } } }
            .labelStyle(.iconOnly).frame(width: 32, height: 36).contentShape(.rect)
            .keyboardShortcut(key).disabled(ledger.neighbour(by) == nil)
    }
}

struct UndoButton: View {
    let ledger: Ledger

    var body: some View {
        Button("Undo", systemImage: "arrow.uturn.backward") { Task { await ledger.undo() } }
            .keyboardShortcut("z")
            .disabled(ledger.state.undo == nil)
            .help(ledger.state.undo.map { "Undo: \($0)" } ?? "Undo")
    }
}

/// Before the first statement.
struct NoPaymentsYet: View {
    let ledger: Ledger

    var body: some View {
        ContentUnavailableView {
            Label("No payments yet", systemImage: "tray")
        } actions: {
            Button("Import statements") { ledger.goTo = .importing }
        }
    }
}

struct MonthGrid: View {
    let ledger: Ledger
    let done: () -> Void

    private var years: [String] { Array(Set(ledger.state.months.map { String($0.prefix(4)) })).sorted(by: >) }

    var body: some View {
        ScrollView {
            VStack(alignment: .leading, spacing: 12) {
                ForEach(years, id: \.self) { year in
                    Text(year).font(.headline)
                    LazyVGrid(columns: Array(repeating: GridItem(.flexible()), count: 4), spacing: 8) {
                        ForEach(1...12, id: \.self) { number in
                            let month = year + (number < 10 ? "-0" : "-") + String(number)
                            Button { Task { await ledger.show(month: month) }; done() } label: { Text(Words.monthName(month)).frame(maxWidth: .infinity, minHeight: 28) }
                                .buttonStyle(.bordered)
                                .tint(month == ledger.month ? .accent : .secondary)
                                .disabled(!ledger.state.months.contains(month))
                        }
                    }
                }
            }
            .padding(20)
        }
        .frame(minWidth: 340, minHeight: 220)
    }
}

/// Only the figures for now. The page of the design comes later.
struct SummaryPage: View {
    @Environment(Ledger.self) private var ledger
    @Environment(\.isWide) private var isWide
    @State private var isChoosing = false

    var body: some View {
        List {
            if let summary = ledger.summary, !ledger.state.months.isEmpty {
                Section {
                    line("Income", summary.income, signed: true)
                    line("Spending", summary.spending, signed: true)
                    line("Invested", summary.invested)
                    line("Net", summary.net, signed: true)
                }
                Section("Spending by category") {
                    ForEach(summary.categories) { line($0.name, $0.total) }
                }
            }
        }
        .overlay { if ledger.state.months.isEmpty { NoPaymentsYet(ledger: ledger) } }
        .background(Color.page, ignoresSafeAreaEdges: .all)
        .navigationTitle("Summary")
        .toolbar { LedgerToolbar(ledger: ledger, isWide: isWide, isChoosing: $isChoosing) }
    }

    private func line(_ name: String, _ amount: String, signed: Bool = false) -> some View {
        LabeledContent(name) { Text(Words.amount(amount, "EUR", signed: signed)).monospacedDigit() }
    }
}
