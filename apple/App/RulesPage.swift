import SwiftUI
import UniformTypeIdentifiers

/// What files payments by itself. The C# code (RulesPage.cs) says what each rule does.
struct RulesPage: View {
    enum Dialog: Identifiable {
        case new, rule(String), from(payment: String)
        var id: String { "\(self)" }
    }

    @Environment(Ledger.self) private var ledger
    @State private var answer: RulesAnswer?
    @State private var search = ""
    @State private var isOrdering = false
    @State private var dialog: Dialog?
    @State private var isImporting = false
    @State private var exported: [URL] = []
    @State private var says: String?

    private typealias Rule = RulesAnswer.Rule

    var body: some View {
        List {
            if let answer {
                if isOrdering {
                    Section {
                        ForEach(answer.rules) { ordered($0, answer) }.onMove { move(answer, $0, $1) }
                    }
                } else {
                    ForEach(sections(answer), id: \.self) { section in
                        Section(section.isEmpty ? "No category" : section) { ForEach(shown(answer).filter { $0.section == section }.sorted { ($0.rank, $0.number) < ($1.rank, $1.number) }) { line($0) } }
                    }
                    let tags = answer.tagRules.filter(fits)
                    if !tags.isEmpty {
                        Section { ForEach(tags) { line($0) } } header: { Text("Shared or private") } footer: { Text("Made in the Windows app. Here they can only be removed.") }
                    }
                }
            }
        }
        #if !os(macOS)
        .environment(\.editMode, .constant(isOrdering ? .active : .inactive))
        #endif
        .overlay {
            if let answer, answer.rules.isEmpty, answer.tagRules.isEmpty {
                ContentUnavailableView { Label("No rules yet", systemImage: Place.rules.symbol) } description: { Text("A rule files a merchant’s payments the same way each time.") } actions: { Button("New rule") { dialog = .new } }
            } else if !search.isEmpty, let answer, shown(answer).isEmpty { ContentUnavailableView.search(text: search) }
        }
        .navigationTitle("Rules")
        .navigationSubtitle(isOrdering ? "Payments are checked from the top. The first rule that fits decides." : "Most are added when you choose Make a rule in Transactions")
        .searchable(text: $search, placement: Self.field, prompt: "Find a merchant or category")
        .toolbar {
            ToolbarItem(placement: .primaryAction) { UndoButton(ledger: ledger) }
            if isOrdering {
                ToolbarSpacer(.fixed, placement: .primaryAction)
                ToolbarItem(placement: .primaryAction) { Button("Done") { withAnimation { isOrdering = false } }.buttonStyle(.glassProminent).tint(.mainButton).keyboardShortcut(.cancelAction) }
            } else {
                ToolbarItemGroup(placement: .primaryAction) {
                    Button("New rule", systemImage: "plus") { dialog = .new }
                    Menu("More", systemImage: "ellipsis") {
                        Button("Change the order", systemImage: "arrow.up.arrow.down") { search = ""; withAnimation { isOrdering = true } }.disabled((answer?.rules.count ?? 0) < 2)
                        Divider()
                        Button("Import rules…", systemImage: "square.and.arrow.down") { isImporting = true }
                        Button("Export rules…", systemImage: "square.and.arrow.up") { Task { exported = await ledger.exportRules() } }
                    }
                }
            }
        }
        .sheet(item: $dialog) { RuleEditor(opens: $0).presentationSizing(.form) }
        .sheet(isPresented: Binding { !exported.isEmpty } set: { if !$0 { exported = [] } }) { ExportedRules(files: exported).presentationSizing(.form) }
        .fileImporter(isPresented: $isImporting, allowedContentTypes: [.json], allowsMultipleSelection: true) { result in
            if case .success(let files) = result { Task { says = await ledger.importRules(files) } }
        }
        .alert("Rules imported", isPresented: Binding { says != nil } set: { if !$0 { says = nil } }) { Button("OK") {} } message: { Text(says ?? "") }
        .task(id: ledger.version) { answer = await ledger.rules() ?? answer }
        .onChange(of: ledger.opening, initial: true) { take() }
        #if TRIAL
        .task {
            if SelfCheck.has("--order") { isOrdering = true }
            if let name = SelfCheck.word(after: "--rule") { dialog = await ledger.rules()?.rules.first { $0.name == name }.map { .rule($0.id) } }
            if let name = SelfCheck.word(after: "--make") { await ledger.show(onlyReview: false); dialog = SelfCheck.payment("--make", ledger).map { .from(payment: $0) } ?? .new; _ = name }
        }
        #endif
    }

    #if os(macOS)
    private static let field = SearchFieldPlacement.toolbar
    #else
    private static let field = SearchFieldPlacement.navigationBarDrawer(displayMode: .always)
    #endif

    private func take() {
        switch ledger.opening {
        case .rule(let id): dialog = .rule(id)
        case .ruleFrom(let id): dialog = .from(payment: id)
        case .rules(let text): search = text
        default: return
        }
        ledger.opening = nil
    }

    private func fits(_ rule: Rule) -> Bool { search.isEmpty || rule.name.localizedStandardContains(search) || rule.category.localizedStandardContains(search) }
    private func shown(_ answer: RulesAnswer) -> [Rule] { answer.rules.filter(fits) }
    private func sections(_ answer: RulesAnswer) -> [String] {
        let all = Set(shown(answer).map(\.section))
        return ["Spending", "Income", "Investments", "Transfers", ""].filter(all.contains)
    }

    private func line(_ rule: Rule) -> some View {
        Button { dialog = .rule(rule.id) } label: {
            HStack(spacing: 14) {
                CategoryIcon(name: rule.icon).foregroundStyle(.secondary).frame(width: 26)
                words(rule)
                Spacer(minLength: 12)
                Text(used(rule)).foregroundStyle(.secondary).monospacedDigit()
                Chevron()
            }
            .contentShape(.rect)
        }
        .buttonStyle(.plain)
        .swipeActions { Button("Delete", systemImage: "trash", role: .destructive) { Task { await ledger.delete(rule: rule.id) } } }
        .contextMenu { Button("Delete", systemImage: "trash", role: .destructive) { Task { await ledger.delete(rule: rule.id) } } }
    }

    private func words(_ rule: Rule) -> some View {
        VStack(alignment: .leading, spacing: 2) {
            Text(rule.name).lineLimit(1)
            Text(([rule.category] + conditions(rule)).joined(separator: ", ")).font(.subheadline).foregroundStyle(.secondary).lineLimit(1)
        }
    }

    private func used(_ rule: Rule) -> String {
        switch rule.state {
        case "newer": "Needs a newer version"
        case "never": "Never used"
        case "unused": "Not used yet"
        default: Words.count(rule.payments, "payment", "payments")
        }
    }

    private func conditions(_ rule: Rule) -> [String] {
        let currency = ledger.currency
        var parts: [String] = []
        if let from = rule.from, let to = rule.to { parts.append(from == to ? Words.amount(from, currency) : "\(Words.amount(from, currency)) to \(Words.amount(to, currency))") }
        else if let from = rule.from { parts.append("from \(Words.amount(from, currency))") }
        else if let to = rule.to { parts.append("up to \(Words.amount(to, currency))") }
        if rule.direction == "in", rule.section != "Income" { parts.append("money in") }
        if let tag = rule.tag { parts.append(tag) }
        return parts
    }

    private func ordered(_ rule: Rule, _ answer: RulesAnswer) -> some View {
        let isNever = rule.state == "never"
        return HStack(alignment: .top, spacing: 12) {
            Text("\(rule.number)").monospacedDigit().foregroundStyle(.secondary).frame(width: 30, alignment: .trailing)
            CategoryIcon(name: rule.icon).foregroundStyle(isNever ? Color.decideText : .secondary).frame(width: 26)
            VStack(alignment: .leading, spacing: 6) {
                words(rule)
                if isNever, let above = rule.blockedBy {
                    Text("Never used: rule \(above) already catches these payments.").font(.subheadline).foregroundStyle(Color.decideText)
                    Button("Move above rule \(above)") {
                        var ids = answer.rules.map(\.id)
                        ids.remove(at: rule.number - 1)
                        ids.insert(rule.id, at: above - 1)
                        Task { await ledger.order(rules: ids) }
                    }
                    .buttonStyle(GuessStyle()).foregroundStyle(Color.accent)
                }
            }
            Spacer(minLength: 0)
        }
        .listRowBackground(isNever ? Color.decide : nil)
        // For whoever can't drag.
        .accessibilityActions {
            if rule.number > 1 { Button("Move up") { move(answer, [rule.number - 1], rule.number - 2) } }
            if rule.number < answer.rules.count { Button("Move down") { move(answer, [rule.number - 1], rule.number + 1) } }
        }
    }

    private func move(_ answer: RulesAnswer, _ from: IndexSet, _ to: Int) {
        var ids = answer.rules.map(\.id)
        ids.move(fromOffsets: from, toOffset: to)
        Task { await ledger.order(rules: ids) }
    }
}

/// The three files of the Windows app, to send or to keep.
private struct ExportedRules: View {
    let files: [URL]

    var body: some View {
        SheetFrame(title: "Export rules", cancel: "Done", action: nil, isReady: true, run: { true }) {
            Section {
                ForEach(files, id: \.self) { file in Label(file.lastPathComponent, systemImage: "doc.text") }
            } footer: { Text("Rules, tags and categories. The Windows app reads the same files.") }
            Section { ShareLink("Save or send…", items: files) }
        }
    }
}

struct RuleEditor: View {
    @Environment(\.dismiss) private var dismiss
    @Environment(Ledger.self) private var ledger
    let opens: RulesPage.Dialog

    @State private var form: RuleForm?
    @State private var match = "contains"
    @State private var name = ""
    @State private var direction = "out"
    @State private var from = ""
    @State private var to = ""
    @State private var category: CategoryChoice?
    @State private var tag = ""
    @State private var without: [String] = []
    @State private var moves = true
    @State private var tried: RuleTry?
    @State private var isShowing = false
    @FocusState private var isNaming: Bool

    private var isNew: Bool { form?.id == nil }
    private var canChange: Bool { form?.canSave != false }

    private var wish: RuleWish {
        RuleWish(id: form?.id, match: match, name: name, direction: direction == "" ? nil : direction, from: Words.typed(from).map { "\($0)" }, to: Words.typed(to).map { "\($0)" },
                 category: category?.id, tag: tag == "" ? nil : tag, without: without, moves: moves || tried?.canLeave != true)
    }

    private var isReady: Bool { canChange && tried != nil && tried?.problem == nil && (from.isEmpty || Words.typed(from) != nil) && (to.isEmpty || Words.typed(to) != nil) }

    var body: some View {
        SheetFrame(title: isNew ? "New rule" : "Rule", action: canChange ? "Save" : nil, isReady: isReady, run: { await ledger.save(wish) }) {
            if tried?.isAnyPayment == true {
                Section {
                    Label("Banks write this for any payment, also one to a friend. Filed here, it would leave your spending unnoticed. Add the name it goes to, or choose another category.", systemImage: "exclamationmark.triangle")
                        .foregroundStyle(Color.decideText).listRowBackground(Color.decide)
                }
            }
            if canChange { conditions; outcome; if category != nil { payments } } else {
                Section { Text(form?.others.first?.text ?? "This rule was made by a newer version of the app or is about tags. It can only be removed here.") }
            }
            if let id = form?.id {
                Section { Button("Delete rule", role: .destructive) { dismiss(); Task { await ledger.delete(rule: id) } } }
            }
        }
        .task { await fill() }
        .task(id: wish) {
            guard form != nil else { return }
            try? await Task.sleep(for: .milliseconds(200))
            guard !Task.isCancelled else { return }
            if let found = await ledger.tryOut(wish), !Task.isCancelled { tried = found }
        }
        .sheet(isPresented: $isShowing) { if let id = form?.id { PaymentListSheet(what: "rule \(id)", title: name) } }
    }

    private var conditions: some View {
        Section("When") {
            Picker("Merchant", selection: $match) {
                Text("Merchant is").tag("is")
                Text("Merchant contains").tag("contains")
                if form?.match == "starts" { Text("Starts with").tag("starts") }
            }
            .pickerStyle(.segmented).labelsHidden()
            LabeledContent("Name") {
                TextField("Name", text: $name, prompt: Text("Such as BAKERY")).labelsHidden().multilineTextAlignment(.trailing).focused($isNaming).autocorrectionDisabled()
            }
            Picker("Direction", selection: $direction) {
                Text("Money out").tag("out")
                Text("Money in").tag("in")
                Text("Either way").tag("")
            }
            LabeledContent("Amount from") { amount($from) }
            LabeledContent("Amount to") { amount($to) }
            ForEach((form?.others ?? []).filter { !without.contains($0.id) }) { other in
                HStack { Text(other.text); Spacer(); Button("Remove", systemImage: "minus.circle") { without.append(other.id) }.labelStyle(.iconOnly).buttonStyle(.borderless).foregroundStyle(.red) }
            }
        }
    }

    private func amount(_ text: Binding<String>) -> some View {
        TextField("Amount", text: text, prompt: Text("Any")).labelsHidden().multilineTextAlignment(.trailing).monospacedDigit()
            #if !os(macOS)
            .keyboardType(.decimalPad)
            #endif
    }

    private var outcome: some View {
        Section {
            LabeledContent("Category") { CategoryButton(payment: nil, choice: category) { category = $0 } }
            if let usual = tried?.usualTag {
                Picker("Tag", selection: $tag) {
                    Text("The usual one, \(usual)").tag("")
                    Text("Shared").tag("Shared")
                    Text("Private").tag("Private")
                }
            }
        } header: { Text("Then") } footer: { if !name.isEmpty, let problem = tried?.problem { Text(problem).foregroundStyle(.red) } }
    }

    @ViewBuilder private var payments: some View {
        if let tried, tried.problem == nil {
            Section {
                if let id = form?.id, tried.fits > 0 {
                    Button { isShowing = true } label: { HStack { Text(Words.count(tried.fits, "payment fits", "payments fit")).foregroundStyle(Color.primary); Spacer(); Chevron() } }.id(id)
                } else {
                    Text(tried.fits == 0 ? "None fits so far" : Words.count(tried.fits, "payment fits", "payments fit"))
                }
                if tried.taken > 0 {
                    Text(tried.taken == tried.fits ? "A rule above takes all of them: \(tried.takenBy ?? "")" : "\(tried.taken.formatted()) of them are taken by a rule above").foregroundStyle(Color.decideText)
                }
                if tried.toMove + tried.toRetag > 0 {
                    if tried.toMove == 0 {
                        Toggle(isOn: $moves) { VStack(alignment: .leading, spacing: 2) { Text("Change their tag too"); places(tried) } }
                    } else if tried.canLeave {
                        Toggle(isOn: $moves) { VStack(alignment: .leading, spacing: 2) { Text("Move them too"); places(tried) } }
                    } else {
                        VStack(alignment: .leading, spacing: 2) { Text(Words.count(tried.toMove, "payment moves here", "payments move here")); places(tried) }
                    }
                }
            } header: { Text("Payments you already have") } footer: {
                if tried.yours > 0 { Text("\(Words.count(tried.yours, "payment that you filed yourself stays", "payments that you filed yourself stay")) where \(tried.yours == 1 ? "it is" : "they are").") }
            }
        }
    }

    private func places(_ tried: RuleTry) -> some View {
        let moving = tried.moving.prefix(3).map { "\($0.count.formatted()) \($0.name.isEmpty ? "without a category" : "now in \($0.name)")" }
        return Text((moving + (tried.toRetag > 0 ? ["\(tried.toRetag.formatted()) with another tag"] : [])).joined(separator: ", ")).font(.subheadline).foregroundStyle(.secondary)
    }

    private func fill() async {
        guard form == nil else { return }
        switch opens {
        case .new:
            form = RuleForm(id: nil, direction: "out", from: nil, to: nil, tag: nil, match: "contains", name: "", category: nil, others: [], canSave: true)
            isNaming = true
        case .rule(let id): form = await ledger.rule(id)
        case .from(let payment): form = await ledger.rule(from: payment)
        }
        guard let form else { dismiss(); return }
        (match, name, direction, from, to, category, tag) = (form.match, form.name, form.direction ?? "", form.from ?? "", form.to ?? "", form.category, form.tag ?? "")
    }
}

extension Ledger {
    /// What amounts without a currency of their own are in.
    var currency: String { page?.days.first?.rows.first?.currency ?? "EUR" }

    func rules() async -> RulesAnswer? {
        var answer: RulesAnswer?
        await attempt { answer = try await Core.shared.ask(Question("rules"), as: RulesAnswer.self) }
        return answer
    }

    func rule(_ id: String) async -> RuleForm? {
        var form: RuleForm?
        await attempt { form = try await Core.shared.ask(Question("openRule", id: id), as: RuleForm.self) }
        return form
    }

    func rule(from payment: String) async -> RuleForm? {
        var form: RuleForm?
        await attempt { form = try await Core.shared.ask(Question("ruleFromPayment", id: payment), as: RuleForm.self) }
        return form
    }

    func tryOut(_ wish: RuleWish) async -> RuleTry? {
        var question = Question("tryRule")
        question.rule = wish
        return try? await Core.shared.ask(question, as: RuleTry.self)
    }

    func save(_ wish: RuleWish) async -> Bool {
        var question = Question("saveRule")
        question.rule = wish
        return await change(question)
    }

    func delete(rule id: String) async { await change(Question("deleteRule", id: id)) }
    func order(rules ids: [String]) async { await change(Question("orderRules", ids: ids)) }

    func exportRules() async -> [URL] {
        struct Answer: Decodable { let paths: [String] }
        var files: [URL] = []
        await attempt { files = try await Core.shared.ask(Question("exportRules", folder: Folders.rules.path), as: Answer.self).paths.map { URL(filePath: $0) } }
        return files
    }

    /// What came in, or nil when nothing did.
    func importRules(_ files: [URL]) async -> String? {
        let folder = Folders.rules.appending(path: UUID().uuidString)
        var says: String?
        // They are for the data that is open now, and not for what another device may put in its place meanwhile.
        let generation = await Core.shared.generation
        await attempt {
            // Side by side, as the C# code goes by the names of the files.
            try FileManager.default.createDirectory(at: folder, withIntermediateDirectories: true)
            let copies = await Folders.copy(files)
            var question = Question("importRules")
            question.generation = generation
            question.paths = try copies.map { copy in let place = folder.appending(path: copy.lastPathComponent); try FileManager.default.moveItem(at: copy, to: place); return place.path }
            let done = try await Core.shared.ask(question, as: RulesImported.self)
            let parts = [done.rules > 0 ? Words.count(done.rules, "rule", "rules") : nil, done.tagRules > 0 ? Words.count(done.tagRules, "rule about tags", "rules about tags") : nil, done.categories > 0 ? Words.count(done.categories, "new category", "new categories") : nil]
            says = ([parts.compactMap { $0 }.joined(separator: ", ") + ". They replace the ones that were here. Undo brings those back."] + done.problems).joined(separator: "\n")
            try await self.reload()
        }
        return says
    }
}
