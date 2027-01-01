import SwiftUI

@main
struct OffworldApp: App {
    @State private var ledger = Ledger()

    init() {
        SharedFolder.coordinate()
        #if TRIAL
        SelfCheck.runIfAsked()
        #endif
    }

    @Environment(\.scenePhase) private var scenePhase
    @State private var leftAt: Date?

    private func left(_ phase: ScenePhase) {
        #if !os(macOS)
        // Only where somebody would be asked. Otherwise whoever has the iPad can look anyway.
        if phase != .active, ledger.canLock { Cover.show() } else { Cover.hide() }
        #endif
        if phase == .background { leftAt = .now; Task { await SharedFolder.finish { await ledger.leave() } } }
        if phase == .active {
            ledger.isInFront = true
            let isLong = leftAt.map { Date.now.timeIntervalSince($0) >= Folders.patience } ?? false
            // Somebody comes back to the lock page. Only from another app: the question for the face leaves no such trace, so its end starts no other one.
            if leftAt != nil, case .locked = ledger.phase { ledger.mayAskForFace = true }
            leftAt = nil
            Task { if isLong { await ledger.lock() }; await ledger.syncIfOpen() }
        }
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
                .onChange(of: scenePhase) { left(scenePhase) }
                .handlesExternalEvents(preferring: ["*"], allowing: ["*"])
        }
        .commands {
            SidebarCommands()
            AppCommands(ledger: ledger)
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
    /// Room for a list and its page beside each other, also on an iPad that is held upright. Of the window, as a page that is covered by another isn't measured.
    @Entry var hasTwoColumns = true
}

struct RootView: View {
    @Environment(Ledger.self) private var ledger
    @State private var isWide = true
    @State private var hasTwoColumns = true
    @State private var asksAboutFolder = false

    var body: some View {
        // Nothing before there is a month: a subtitle that comes later leaves the large title half under the toolbar.
        Group {
            switch ledger.phase {
            case .locked(let way): LockedPage(way: way)
            case .setup: SetupPage()
            case .ready where ledger.page != nil: tabs
            default: ProgressView().frame(maxWidth: .infinity, maxHeight: .infinity)
            }
        }
            .environment(\.isWide, isWide)
            .environment(\.hasTwoColumns, hasTwoColumns)
            .onGeometryChange(for: Bool.self) { $0.size.width >= 800 } action: { hasTwoColumns = $0 }
            .onGeometryChange(for: Bool.self) { $0.size.width >= 1000 } action: { isWide = $0 }
            .onChange(of: ledger.goTo, initial: true) { if let next = ledger.goTo { (ledger.place, ledger.goTo) = (next, nil) } }
            .alert("Something went wrong", isPresented: Binding { ledger.error != nil && ledger.openSheets == 0 } set: { if !$0 { ledger.error = nil } }) { Button("OK") {} } message: { Text(ledger.error ?? "") }
            // Until that is answered nothing is sent and nothing comes, and only Settings would say so.
            .onChange(of: ledger.phase == .ready ? ledger.syncNeeds : nil, initial: true) { _, needs in asksAboutFolder = needs != nil && ledger.place != .settings }
            .alert("Sync is waiting for you", isPresented: $asksAboutFolder) {
                Button("Open Settings") { ledger.goTo = .settings }
                Button("Later", role: .cancel) {}
            } message: { Text(ledger.syncNeeds ?? "") }
            .alert(ledger.notice?.title ?? "", isPresented: Binding { ledger.notice != nil && ledger.phase == .ready } set: { if !$0 { ledger.notice = nil } }, presenting: ledger.notice) { notice in
                Button("OK", role: .cancel) {}
                if notice.hasSnapshots { Button("Show snapshots") { ledger.goTo = .settings } }
            } message: { Text($0.message) }
            .onChange(of: ledger.isYear) { Task { await ledger.showPeriod() } }
            #if TRIAL
            .task { await SelfCheck.open(ledger) { ledger.place = $0 } }
            #endif
    }

    private var tabs: some View {
        @Bindable var ledger = ledger
        return TabView(selection: $ledger.place) {
            tab(.summary) { SummaryPage() }
            tab(.transactions) { TransactionsPage(goToSummary: { ledger.place = .summary }) }.badge(ledger.state.toReview)
            tab(.importing) { ImportPage() }
            if ledger.state.partner != nil { tab(.partner) { PartnerPage() } }
            Tab(value: Place.search, role: .search) { NavigationStack { SearchPage() } }
            TabSection("Over time") {
                tab(.history) { HistoryPage() }
                tab(.events) { EventsPage() }
                tab(.regular) { RegularPage() }
            }
            .defaultVisibility(.hidden, for: .tabBar)
            TabSection("Manage") {
                tab(.rules) { RulesPage() }
                tab(.categories) { CategoriesPage() }
                tab(.settings) { SettingsPage() }
            }
            .defaultVisibility(.hidden, for: .tabBar)
        }
        .tabViewStyle(.sidebarAdaptable)
        #if os(macOS)
        // Wide enough for "Regular payments", which the system doesn't see to.
        .tabViewSidebarBottomBar { Color.clear.frame(width: 190, height: 1) }
        #else
        .defaultAdaptableTabBarPlacement(isWide ? .sidebar : .tabBar)
        #endif
    }

    private func tab(_ place: Place, @ViewBuilder page: @escaping () -> some View) -> some TabContent<Place> {
        Tab(place.title(partner: ledger.state.partner), systemImage: place.symbol, value: place) { NavigationStack { page() }.besidePages() }
    }

}

/// The month and Undo, in the toolbar of every page that has a month.
struct LedgerToolbar: ToolbarContent {
    let ledger: Ledger
    let isWide: Bool
    @Binding var isChoosing: Bool
    /// Whether the page can show a year too.
    var hasYear = false
    var hasMonth = true

    #if os(macOS)
    private static let leading = ToolbarItemPlacement.navigation
    #else
    private static let leading = ToolbarItemPlacement.topBarLeading
    #endif

    var body: some ToolbarContent {
        // One item: upright there is so little room beside the tabs that its parts would go into the menu one by one.
        if hasMonth { ToolbarItem(placement: Self.leading) { MonthControl(ledger: ledger, isWide: isWide, isChoosing: $isChoosing, hasYear: hasYear) } }
        ToolbarItem(placement: .primaryAction) { UndoButton(ledger: ledger) }
    }
}

struct MonthControl: View {
    let ledger: Ledger
    let isWide: Bool
    @Binding var isChoosing: Bool
    var hasYear = false

    var body: some View {
        HStack(spacing: 0) {
            step(-1, isYear ? "Previous year" : "Previous month", "chevron.left")
            Button(isYear ? ledger.period : Words.month(ledger.month, short: !isWide)) { isChoosing = true }
                .fontWeight(.semibold).foregroundStyle(Color.primary).lineLimit(1).fixedSize()
                .popover(isPresented: $isChoosing) { MonthGrid(ledger: ledger, hasYear: hasYear) { isChoosing = false } }
            step(1, isYear ? "Next year" : "Next month", "chevron.right")
        }
        .buttonStyle(.borderless)
    }

    private var isYear: Bool { hasYear && ledger.isYear }

    private func step(_ by: Int, _ name: String, _ symbol: String) -> some View {
        let next = isYear ? ledger.neighbour(year: by) : ledger.neighbour(by)
        return Button(name, systemImage: symbol) { if let next { Task { await ledger.show(month: next) } } }
            .labelStyle(.iconOnly).frame(width: 32, height: 36).contentShape(.rect)
            .disabled(next == nil)
    }
}

struct UndoButton: View {
    let ledger: Ledger

    var body: some View {
        Button("Undo", systemImage: "arrow.uturn.backward") { Task { await ledger.undo() } }
            .disabled(ledger.state.undo == nil)
            .help(ledger.state.undo.map { "Undo: \($0)" } ?? "Undo")
    }
}

/// A month between two others that has none.
struct NoStatement: View {
    let ledger: Ledger
    let period: String

    var body: some View {
        ContentUnavailableView {
            Label("No payments in \(Words.period(period))", systemImage: "tray")
        } description: {
            Text("There is no statement for it.")
        } actions: {
            Button("Import statements") { ledger.goTo = .importing }
        }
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
    @Bindable var ledger: Ledger
    var hasYear = false
    let done: () -> Void

    private var years: [String] { Array(Set(ledger.state.months.map { String($0.prefix(4)) })).sorted(by: >) }
    private var isYear: Bool { hasYear && ledger.isYear }

    var body: some View {
        ScrollView {
            VStack(alignment: .leading, spacing: 12) {
                if hasYear {
                    Picker("Show", selection: $ledger.isYear) {
                        Text("Month").tag(false)
                        Text("Year").tag(true)
                    }
                    .pickerStyle(.segmented).labelsHidden()
                }
                ForEach(isYear ? [] : years, id: \.self) { year in
                    Text(year).font(.headline)
                    LazyVGrid(columns: Array(repeating: GridItem(.flexible()), count: 4), spacing: 8) {
                        ForEach(1...12, id: \.self) { number in
                            let month = year + (number < 10 ? "-0" : "-") + String(number)
                            // One without a statement between two others can be looked at too.
                            choice(Words.monthName(month), month, isChosen: month == ledger.month)
                                .opacity(ledger.state.months.contains(month) ? 1 : 0.5)
                                .disabled(month < ledger.state.months.first ?? "" || month > ledger.state.months.last ?? "")
                        }
                    }
                }
                if isYear {
                    LazyVGrid(columns: Array(repeating: GridItem(.flexible()), count: 4), spacing: 8) {
                        ForEach(years, id: \.self) { year in
                            choice(year, nearest(in: year), isChosen: ledger.month.hasPrefix(year))
                        }
                    }
                }
            }
            .padding(20)
        }
        .frame(minWidth: 340, minHeight: hasYear ? 260 : 220)
    }

    private func choice(_ name: String, _ month: String, isChosen: Bool) -> some View {
        Button { Task { await ledger.show(month: month) }; done() } label: { Text(name).frame(maxWidth: .infinity, minHeight: 28) }
            .buttonStyle(.bordered).tint(isChosen ? .accent : .secondary)
    }

    private func nearest(in year: String) -> String {
        let months = ledger.state.months.filter { $0.hasPrefix(year) }
        return months.last { $0.suffix(2) <= ledger.month.suffix(2) } ?? months.first ?? ledger.month
    }
}
