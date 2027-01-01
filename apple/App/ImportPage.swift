import SwiftUI
import UniformTypeIdentifiers

/// Adding statements, and what became of each file. What counts as imported and what doesn't is decided by the C# code.
struct ImportPage: View {
    @Environment(Ledger.self) private var ledger
    @Environment(\.isWide) private var isWide
    @State private var dropping: Int?
    @State private var rowsOf: StatementFile?
    @State private var settingUp: StatementFile?
    @State private var naming: StatementFile?
    @State private var name = ""
    /// The next file is of a bank to set up.
    @State private var isForBank = false

    #if os(macOS)
    private static let device = "Mac"
    #else
    private static let device = "iPad"
    #endif

    private var imports: Imports { ledger.imports }
    private var hasImported: Bool { imports.files.contains { $0.isIn } }

    var body: some View {
        @Bindable var ledger = ledger
        Form {
            if imports.files.isEmpty || dropping != nil { Section { dropCard } }
            if ledger.reading > 0 || hasImported { Section { progress } }
            if imports.files.isEmpty {
                BankSection(setUp: setUpBank)
            } else {
                Section("Files") {
                    ForEach(imports.files) { file in
                        FileRow(file: file, showRows: { rowsOf = file }, setUp: { settingUp = file }, nameAccount: { naming = file })
                    }
                }
                Section {
                    NavigationLink { BanksPage(setUp: setUpBank) } label: { Label("What to export from each bank", systemImage: "building.columns") }
                }
            }
        }
        .formStyle(.grouped)
        .background(Color.page, ignoresSafeAreaEdges: .all)
        .navigationTitle("Import")
        .navigationSubtitle(subtitle)
        .toolbar {
            ToolbarItemGroup(placement: .primaryAction) {
                UndoButton(ledger: ledger)
                if !imports.files.isEmpty { Button("Add statements", systemImage: "plus") { ledger.isChoosingFiles = true } }
            }
            if isWide, hasImported {
                ToolbarSpacer(.fixed, placement: .primaryAction)
                ToolbarItem(placement: .primaryAction) { mainButton }
            }
        }
        .modifier(BottomBar(isShown: !isWide && hasImported) { HStack { Spacer(); mainButton.controlSize(.large) }.padding(.horizontal, 20).padding(.bottom, 8) })
        .onDrop(of: [.fileURL, .data], delegate: StatementDrop(count: $dropping) { copies in Task { await ledger.add(copies: copies) } })
        .fileImporter(isPresented: $ledger.isChoosingFiles, allowedContentTypes: [.commaSeparatedText, .tabSeparatedText, .xml, .plainText], allowsMultipleSelection: true) { result in
            let isForBank = isForBank
            self.isForBank = false
            switch result {
            case .success(let files): Task { await add(files, isForBank: isForBank) }
            case .failure(let error): ledger.error = error.localizedDescription
            }
        } onCancellation: { isForBank = false }
        .onChange(of: ledger.opening, initial: true) {
            guard ledger.opening == .bank else { return }
            ledger.opening = nil
            setUpBank()
        }
        .sheet(item: $rowsOf) { RowsSheet(file: $0) }
        .sheet(item: $settingUp) { BankSheet(file: $0) }
        .alert("Which account is it?", isPresented: Binding { naming != nil } set: { if !$0 { naming = nil } }, presenting: naming) { file in
            TextField("Name", text: $name)
            Button("Cancel", role: .cancel) { name = "" }
            Button("Import") {
                let typed = name
                name = ""
                Task { await ledger.set(account: typed, of: file) }
            }
            .keyboardShortcut(.defaultAction)
        } message: { Text("Give it the same name each time, such as “\($0.bank) savings”.") }
        #if TRIAL
        .task {
            if SelfCheck.has("--drop") { dropping = 2 }
            if SelfCheck.has("--import"), imports.files.isEmpty { await SelfCheck.addStatements(to: ledger) }
            try? await Task.sleep(for: .seconds(1))
            rowsOf = imports.files.first { $0.name == SelfCheck.word(after: "--rows") }
            settingUp = imports.files.first { $0.name == SelfCheck.word(after: "--bank") }
        }
        #endif
    }

    private func add(_ files: [URL], isForBank: Bool) async {
        await ledger.add(statements: files)
        if isForBank { settingUp = imports.files.last { file in file.state == "unknown" && files.contains { $0.lastPathComponent == file.name } } }
    }

    private func setUpBank() { (isForBank, ledger.isChoosingFiles) = (true, true) }

    // MARK: Above the files

    private var subtitle: String {
        imports.files.isEmpty ? "Your statements are read on this \(Self.device). No bank login, no account with us."
            : "\(Words.count(imports.files.count, "file", "files")), added today at \(ledger.addedAt.formatted(date: .omitted, time: .shortened))"
    }

    private var dropCard: some View {
        VStack(spacing: 8) {
            Image(systemName: "square.and.arrow.down").font(.largeTitle).foregroundStyle(Color.accent)
            if let dropping {
                Text("Drop to import \(Words.count(dropping, "file", "files"))").font(.headline)
                Text("CSV and XML files from your bank").foregroundStyle(.secondary)
            } else {
                Text("Add this month’s statements").font(.headline)
                Text("CSV or XML files that you downloaded from your bank. You can also drag them here from \(Self.device == "Mac" ? "the Finder or Mail" : "Files or Mail").")
                    .foregroundStyle(.secondary).multilineTextAlignment(.center).frame(maxWidth: 440)
                Button("Choose files") { ledger.isChoosingFiles = true }
                    .buttonStyle(.borderedProminent).buttonBorderShape(.capsule).controlSize(.large).tint(.mainButton).padding(.top, 8)
            }
        }
        .frame(maxWidth: .infinity, minHeight: 190)
        .listRowBackground(dropping == nil ? nil : Color.accent.opacity(0.14))
    }

    @ViewBuilder private var progress: some View {
        VStack(alignment: .leading, spacing: 4) {
            if ledger.reading > 0 {
                Text("Reading \(Words.count(ledger.reading, "file", "files"))").font(.headline)
                ProgressView().progressViewStyle(.linear).padding(.vertical, 6)
            } else {
                Text(result.title).font(.headline)
                if !result.text.isEmpty { Text(result.text).foregroundStyle(.secondary) }
                if ledger.suggester.left > 0 {
                    HStack(spacing: 8) {
                        ProgressView().controlSize(.small)
                        Text("Apple Intelligence is looking at \(Words.count(ledger.suggester.left, "more merchant", "more merchants")). You can go on meanwhile.").foregroundStyle(.secondary)
                    }
                    .padding(.top, 4)
                }
            }
        }
        .padding(.vertical, 4).accessibilityElement(children: .combine)
    }

    private var result: (title: String, text: String) {
        let (new, open) = (imports.new, imports.toReview)
        if new == 0 { return ("No new payments", imports.files.contains { $0.known > 0 } ? "Everything in these files was imported before." : "There are no payments in these files.") }
        if open == 0 { return ("Everything has a category", "Your rules and past choices sorted \(new == 1 ? "it" : "all \(new.formatted())").") }
        var says = [new > open ? "Your rules and past choices sorted \((new - open).formatted())." : nil]
        if imports.suggested > 0 { says.append("\(imports.suggested.formatted()) of the \(new > open ? "other " : "")\(open.formatted()) \(imports.suggested == 1 ? "has" : "have") a suggestion.") }
        if imports.reviewMonths.count > 1 { says.append("They are in \(imports.reviewMonths.count) months, and the newest opens first.") }
        return ("\(Words.count(open, "payment needs", "payments need")) your review", says.compactMap { $0 }.joined(separator: " "))
    }

    private var mainButton: some View {
        Button(imports.toReview > 0 ? "Review \(imports.toReview.formatted())" : "See summary") { Task { await ledger.finishImport() } }
            .buttonStyle(.glassProminent).tint(.mainButton).disabled(ledger.reading > 0)
    }
}

extension StatementFile {
    var isIn: Bool { state == "imported" || state == "forced" }
    /// Something about it is for the user to know or to decide.
    var needsLook: Bool { state != "imported" || unread > 0 }
}

/// One file: what became of it, and what can be done about it.
struct FileRow: View {
    @Environment(Ledger.self) private var ledger
    let file: StatementFile
    let showRows, setUp, nameAccount: () -> Void

    var body: some View {
        HStack(alignment: .firstTextBaseline, spacing: 12) {
            Image(systemName: file.needsLook ? "exclamationmark.triangle" : "checkmark.circle").foregroundStyle(file.needsLook ? Color.decideText : .accent).accessibilityHidden(true)
            VStack(alignment: .leading, spacing: 3) {
                Text(file.name)
                Text("\(Text(says.title).fontWeight(.semibold).foregroundStyle(Color.primary))  \(says.text)").font(.subheadline).foregroundStyle(.secondary)
                if hasActions { actions.buttonStyle(GuessStyle()).font(.subheadline).foregroundStyle(Color.accent).padding(.top, 6) }
            }
            .alignmentGuide(.listRowSeparatorLeading) { $0[.leading] }
        }
        #if os(macOS)
        // A Mac's form leaves the background of a row out.
        .padding(8).frame(maxWidth: .infinity, alignment: .leading).background(file.needsLook ? Color.decide : .clear, in: .rect(cornerRadius: 8))
        #else
        .padding(.vertical, 3)
        .listRowBackground(file.needsLook ? Color.decide : nil)
        #endif
    }

    private var hasActions: Bool { !file.isIn || file.needsLook }

    private var actions: some View {
        ViewThatFits(in: .horizontal) {
            HStack(spacing: 10) { buttons }.fixedSize()
            VStack(alignment: .leading, spacing: 10) { buttons }
        }
    }

    @ViewBuilder private var buttons: some View {
        switch file.state {
        case "account":
            ForEach(file.accounts.prefix(3), id: \.self) { account in Button(account) { Task { await ledger.set(account: account, of: file) } } }
            Button("Another account…", action: nameAccount)
        case "unknown": Button("Set up this bank", action: setUp)
        case "unreadable": EmptyView()
        default: Button("Show rows", action: showRows)
        }
        if file.state == "blocked" || file.state == "repeated", file.rows > 0 { Button("Import anyway") { Task { await ledger.importAnyway(file) } } }
        if !file.isIn { Button("Remove") { Task { await ledger.remove(file) } } }
    }

    private var says: (title: String, text: String) {
        switch file.state {
        case "imported": (file.unread == 0 ? "Imported" : "Imported, \(Words.count(file.unread, "row", "rows")) couldn’t be read", counts)
        case "forced": (missing ?? (file.otherAccount == nil ? "Imported, although rows may be missing" : "Imported, although you may have these payments twice"), counts)
        case "blocked": ("Not imported", why)
        case "repeated": ("Not imported", "Most of these payments seem to be in \(file.otherAccount ?? "another account") already, from another kind of file. Importing them would count them twice.")
        case "account": ("Which account?", "The file doesn’t say which account of \(file.bank) it is from.")
        case "unknown": ("Bank not recognised", "Show once which column is which, and the app reads files from this bank from then on.")
        default: ("Can’t be read", unreadable)
        }
    }

    private var unreadable: String {
        switch file.reason {
        case "xml": "An XML file has to be a whole account statement, which banks call CAMT.053."
        case "table": "There is no table of payments in it. Export the statement from your bank as CSV or XML."
        default: "The file can’t be opened."
        }
    }

    private var counts: String {
        guard let from = file.from, let to = file.to else { return "No payments in this statement" }
        let new = file.new == 0 ? "nothing new" : "\(file.new.formatted()) new"
        return "\(Words.range(from, to)), \(new)\(file.known > 0 ? ", \(file.known.formatted()) already imported" : "")\(file.twice > 0 ? ", \(file.twice.formatted()) listed twice" : "")"
    }

    private var missing: String? {
        guard let gap = file.difference, file.reason == "difference" else { return nil }
        return "Imported, \(Words.amount(gap.missing.trimmingPrefix("-").description, gap.currency)) missing"
    }

    private var why: String {
        guard let gap = file.difference else { return "" }
        return switch file.reason {
        case "gap": "The running balance jumps, so rows are probably missing."
        case "unclear": "Some balances are left out, so the app can’t tell whether these are all of your payments."
        case "unread": "Some rows couldn’t be read, so the statement isn’t complete."
        default: "Rows add up to \(Words.amount(gap.sum, gap.currency)) but the statement says \(Words.amount(gap.stated, gap.currency)) (\(Words.amount(gap.missing.trimmingPrefix("-").description, gap.currency)) missing)."
        }
    }
}

/// What to export from each bank, A to Z.
struct BankSection: View {
    @Environment(Ledger.self) private var ledger
    let setUp: () -> Void

    var body: some View {
        Section("What to export from each bank") {
            ForEach(ledger.banks) { bank in line(bank.name, "\(bank.export), \(bank.format)", bank.covers) }
            HStack {
                line("Another bank?", "XML statements work as they are.", "For a CSV file, show once which column is the date, the amount and the description.")
                Spacer()
                Button("Set up a bank…", action: setUp).buttonStyle(.bordered).buttonBorderShape(.capsule).fixedSize()
            }
        }
    }

    private func line(_ name: String, _ first: String, _ second: String) -> some View {
        HStack(alignment: .firstTextBaseline, spacing: 12) {
            Text(name).fontWeight(.semibold).frame(width: 130, alignment: .leading)
            VStack(alignment: .leading, spacing: 2) {
                Text(first)
                Text(second).font(.subheadline).foregroundStyle(.secondary)
            }
        }
        .alignmentGuide(.listRowSeparatorLeading) { $0[.leading] }
        .accessibilityElement(children: .combine)
    }
}

struct BanksPage: View {
    @Environment(\.dismiss) private var dismiss
    let setUp: () -> Void

    var body: some View {
        // The question for the file belongs to the page before this one.
        Form { BankSection { dismiss(); setUp() } }
            .formStyle(.grouped).background(Color.page, ignoresSafeAreaEdges: .all).navigationTitle("What to export")
    }
}

/// The rows of a file that doesn't add up, and those that couldn't be read.
struct RowsSheet: View {
    @Environment(Ledger.self) private var ledger
    @State private var rows: StatementRows?
    let file: StatementFile

    var body: some View {
        let canImport = file.state == "blocked" || file.state == "repeated"
        SheetFrame(title: file.name, cancel: "Close", action: canImport ? "Import anyway" : nil, isReady: true, run: { await ledger.importAnyway(file); return true }) {
            if let rows {
                ForEach(Array(rows.accounts.enumerated()), id: \.offset) { _, account in
                    Section(rows.accounts.count > 1 ? account.name : "") {
                        ForEach(Array(account.rows.enumerated()), id: \.offset) { _, row in line(row) }
                    }
                    if let gap = account.difference {
                        Section {
                            sum(account.count == account.rows.count { $0.missing == nil } ? "These \(account.count.formatted()) rows" : "All \(account.count.formatted()) rows of the file", gap.sum, gap.currency)
                            sum("The statement says", gap.stated, gap.currency)
                            LabeledContent { Text(Words.amount(gap.missing, gap.currency, signed: true)).fontWeight(.semibold).foregroundStyle(Color.primary).monospacedDigit() } label: {
                                warning("Missing")
                            }
                            .listRowBackground(Color.decide)
                        } footer: { Text("A row may be missing from the file. Downloading the statement again often helps.") }
                    }
                }
                if !rows.unread.isEmpty {
                    Section("Rows that couldn’t be read") {
                        ForEach(Array(rows.unread.enumerated()), id: \.offset) { _, row in
                            VStack(alignment: .leading, spacing: 3) {
                                Text("\(row.place): \(row.message) \(row.hint)")
                                Text(row.raw).font(.caption.monospaced()).foregroundStyle(.secondary).textSelection(.enabled)
                            }
                        }
                    }
                }
            } else {
                ProgressView().frame(maxWidth: .infinity)
            }
        }
        .task { rows = await ledger.rows(of: file) }
    }

    @ViewBuilder private func line(_ row: StatementRows.Row) -> some View {
        if let missing = row.missing {
            warning("\(Words.amount(missing, row.currency, signed: true)) missing here").fontWeight(.semibold).listRowBackground(Color.decide)
        } else {
            HStack(spacing: 12) {
                Text(Words.range(row.date, row.date)).foregroundStyle(.secondary).frame(width: 64, alignment: .leading)
                Text(row.title).lineLimit(1)
                Spacer()
                Text(Words.amount(row.amount, row.currency, signed: true)).monospacedDigit()
            }
            .accessibilityElement(children: .combine)
        }
    }

    private func warning(_ text: String) -> some View {
        Label { Text(text) } icon: { Image(systemName: "exclamationmark.triangle").foregroundStyle(Color.decideText) }
    }

    private func sum(_ name: String, _ amount: String, _ currency: String) -> some View {
        LabeledContent(name) { Text(Words.amount(amount, currency, signed: true)).foregroundStyle(Color.primary).monospacedDigit() }
    }
}

/// Which column is which in the files of a bank that the app doesn't know. What the app is sure of is filled in.
struct BankSheet: View {
    @Environment(Ledger.self) private var ledger
    @State private var guess: FormatGuess?
    @State private var wish = FormatWish(bank: "")
    @State private var tried: FormatTry?
    @State private var showsMore = false
    @FocusState private var isNaming: Bool
    let file: StatementFile

    private var isReady: Bool {
        let chosen = [wish.date, wish.amount, wish.description].compactMap { $0 }
        return !wish.bank.trimmingCharacters(in: .whitespaces).isEmpty && Set(chosen).count == 3 && (tried?.readable ?? 0) > 0
    }

    var body: some View {
        SheetFrame(title: "Set up a bank", action: "Save", isReady: isReady, run: { await ledger.save(wish, of: file) }) {
            Section {
                LabeledContent("Bank") { TextField("Name", text: $wish.bank, prompt: Text("Name")).labelsHidden().multilineTextAlignment(.trailing).focused($isNaming) }
            }
            if let guess {
                Section("The first rows of \(file.name)") { table(guess).listRowInsets(EdgeInsets()) }
                Section {
                    column("Date", $wish.date, guess)
                    column("Amount", $wish.amount, guess)
                    column("Description", $wish.description, guess)
                } footer: { Text(reads) }
                Section {
                    DisclosureGroup("More about this file", isExpanded: $showsMore) {
                        column("Money in, if it has its own column", $wish.moneyIn, guess, none: "None")
                        column("D or C, for money out or in", $wish.direction, guess, none: "None")
                        column("Name of the other side", $wish.counterparty, guess, none: "None")
                        column("Balance", $wish.balance, guess, none: "None")
                        column("Currency", $wish.currency, guess, none: "None")
                        column("Reference", $wish.reference, guess, none: "None")
                        column("Account", $wish.accountColumn, guess, none: "None")
                        if wish.accountColumn == nil {
                            LabeledContent("Name of this account") { TextField("Name", text: text($wish.account), prompt: Text(wish.bank)).labelsHidden().multilineTextAlignment(.trailing) }
                        }
                        Picker("Dates are written", selection: $wish.dateFormat) {
                            Text(automatic(tried?.dateFormat)).tag(String?.none)
                            ForEach(guess.dateFormats, id: \.self) { Text($0).tag(String?.some($0)) }
                        }
                        Picker("Amounts are written", selection: $wish.decimalSeparator) {
                            Text(automatic(tried.map { $0.decimalSeparator.isEmpty ? "" : "1234\($0.decimalSeparator)56" })).tag(String?.none)
                            ForEach([",", "."], id: \.self) { Text("1234\($0)56").tag(String?.some($0)) }
                        }
                    }
                } footer: { if showsMore { Text("The app has filled in what it is sure of. Change it only when something above looks wrong.") } }
            }
        }
        .task {
            guess = await ledger.guess(file)
            if let guess { wish = guess.wish }
            isNaming = true
            #if TRIAL
            if let bank = SelfCheck.word(after: "--name") { (wish.bank, wish.amount, isNaming) = (bank, 2, false) }
            #endif
        }
        .task(id: wish) { if guess != nil { tried = await ledger.tryOut(wish, on: file) } }
    }

    private func automatic(_ found: String?) -> String { if let found, !found.isEmpty { "Automatic (\(found))" } else { "Automatic" } }

    private func text(_ stored: Binding<String?>) -> Binding<String> { Binding { stored.wrappedValue ?? "" } set: { stored.wrappedValue = $0.isEmpty ? nil : $0 } }

    private func column(_ name: String, _ chosen: Binding<Int?>, _ guess: FormatGuess, none: String = "Choose") -> some View {
        Picker(name, selection: chosen) {
            Text(none).tag(Int?.none)
            ForEach(guess.columns.indices, id: \.self) { Text(guess.columns[$0]).tag(Int?.some($0)) }
        }
    }

    private var reads: String {
        guard let tried, wish.date != nil, wish.amount != nil, wish.description != nil else { return "Choose the three columns, and see here how the first payment reads." }
        guard let first = tried.first else { return tried.unread > 0 ? "No payment can be read like this. \(tried.problem ?? "")" : "Choose three different columns." }
        var says = ["The first payment reads as \(Words.shortDay(first.date)), \(first.title), \(Words.amount(first.amount, first.currency, signed: true))."]
        if tried.unread > 0 { says.append("\(Words.count(tried.unread, "row", "rows")) can’t be read. \(tried.problem ?? "")") }
        if tried.isAllIn { says.append("Every payment here is money coming in. If that is wrong, look under More about this file.") }
        return says.joined(separator: " ")
    }

    // Chosen columns are tinted and named above.
    private func table(_ guess: FormatGuess) -> some View {
        ScrollView(.horizontal) {
            HStack(spacing: 0) {
                ForEach(guess.columns.indices, id: \.self) { at in
                    let role = at == wish.date ? "Date" : at == wish.amount ? "Amount" : at == wish.description ? "Description" : nil
                    let isNumber = at == wish.amount || at == wish.balance || at == wish.moneyIn
                    VStack(alignment: isNumber ? .trailing : .leading, spacing: 10) {
                        VStack(alignment: isNumber ? .trailing : .leading, spacing: 1) {
                            Text(role ?? " ").font(.caption.weight(.semibold)).foregroundStyle(Color.accent)
                            Text(guess.columns[at]).font(.caption).foregroundStyle(.secondary)
                        }
                        ForEach(guess.rows.indices, id: \.self) { Text(guess.rows[$0][at].isEmpty ? " " : guess.rows[$0][at]).font(.subheadline).monospacedDigit() }
                    }
                    .lineLimit(1).frame(maxWidth: 220, alignment: isNumber ? .trailing : .leading)
                    .padding(.horizontal, 12).padding(.vertical, 10)
                    .background(role == nil ? Color.clear : Color.accent.opacity(0.14))
                    .accessibilityElement(children: .combine)
                }
            }
            .fixedSize(horizontal: true, vertical: true)
        }
    }
}

/// Takes files that are dropped anywhere on the page, and says how many there are while they are over it.
struct StatementDrop: DropDelegate {
    @Binding var count: Int?
    let take: ([URL]) -> Void

    private static let types: [UTType] = [.fileURL, .data]

    func dropEntered(info: DropInfo) { count = info.itemProviders(for: Self.types).count }
    func dropExited(info: DropInfo) { count = nil }
    func dropUpdated(info: DropInfo) -> DropProposal? { DropProposal(operation: .copy) }

    func performDrop(info: DropInfo) -> Bool {
        count = nil
        let files = info.itemProviders(for: Self.types)
        guard !files.isEmpty else { return false }
        let take = take
        Task { @MainActor in
            let generation = await Core.shared.generation
            var copies: [URL] = []
            for file in files { copies.append(await Self.copy(file)) }
            // Also for the task that this starts.
            Core.$begunFor.withValue(generation) { take(copies) }
        }
        return true
    }

    // The file is only there until the closure ends. One that can't be read has no copy, and the import says so.
    private static func copy(_ file: NSItemProvider) async -> URL {
        let name = file.suggestedName ?? "Statement"
        if file.hasItemConformingToTypeIdentifier(UTType.fileURL.identifier) {
            return await withCheckedContinuation { done in
                _ = file.loadObject(ofClass: URL.self) { url, _ in
                    guard let url else { return done.resume(returning: Folders.place(for: name)) }
                    Task { done.resume(returning: await Folders.copy([url])[0]) }
                }
            }
        }
        return await withCheckedContinuation { done in
            _ = file.loadFileRepresentation(forTypeIdentifier: UTType.data.identifier) { url, _ in
                let copy = Folders.place(for: url?.lastPathComponent ?? name)
                if let url { try? FileManager.default.copyItem(at: url, to: copy) }
                done.resume(returning: copy)
            }
        }
    }
}
