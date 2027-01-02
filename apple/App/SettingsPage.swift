import SwiftUI

/// Six groups, each with a line that says how it is set. What each setting does is decided by the C# code (SettingsPage.cs and SetupPage.cs).
struct SettingsPage: View {
    enum Group: String, CaseIterable, Identifiable {
        case data, accounts, sorting, sharing, summary, help
        var id: String { rawValue }

        var name: String {
            switch self {
            case .data: "Data and lock"
            case .accounts: "Accounts and banks"
            case .sorting: "Sorting"
            case .sharing: "Sharing costs"
            case .summary: "Summary and investing"
            case .help: "Help and about"
            }
        }

        var symbol: String {
            switch self {
            case .data: "lock"
            case .accounts: "building.columns"
            case .sorting: "folder"
            case .sharing: "person.line.dotted.person"
            case .summary: "chart.bar"
            case .help: "questionmark.circle"
            }
        }
    }

    @Environment(Ledger.self) private var ledger
    @Environment(\.hasTwoColumns) private var hasTwo
    @Environment(\.isWide) private var isWide
    @State private var settings: Settings?
    /// Nil only in a narrow window, where the list is a page of its own.
    @State private var group: Group?

    var body: some View {
        SwiftUI.Group {
            if let settings {
                #if os(macOS)
                HStack(spacing: 0) { list(settings).frame(width: 340); Divider(); page(group ?? .data, settings) }
                #else
                list(settings).sidePanel(isPresented: .constant(hasTwo), list: isWide ? 340 : 290) { HStack(spacing: 0) { Divider(); page(group ?? .data, settings) } }
                #endif
            } else {
                ProgressView().frame(maxWidth: .infinity, maxHeight: .infinity)
            }
        }
        .background(Color.page, ignoresSafeAreaEdges: .all)
        .navigationTitle("Settings")
        .navigationDestination(item: Binding { hasTwo ? nil : group } set: { if !hasTwo { group = $0 } }) { group in
            if let settings { page(group, settings).background(Color.page, ignoresSafeAreaEdges: .all).navigationTitle(group.name).toolbar { undo } }
        }
        .toolbar { undo }
        .task(id: ledger.version) { settings = await ledger.read(Question("settings"), as: Settings.self) ?? settings }
        #if TRIAL
        .task { if let name = SelfCheck.word(after: "--settings") { group = Group(rawValue: name) } }
        #endif
    }

    private var undo: some ToolbarContent { ToolbarItem(placement: .primaryAction) { UndoButton(ledger: ledger) } }

    private func list(_ settings: Settings) -> some View {
        Form {
            Section {
                ForEach(Group.allCases) { one in
                    let isOpen = hasTwo && one == (group ?? .data)
                    Button { group = one } label: {
                        HStack(spacing: 14) {
                            Image(systemName: one.symbol).font(.title3).foregroundStyle(Color.accent).frame(width: 28).accessibilityHidden(true)
                            VStack(alignment: .leading, spacing: 2) {
                                Text(one.name).foregroundStyle(Color.primary)
                                Text(status(of: one, settings)).font(.subheadline).foregroundStyle(.secondary)
                            }
                            Spacer(minLength: 4)
                            if !hasTwo { Chevron() }
                        }
                        .padding(.vertical, 2).contentShape(.rect)
                    }
                    .buttonStyle(.plain).accessibilityAddTraits(isOpen ? .isSelected : [])
                    #if os(macOS)
                    .padding(6).background(isOpen ? Color.accent.opacity(0.18) : .clear, in: .rect(cornerRadius: 8))
                    #else
                    .listRowBackground(isOpen ? Color.accent.opacity(0.18) : nil)
                    #endif
                }
            }
        }
        .formStyle(.grouped).scrollContentBackground(.hidden)
    }

    @ViewBuilder private func page(_ group: Group, _ settings: Settings) -> some View {
        SwiftUI.Group {
            switch group {
            case .data: DataSettings()
            case .accounts: AccountSettings(settings: settings)
            case .sorting: SortingSettings(settings: settings)
            case .sharing: SharingSettings(settings: settings)
            case .summary: InvestingSettings(settings: settings)
            case .help: HelpSettings()
            }
        }
        .environment(\.settingsTitle, hasTwo ? group.name : nil)
        // Nothing of the group before is left in its boxes.
        .id(group)
    }

    private func status(of group: Group, _ settings: Settings) -> String {
        switch group {
        case .data:
            guard let data = ledger.setup?.data else { return "" }
            let lock = data.way == "face" || Folders.asksForOwner ? Keys.face ?? "Face ID" : data.isEncrypted ? "passphrase" : "no lock"
            return [ledger.isInOneDrive ? "OneDrive" : data.folder.map { URL(filePath: $0).lastPathComponent } ?? "Only on this \(Words.device)", data.isEncrypted ? "encrypted" : "not encrypted", lock].joined(separator: ", ")
        case .accounts: return "\(Words.count(settings.accounts.count, "account", "accounts")), \(Words.count(settings.banks.count + settings.formats.count, "bank", "banks"))"
        case .sorting: return "Your rules and past choices"
        case .sharing:
            guard settings.sharing.isOn else { return "Off, you budget alone" }
            guard let usual = settings.sharing.usual else { return "Your share isn’t set" }
            return "With \(settings.sharing.name), your share \(Settings.said(usual.mine).lowercased())"
        case .summary: return "\(settings.goal.isSet ? "Goal \(settings.goal.text)" : "No goal"), \(settings.facts.count) of \(Settings.allFacts.count) facts"
        case .help: return "Version \(HelpSettings.version)"
        }
    }
}

extension EnvironmentValues {
    @Entry var settingsTitle: String?
}

/// One group's page. What a group opens, such as a sheet, belongs on this and never on a Section: that hands it to each of its rows, and then none opens.
struct SettingsForm<Content: View>: View {
    @Environment(\.settingsTitle) private var title
    @ViewBuilder let content: () -> Content

    var body: some View {
        Form {
            if let title { Section {} header: { Text(title).font(.title3.bold()).foregroundStyle(Color.primary).textCase(nil).accessibilityAddTraits(.isHeader) } }
            content()
        }
        .formStyle(.grouped).scrollContentBackground(.hidden)
        .frame(maxWidth: 760).frame(maxWidth: .infinity)
    }
}

// MARK: - What the C# code answers

struct Settings: Decodable, Sendable {
    struct Account: Decodable, Identifiable, Sendable { let id, label, role: String; let roles: [String]; let categoryId, example: String? }
    struct Other: Decodable, Identifiable, Sendable { let id, label, example: String; let payments: Int }
    struct Named: Decodable, Identifiable, Sendable { let id, name: String }
    struct Rates: Decodable, Sendable { let currencies: [String]; let converted, without: Int; let latest: String?; let address: String }
    struct Step: Decodable, Identifiable, Hashable, Sendable { let id, mine, theirs: String; let from, first, last: String? }
    struct Kind: Decodable, Identifiable, Hashable, Sendable { let id, name, mine, theirs: String; let isUsual: Bool; let payments: Int; let steps: [Step] }
    struct Sharing: Decodable, Sendable {
        let isOn: Bool
        let partner: String
        let kinds: [Kind]
        let from: String?
        let owed, startsOn, payee: String
        let isPayeeSure: Bool
        var usual: Kind? { kinds.first(where: \.isUsual) }
        var name: String { partner.isEmpty ? "your partner" : partner }
    }
    struct Goal: Decodable, Sendable {
        let percent: Int?
        let amount, currency: String?
        var isSet: Bool { percent != nil || amount != nil }
        var text: String { percent.map { "\($0)% of income" } ?? amount.map { "\(Words.amount($0, currency ?? "EUR")) a month" } ?? "No goal" }
    }
    struct Outside: Decodable, Sendable { let month: String?; let amount, currency: String }

    let currency: String
    let accounts: [Account]
    let others: [Other]
    let leaves: [Named]
    let names, unusedNames, banks: [String]
    let formats: [Named]
    let rates: Rates?
    let splitsLikeBefore: Bool
    let sharing: Sharing
    let goal: Goal
    let outside: [Outside]
    let months, facts: [String]

    static let allFacts = [
        ("average", "Category above or below your 6-month average"), ("extreme", "Lowest or highest month for a category"), ("new", "New regular payments"),
        ("price", "Price changes of regular payments"), ("missing", "Regular payments that didn’t come, or are still expected"),
    ]

    static func said(_ share: String) -> String { share == "1/2" ? "Half" : share }
    /// "3/5, Maya 2/5".
    static func pair(_ mine: String, _ theirs: String, _ partner: String) -> String { mine == "1/2" ? "Half each" : "\(mine), \(partner) \(theirs)" }
}

struct ShareWish: Encodable, Hashable, Sendable {
    let `do`, kind: String
    var step, from, mine: String?
}

struct ShareTry: Decodable, Sendable {
    let why, mine, theirs, then: String?
    let payments, joint: Int
    let before, after: String
}

extension Ledger {
    /// Of the settings that need a word or two only.
    func set(_ what: String, id: String? = nil, name: String? = nil, yes: Bool? = nil, category: String? = nil) async {
        var question = Question(what, id: id, category: category, yes: yes)
        question.name = name
        await change(question)
    }

    func tryOut(_ wish: ShareWish) async -> ShareTry? {
        var question = Question("tryShare")
        question.share = wish
        return try? await Core.shared.ask(question, as: ShareTry.self)
    }

    func save(_ wish: ShareWish) async -> Bool {
        var question = Question("saveShare")
        question.share = wish
        return await change(question)
    }
}

// MARK: - Accounts and banks

private struct AccountSettings: View {
    @Environment(Ledger.self) private var ledger
    @State private var typed = ""
    @State private var isAdding = false
    @State private var isShowingRates = false
    @FocusState private var isNaming: Bool
    let settings: Settings

    /// The one the user sees as theirs stays first, though the data has them in no order.
    private var name: String { settings.names.max { $0.count < $1.count } ?? "" }

    var body: some View {
        SettingsForm {
            Section {
                ForEach(settings.accounts) { account(_: $0) }
                if settings.accounts.isEmpty { Text("They are listed here once you import a statement.").foregroundStyle(.secondary) }
                if !settings.others.isEmpty {
                    Menu("Add an account for investing…") {
                        ForEach(settings.others) { other in
                            Button { Task { await ledger.set("setInvesting", id: other.id) } } label: { Text(other.label); Text("“\(other.example)”, \(Words.count(other.payments, "payment", "payments"))") }
                        }
                    }
                }
            } header: { Text("Your accounts") } footer: {
                Text("\(settings.sharing.kinds.isEmpty ? "" : "Joint: shared costs paid from it don’t make anyone owe anything. ")For investing: money you put in counts as invested, not as a transfer.")
            }
            Section {
                LabeledContent("Name") {
                    TextField("Name", text: $typed, prompt: Text("First and last name")).labelsHidden().multilineTextAlignment(.trailing).autocorrectionDisabled().focused($isNaming).onSubmit(save)
                }
                ForEach(settings.names.filter { $0 != name }, id: \.self) { other in
                    LabeledContent("Also written") {
                        HStack { Text(other); Button("Remove \(other)", systemImage: "minus.circle") { change(settings.names.filter { $0 != other }) }.labelStyle(.iconOnly).buttonStyle(.borderless) }
                    }
                }
                if !settings.names.isEmpty { Button("Add another spelling…") { isAdding = true } }
            } header: { Text("Your name on bank statements") } footer: {
                Text(settings.unusedNames.isEmpty ? "A payment to or from this name is a transfer between your own accounts."
                    : "Not used yet: \(settings.unusedNames.joined(separator: ", ")). Type both your first and last name, as one alone can be somebody else’s.")
            }
            Section {
                LabeledContent(settings.banks.formatted(.list(type: .and)), value: "Built in")
                ForEach(settings.formats) { format in
                    LabeledContent(format.name) { Button("Remove") { Task { await ledger.set("deleteFormat", id: format.id) } }.buttonStyle(.borderless) }
                }
                Button("Set up another bank…") { ledger.open(.bank, on: .importing) }
            } header: { Text("Banks") } footer: {
                Text("Standard XML files of any other bank work as they are." + (settings.formats.isEmpty ? "" : " Payments that are imported stay when a format is removed.") + (settings.rates == nil ? " Exchange rates show here once there is another currency." : ""))
            }
            if let rates = settings.rates {
                Section("Other currencies") {
                    Button { isShowingRates = true } label: {
                        HStack {
                            VStack(alignment: .leading, spacing: 2) {
                                Text("Exchange rates").foregroundStyle(Color.primary)
                                Text(rates.currencies.joined(separator: ", ") + (rates.without > 0 ? ", \(Words.count(rates.without, "payment", "payments")) not in your totals yet" : rates.latest.map { ", rates up to \(Words.longDay($0))" } ?? ""))
                                    .font(.subheadline).foregroundStyle(rates.without > 0 ? Color.decideText : .secondary)
                            }
                            Spacer()
                            Chevron()
                        }
                        .contentShape(.rect)
                    }
                    .buttonStyle(.plain)
                }
            }
        }
        .onAppear { typed = name }
        .onChange(of: name) { if !isNaming { typed = name } }
        .onChange(of: isNaming) { if !isNaming { save() } }
        .sheet(isPresented: $isShowingRates) { if let rates = settings.rates { RatesSheet(first: rates) } }
        .sheet(isPresented: $isAdding) { SpellingSheet { change(settings.names + [$0]) } }
    }

    @ViewBuilder private func account(_ account: Settings.Account) -> some View {
        Picker(selection: Binding { account.role } set: { role in Task { await ledger.set("setRole", id: account.id, name: role) } }) {
            ForEach(account.roles, id: \.self) { Text(said($0)).tag($0) }
        } label: {
            Text(account.label)
            if let example = account.example, !example.isEmpty { Text("“\(example)”") }
        }
        if let category = account.categoryId, !settings.leaves.isEmpty {
            Picker("Money you put in counts under", selection: Binding { category } set: { leaf in Task { await ledger.set("setInvesting", id: account.id, category: leaf) } }) {
                if !settings.leaves.contains(where: { $0.id == category }) { Text("Choose a category").tag(category) }
                ForEach(settings.leaves) { Text($0.name).tag($0.id) }
            }
            .padding(.leading, 20)
        }
    }

    private func said(_ role: String) -> String {
        switch role {
        case "joint": "Joint with \(settings.sharing.name)"
        case "investing": "For investing"
        case "none": "Not for investing"
        default: "Mine"
        }
    }

    private func save() {
        let name = typed.trimmingCharacters(in: .whitespaces)
        if name != self.name { change([name] + settings.names.filter { $0 != self.name }) }
    }

    private func change(_ names: [String]) {
        var question = Question("changeNames", ids: settings.names)
        question.names = names
        Task { await ledger.change(question) }
    }
}

private struct SpellingSheet: View {
    @State private var name = ""
    let add: (String) -> Void

    var body: some View {
        // Two words at least, as one alone can be somebody else's.
        SheetFrame(title: "Another spelling", action: "Add", isReady: name.split(separator: " ").count > 1, run: { add(name); return true }) {
            Section {
                TextField("Name", text: $name, prompt: Text("As the other bank writes it")).labelsHidden().autocorrectionDisabled()
            } footer: { Text("Type both your first and last name, as one alone can be somebody else’s.") }
        }
    }
}

/// The app goes online only when the user presses Download, for a file that is the same for everybody.
private struct RatesSheet: View {
    @Environment(Ledger.self) private var ledger
    @State private var rates: Settings.Rates?
    @State private var used: Used?
    @State private var problem = ""
    @State private var isLoading = false
    @State private var isChoosing = false
    @State private var isCopied = false
    let first: Settings.Rates

    struct Used: Decodable, Sendable { let counted, left: Int; let currencies: [String]; let last: String? }
    private var now: Settings.Rates { rates ?? first }

    var body: some View {
        SheetFrame(title: "Exchange rates", cancel: "Done", action: nil, isReady: true, run: { true }) {
            Section {
                if now.without > 0 {
                    AskRow(text: "\(Words.count(now.without, "payment isn’t", "payments aren’t")) in your totals yet", detail: why) {}.listRowInsets(EdgeInsets())
                } else {
                    Label { Text("All payments are in your totals"); if let latest = now.latest { Text("With the rates up to \(Words.longDay(latest))") } } icon: { Image(systemName: "checkmark").foregroundStyle(Color.accent) }
                }
            }
            Section {
                if isLoading { HStack(spacing: 10) { ProgressView().controlSize(.small); Text("Downloading…").foregroundStyle(.secondary) } } else { Button(now.without > 0 ? "Download" : "Download again") { Task { await download() } } }
                Button("Choose a file…") { isChoosing = true }.disabled(isLoading)
                if !problem.isEmpty { Text(problem).foregroundStyle(Color.decideText) }
            } header: { Text("Rates") } footer: {
                Text("The rates are a public file of the European Central Bank, about 0.6 MB. The app downloads it only when you press Download, and nothing about you or your payments is sent.")
            }
            Section {
                HStack {
                    Text(now.address).font(.callout).textSelection(.enabled)
                    Spacer()
                    Button(isCopied ? "Copied" : "Copy") { copy(now.address); isCopied = true }.buttonStyle(.borderless)
                }
            } header: { Text("Address of the file") } footer: { Text("To download it yourself, open this address in a browser. Then choose the file here.") }
        }
        .fileImporter(isPresented: $isChoosing, allowedContentTypes: [.zip, .commaSeparatedText]) { result in
            guard case .success(let file) = result else { return }
            Task { if let copy = await Folders.copy([file]).first { await use(copy) } }
        }
    }

    private var why: String {
        guard let used, used.left > 0 else { return "In \(now.currencies.formatted(.list(type: .and))). With exchange rates each counts at the rate of its own day." }
        return used.last.map { "The file has rates up to \(Words.longDay($0))." } ?? "The European Central Bank has no rate for \(used.currencies.formatted(.list(type: .and))) on \(used.left == 1 ? "that day" : "those days")."
    }

    private func download() async {
        guard let address = URL(string: now.address) else { return }
        (isLoading, problem) = (true, "")
        defer { isLoading = false }
        do {
            // Keeps nothing, and says nothing but what it asks for.
            let session = URLSession(configuration: .ephemeral)
            let (file, answer) = try await session.download(from: address)
            guard (answer as? HTTPURLResponse)?.statusCode == 200 else { throw URLError(.badServerResponse) }
            let copy = Folders.place(for: address.lastPathComponent)
            try FileManager.default.moveItem(at: file, to: copy)
            await use(copy)
        } catch {
            problem = "The download didn’t work. Check the connection, or choose the file yourself."
        }
    }

    private func use(_ file: URL) async {
        problem = ""
        var question = Question("useRates")
        question.path = file.path
        do {
            used = try await Core.shared.ask(question, as: Used.self)
            rates = try await Core.shared.ask(Question("settings"), as: Settings.self).rates
            try await ledger.reload()
        } catch { problem = error.localizedDescription }
    }

    private func copy(_ text: String) {
        #if os(macOS)
        NSPasteboard.general.clearContents()
        NSPasteboard.general.setString(text, forType: .string)
        #else
        UIPasteboard.general.string = text
        #endif
    }
}

// MARK: - Sorting

private struct SortingSettings: View {
    @Environment(Ledger.self) private var ledger
    @State private var isMeasuring = false
    let settings: Settings

    var body: some View {
        SettingsForm {
            Section {
                Toggle(isOn: Binding { settings.splitsLikeBefore } set: { isOn in Task { await ledger.set("splitLikeBefore", yes: isOn) } }) {
                    Text("Split like before")
                    Text("When the merchant and the amount are the same as a payment you split")
                }
            } footer: { Text("Your rules and past choices sort payments. All of it happens on this \(Words.device), and your payments aren’t sent anywhere.") }
            Section {
                Toggle(isOn: Binding { ledger.suggester.isOn } set: { ledger.suggester.isOn = $0; ledger.suggester.start(ledger) }) {
                    Text("Suggest categories with Apple Intelligence")
                    Text(AppleModel.whyNot ?? "For payments that your rules and past choices don’t cover")
                }
                if ledger.suggester.isOn, AppleModel.whyNot == nil {
                    if ledger.suggester.left > 0 {
                        LabeledContent("Looking at \(Words.count(ledger.suggester.left, "merchant", "merchants"))") { ProgressView().controlSize(.small) }
                    } else {
                        Button("Look again at payments without a category") { Task { await ledger.suggester.askAgain(ledger) } }
                    }
                    #if TRIAL
                    // A sheet, as this stands beside the page that could open another one (`sidePanel`).
                    Button("Test the suggestions…") { isMeasuring = true }
                        .sheet(isPresented: $isMeasuring) {
                            NavigationStack { MeasurePage().toolbar { ToolbarItem(placement: .confirmationAction) { Button("Done") { isMeasuring = false } } } }.presentationSizing(.page)
                        }
                    #endif
                }
            } footer: { Text(ledger.suggester.problem ?? "The model is part of this \(Words.device), so nothing is downloaded or sent. You confirm each suggestion, or choose another category.") }
        }
    }
}

// MARK: - Summary and investing

private struct InvestingSettings: View {
    enum Dialog: String, Identifiable { case goal, outside; var id: String { rawValue } }

    @Environment(Ledger.self) private var ledger
    @State private var dialog: Dialog?
    let settings: Settings

    private static let shares = [5, 10, 15, 20]
    private var outside: Settings.Outside? { settings.outside.last }

    var body: some View {
        SettingsForm {
            Section {
                Menu {
                    choice("No goal", isChosen: !settings.goal.isSet) { set(nil) }
                    ForEach(Self.shares, id: \.self) { share in choice("\(share)% of income", isChosen: settings.goal.percent == share) { set(share) } }
                    if settings.goal.isSet, !Self.shares.contains(settings.goal.percent ?? 0) { choice(settings.goal.text, isChosen: true) {} }
                    Divider()
                    Button("Another amount…") { dialog = .goal }
                } label: { ValueLabel(name: "Goal each month", value: settings.goal.text, symbol: "chevron.up.chevron.down") }
                .buttonStyle(.plain)
                Button { dialog = .outside } label: {
                    ValueLabel(name: "Invested outside your accounts", value: outside.map { "\(Words.amount($0.amount, $0.currency))\($0.month.map { " from \(Words.month($0))" } ?? "")" } ?? "", symbol: "chevron.right")
                }
                .buttonStyle(.plain)
            } header: { Text("Investing") } footer: {
                Text(outside.map { Words.number($0.amount) != 0 && $0.currency != settings.currency } == true ? "It isn’t counted, as your totals are in \(settings.currency)." : "A fixed amount each month that no statement shows, such as pension taken from your salary.")
            }
            Section {
                ForEach(Settings.allFacts, id: \.0) { fact in
                    Toggle(fact.1, isOn: Binding { settings.facts.contains(fact.0) } set: { isOn in Task { await ledger.set("setFact", name: fact.0, yes: isOn) } })
                }
            } header: { Text("Noticed this month") } footer: { Text("At most four facts show on Summary.") }
        }
        .sheet(item: $dialog) { which in
            switch which {
            case .goal: GoalSheet(goal: settings.goal, currency: settings.currency)
            case .outside: OutsideSheet(settings: settings)
            }
        }
    }

    private func choice(_ name: String, isChosen: Bool, choose: @escaping () -> Void) -> some View {
        Button(action: choose) { if isChosen { Label(name, systemImage: "checkmark") } else { Text(name) } }
    }

    private func set(_ percent: Int?) {
        var question = Question("setGoal")
        question.percent = percent
        Task { await ledger.change(question) }
    }
}

/// A row that opens something, with what is set now.
struct ValueLabel: View {
    let name, value, symbol: String

    var body: some View {
        HStack(spacing: 8) {
            Text(name).foregroundStyle(Color.primary)
            Spacer(minLength: 12)
            Text(value).foregroundStyle(.secondary).multilineTextAlignment(.trailing).monospacedDigit()
            Image(systemName: symbol).font(.footnote.weight(.semibold)).foregroundStyle(.tertiary).accessibilityHidden(true)
        }
        .frame(maxWidth: .infinity).contentShape(.rect)
    }
}

private struct GoalSheet: View {
    @Environment(Ledger.self) private var ledger
    @State private var amount = ""
    let goal: Settings.Goal
    let currency: String

    var body: some View {
        SheetFrame(title: "Another amount", action: "Save", isReady: (Words.typed(amount) ?? 0) > 0, run: { await save() }) {
            Section { LabeledContent("Each month, in \(currency)") { AmountField(text: $amount) } }
        }
        .onAppear { if goal.currency == currency { amount = goal.amount ?? "" } }
    }

    private func save() async -> Bool {
        guard let typed = Words.typed(amount) else { return false }
        var question = Question("setGoal")
        question.owed = "\(typed)"
        return await ledger.change(question)
    }
}

private struct OutsideSheet: View {
    @Environment(Ledger.self) private var ledger
    @State private var amount = ""
    @State private var month = ""
    let settings: Settings

    private var last: Settings.Outside? { settings.outside.last }
    private var hasOne: Bool { settings.outside.contains { Words.number($0.amount) != 0 } }
    private var typed: Decimal? { amount.trimmingCharacters(in: .whitespaces).isEmpty ? 0 : Words.typed(amount) }

    var body: some View {
        SheetFrame(title: "Invested outside your accounts", action: "Save", isReady: typed != nil && (hasOne || typed! > 0), run: { await save() }) {
            Section {
                LabeledContent("Each month, in \(settings.currency)") { AmountField(text: $amount) }
                Picker("Counts from", selection: $month) {
                    Text("Every month").tag("")
                    ForEach(settings.months, id: \.self) { Text(Words.month($0)).tag($0) }
                }
            } footer: {
                Text("\(before) It counts toward your goal and in what you invested on Summary. Income, spending and what is left over stay as your statements have them.")
            }
        }
        .onAppear {
            if let last, Words.number(last.amount) != 0, last.currency == settings.currency { amount = last.amount }
            month = hasOne ? last?.month ?? "" : ""
        }
    }

    private var before: String {
        if month.isEmpty { return hasOne ? "Replaces what you entered before, for every month. If the amount changed, choose the month it did." : "Such as pension taken from your salary." }
        guard hasOne else { return "Months before that count nothing." }
        return month <= last?.month ?? "" ? "Replaces what you entered before, from \(Words.month(month)) on." : "Months before that keep what you entered before."
    }

    private func save() async -> Bool {
        guard let typed else { return false }
        var question = Question("setOutside", month: month.isEmpty ? nil : month)
        question.owed = "\(typed)"
        return await ledger.change(question)
    }
}

// MARK: - Help and about

private struct HelpSettings: View {
    enum Dialog: String, Identifiable { case report, export; var id: String { rawValue } }

    @Environment(Ledger.self) private var ledger
    @State private var dialog: Dialog?

    static let version = Bundle.main.infoDictionary?["CFBundleShortVersionString"] as? String ?? "1.0"

    var body: some View {
        SettingsForm {
            Section {
                Button("Report a problem…") { dialog = .report }
                Button("How to export from your bank") { dialog = .export }
            }
            Section { LabeledContent("Version", value: Self.version) } footer: {
                Text("No account and no tracking. Your data stays on your devices\(ledger.setup?.data.folder == nil ? "" : ledger.isInOneDrive ? " and in your OneDrive" : " and in the folder you chose").")
            }
        }
        .sheet(item: $dialog) { which in
            switch which {
            case .report: ReportSheet()
            case .export: ExportHelp()
            }
        }
        #if TRIAL
        .onAppear { if SelfCheck.has("--report") { dialog = .report } }
        #endif
    }
}

private struct ExportHelp: View {
    @Environment(Ledger.self) private var ledger

    var body: some View {
        SheetFrame(title: "How to export from your bank", cancel: "Done", action: nil, isReady: true, run: { true }) {
            Section {
                ForEach(ledger.banks) { bank in
                    VStack(alignment: .leading, spacing: 2) { Text(bank.name); Text("\(bank.export), \(bank.format)").font(.subheadline).foregroundStyle(.secondary) }.accessibilityElement(children: .combine)
                }
            } footer: { Text("Another bank works too. XML statements are read as they are. For a CSV file you show once which column is which.") }
        }
    }
}

/// The user sends it from their own mail. The app sends nothing.
private struct ReportSheet: View {
    @Environment(\.openURL) private var openURL
    @Environment(Ledger.self) private var ledger
    @State private var text = ""
    @State private var hasDetails = true
    @State private var details = ""

    private static let address = "offworldbudget@outlook.com"

    var body: some View {
        SheetFrame(title: "Report a problem", action: "Open Mail", isReady: !text.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty, run: { await send() }) {
            Section { TextField("What happened", text: $text, prompt: Text("What happened, and what did you expect?"), axis: .vertical).labelsHidden().lineLimit(5...12) }
            Section {
                Toggle(isOn: $hasDetails) { Text("Add technical details"); Text("App version, \(Words.device) model, the last error") }
                if hasDetails { Text(details).font(.footnote.monospaced()).foregroundStyle(.secondary).textSelection(.enabled) }
            } footer: { Text("No payments, names or amounts. You see the whole message in Mail before you send it, to \(Self.address).") }
        }
        .task { details = await Self.details() }
    }

    private static func details() async -> String {
        let system = ProcessInfo.processInfo.operatingSystemVersion
        return ["Offworld Budget \(HelpSettings.version)", "\(model), \(Words.device == "Mac" ? "macOS" : "iPadOS") \(system.majorVersion).\(system.minorVersion)", await Core.shared.lastProblem ?? "No error since the app was opened"].joined(separator: "\n")
    }

    /// Such as "iPad14,3".
    private static var model: String {
        #if os(macOS)
        let name = "hw.model"
        #else
        let name = "hw.machine"
        #endif
        var size = 0
        guard sysctlbyname(name, nil, &size, nil, 0) == 0, size > 1 else { return Words.device }
        var bytes = [UInt8](repeating: 0, count: size)
        guard sysctlbyname(name, &bytes, &size, nil, 0) == 0 else { return Words.device }
        return String(decoding: bytes.prefix { $0 != 0 }, as: UTF8.self)
    }

    private func send() async -> Bool {
        var mail = URLComponents()
        (mail.scheme, mail.path) = ("mailto", Self.address)
        mail.queryItems = [URLQueryItem(name: "subject", value: "Offworld Budget: a problem"), URLQueryItem(name: "body", value: hasDetails ? "\(text)\n\n\(details)" : text)]
        guard let link = mail.url else { return false }
        let isOpen = await withCheckedContinuation { done in openURL(link) { done.resume(returning: $0) } }
        if !isOpen { ledger.error = "No mail app opened. You can write to \(Self.address) yourself." }
        return isOpen
    }
}
