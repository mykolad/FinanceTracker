import SwiftUI

/// The app's data as the screens see it. One month counts for the whole app.
@MainActor @Observable
final class Ledger {
    enum Tab: String { case money, transfers }

    private(set) var state = AppState(months: [], undo: nil, partner: nil, tags: [], toReview: 0, events: [])
    private(set) var page: TransactionsAnswer?
    private(set) var month = ""
    /// The pages that can show a year show the one that the month is in.
    var isYear = false
    private(set) var tab = Tab.money
    private(set) var onlyReview = true
    /// What the list is put together by. Nil is by day.
    private(set) var groupBy: String?
    private(set) var filter: Filter?
    /// Goes up with every change, so that what is shown of one payment is read again.
    private(set) var version = 0
    private(set) var groups: [Categories.Group] = []
    private(set) var imports = Imports(files: [], new: 0, toReview: 0, suggested: 0, reviewMonths: [], reviewTab: "", newestMonth: nil)
    private(set) var banks: [Banks.Bank] = []
    /// How many files are being read now.
    private(set) var reading = 0
    private(set) var addedAt = Date.now
    /// A page that something else than the sidebar opens.
    var goTo: Place?
    var isChoosingFiles = false
    var error: String?
    /// Says an error itself while it is open, as nothing can come up behind it.
    var openSheets = 0

    /// One tag or one category, not both.
    struct Filter: Equatable { let name: String; var tag, category: String? }

    func start() async {
        await attempt {
            for folder in [Folders.copies, Folders.statements, Folders.reports] { try? FileManager.default.removeItem(at: folder) }
            let folder = Folders.data.path
            try await Core.shared.tell(Question("open", folder: folder))
            #if TRIAL
            // For the pictures: the months that the design was drawn with.
            if SelfCheck.has("--sample") { try await Core.shared.tell(Question("sample", folder: folder)) }
            #endif
            let newest = try await Core.shared.ask(Question("state", month: "2026-01"), as: AppState.self).months.last
            self.month = newest ?? String(Words.stored(.now).prefix(7))
            // Nothing to look at yet. Setup comes here one day.
            if newest == nil { self.goTo = .importing }
            self.banks = try await Core.shared.ask(Question("banks"), as: Banks.self).banks
            self.groups = try await Core.shared.ask(Question("categoriesFor"), as: Categories.self).groups
            try await self.open()
        }
    }

    // MARK: What is shown

    func show(month: String) async {
        self.month = month
        await attempt { try await self.open() }
    }

    func show(_ tab: Tab) async {
        self.tab = tab
        await attempt { try await self.open() }
    }

    func show(onlyReview: Bool) async {
        self.onlyReview = onlyReview
        await attempt { try await self.load() }
    }

    func group(by: String?) async {
        groupBy = by
        await attempt { try await self.load() }
    }

    func show(only filter: Filter?) async {
        self.filter = filter
        await attempt { try await self.open() }
    }

    /// The month before or after, also one without a statement between two that have one.
    func neighbour(_ step: Int) -> String? {
        guard let first = state.months.first, let last = state.months.last else { return nil }
        let next = Words.month(month, plus: step)
        return next >= first && next <= last ? next : nil
    }

    /// "2026-11", or "2026" while a year is shown.
    var period: String { isYear ? String(month.prefix(4)) : month }

    /// The same for the year before or after: the month of it that is nearest to the one of now.
    func neighbour(year step: Int) -> String? {
        guard let year = Int(month.prefix(4)) else { return nil }
        let months = state.months.filter { $0.hasPrefix("\(year + step)-") }
        return months.last { $0.suffix(2) <= month.suffix(2) } ?? months.first
    }

    // MARK: Summary

    func summary(_ period: String) async -> SummaryAnswer? {
        var answer: SummaryAnswer?
        await attempt { answer = try await Core.shared.ask(Question("summaryPage", month: period), as: SummaryAnswer.self) }
        return answer
    }

    func keep(_ choices: SummaryChoices) async {
        var question = Question("keepSummaryChoices")
        question.choices = choices
        await attempt { try await Core.shared.tell(question) }
    }

    /// What a figure is made of. A fact is about whole costs, whatever the page counts.
    func payments(behind what: String, in period: String, isFact: Bool = false) async -> SummaryPayments? {
        var question = Question("summaryPayments", month: period, yes: isFact)
        question.name = what
        // It can be gone after a change on the way.
        return try? await Core.shared.ask(question, as: SummaryPayments.self)
    }

    /// Makes the workbook, and says where it is or why there is none.
    func report(_ wish: ExportWish) async -> Result<URL, any Error> {
        struct Answer: Decodable { let path: String }
        var question = Question("exportReport", folder: Folders.reports.path)
        question.export = wish
        do { return .success(URL(filePath: try await Core.shared.ask(question, as: Answer.self).path)) } catch { return .failure(error) }
    }

    /// To what has no category yet.
    func sort(month: String) async {
        (tab, filter, groupBy) = (.money, nil, nil)
        await show(month: month)
        goTo = .transactions
    }

    func payment(_ id: String?) -> Payment? {
        id.flatMap { id in page?.days.lazy.flatMap(\.rows).first { $0.id == id } }
    }

    func categories(for payment: Payment?) async -> Categories? {
        var found: Categories?
        await attempt { found = try await Core.shared.ask(Question("categoriesFor", id: payment?.id), as: Categories.self) }
        return found
    }

    func extra(of payment: Payment) async -> PaymentExtra? {
        // One that was deleted or left out a moment ago is no error.
        try? await Core.shared.ask(Question("details", id: payment.id), as: PaymentExtra.self)
    }

    func usualTag(of typed: TypedPayment) async -> String? {
        struct Answer: Decodable { let tag: String? }
        var question = Question("usualTag")
        question.payment = typed
        return try? await Core.shared.ask(question, as: Answer.self).tag
    }

    /// A copy of a receipt to look at. It goes when the app starts again.
    func copy(of file: PaymentExtra.File, in payment: Payment) async -> URL? {
        struct Answer: Decodable { let path: String? }
        var question = Question("openFile", id: payment.id, folder: Folders.copies.path)
        question.file = file.id
        var path: String?
        await attempt { path = try await Core.shared.ask(question, as: Answer.self).path }
        return path.map { URL(filePath: $0) }
    }

    // MARK: Import

    /// Each file is copied first, as the app may read the original only now, and the user may set up its bank later.
    func add(statements files: [URL]) async {
        guard !files.isEmpty else { return }
        reading += files.count
        let copies = await Folders.copy(files)
        await add(copies: copies)
        reading -= files.count
    }

    func add(copies: [URL]) async {
        addedAt = .now
        var question = Question("addStatements")
        question.paths = copies.map(\.path)
        if await importing(question), let newest = imports.newestMonth { await show(month: newest) }
    }

    func importAnyway(_ file: StatementFile) async { if await importing(Question("importAnyway", id: file.id)), let newest = imports.newestMonth { await show(month: newest) } }
    func remove(_ file: StatementFile) async { await importing(Question("removeStatement", id: file.id)) }

    func set(account: String, of file: StatementFile) async {
        var question = Question("setAccount", id: file.id)
        question.name = account
        if await importing(question), let newest = imports.newestMonth { await show(month: newest) }
    }

    func rows(of file: StatementFile) async -> StatementRows? {
        var rows: StatementRows?
        await attempt { rows = try await Core.shared.ask(Question("statementRows", id: file.id), as: StatementRows.self) }
        return rows
    }

    func guess(_ file: StatementFile) async -> FormatGuess? {
        var guess: FormatGuess?
        await attempt { guess = try await Core.shared.ask(Question("guessFormat", id: file.id), as: FormatGuess.self) }
        return guess
    }

    func tryOut(_ format: FormatWish, on file: StatementFile) async -> FormatTry? {
        var question = Question("tryFormat", id: file.id)
        question.format = format
        return try? await Core.shared.ask(question, as: FormatTry.self)
    }

    func save(_ format: FormatWish, of file: StatementFile) async -> Bool {
        var question = Question("saveFormat", id: file.id)
        question.format = format
        guard await importing(question) else { return false }
        await attempt { self.banks = try await Core.shared.ask(Question("banks"), as: Banks.self).banks }
        if let newest = imports.newestMonth { await show(month: newest) }
        return true
    }

    /// Goes on to what came in. The next import starts a list of its own.
    func finishImport() async {
        let done = imports
        guard await importing(Question("finishImport")) else { return }
        if done.toReview > 0, let newest = done.reviewMonths.first {
            (tab, filter, groupBy) = (Tab(rawValue: done.reviewTab) ?? .money, nil, nil)
            await show(month: newest)
            goTo = .transactions
        } else {
            if let newest = done.newestMonth { await show(month: newest) }
            goTo = .summary
        }
    }

    @discardableResult private func importing(_ question: Question) async -> Bool { await change(question) }

    // MARK: Changes

    func file(_ payment: Payment, as category: String) async { await change(Question("setCategory", id: payment.id, category: category)) }
    func tag(_ payment: Payment, _ tag: String) async { await change(Question("setTag", id: payment.id, tag: tag)) }
    func answer(_ payment: Payment, isTransfer: Bool) async { await change(Question("sayTransfer", id: payment.id, yes: isTransfer)) }
    func answer(_ payment: Payment, isPayingBack: Bool) async { await change(Question("sayPayingBack", id: payment.id, yes: isPayingBack)) }
    func leaveOut(_ payment: Payment) async { await change(Question("leaveOut", id: payment.id)) }
    func file(_ ids: Set<String>, as category: String) async { await change(Question("setCategory", category: category, ids: Array(ids))) }
    func tag(_ ids: Set<String>, _ tag: String) async { await change(Question("setTag", tag: tag, ids: Array(ids))) }
    func join(_ payment: Payment) async { await change(Question("join", id: payment.id)) }
    func delete(_ payment: Payment) async { await change(Question("deleteByHand", id: payment.id)) }

    /// Without an event or a name, they are taken out of the ones they are in.
    func put(_ ids: Set<String>, inEvent event: String? = nil, named name: String? = nil) async {
        var question = Question("setEvent", ids: Array(ids))
        (question.event, question.name) = (event, name)
        await change(question)
    }

    func split(_ payment: Payment, into lines: [SplitWish]) async -> Bool {
        var question = Question("split", id: payment.id)
        question.lines = lines
        return await change(question)
    }

    func save(_ typed: TypedPayment) async -> Bool {
        var question = Question("saveByHand")
        question.payment = typed
        guard await change(question) else { return false }
        let its = String(typed.date.prefix(7))
        if its != month { await show(month: its) }
        return true
    }

    func note(_ payment: Payment, _ note: String) async {
        var question = Question("setNote", id: payment.id)
        question.note = note
        await change(question)
    }

    func add(file: URL, to payment: Payment) async {
        var question = Question("addFile", id: payment.id)
        question.path = file.path
        await change(question)
    }

    func remove(_ file: PaymentExtra.File, from payment: Payment) async {
        var question = Question("removeFile", id: payment.id)
        question.file = file.id
        await change(question)
    }

    func undo() async {
        await change(Question("takeBack"))
        // An import that is taken out can be all there was, or bring back a bank that isn't known.
        await attempt { self.banks = try await Core.shared.ask(Question("banks"), as: Banks.self).banks }
        if !state.months.isEmpty, !state.months.contains(month), let newest = state.months.last { await show(month: newest) }
    }

    /// What the list shows is right: its suggestions are confirmed, and what is done leaves it.
    func confirm() async {
        guard let page, !page.toConfirm.isEmpty else { return }
        await change(Question("confirm", ids: page.toConfirm))
    }

    @discardableResult func change(_ question: Question) async -> Bool {
        var isDone = false
        await attempt {
            try await Core.shared.tell(question)
            isDone = true
            try await self.load()
        }
        return isDone
    }

    // A month or a tab opens with what waits for the user, or with everything when nothing does.
    private func open() async throws {
        onlyReview = true
        try await load()
        if page?.days.isEmpty == true {
            onlyReview = false
            try await load()
        }
    }

    private func load() async throws {
        let parts = month.split(separator: "-").compactMap { Int($0) }
        guard parts.count == 2 else { return }
        let query = Question.Query(year: parts[0], month: parts[1], tab: tab.rawValue, onlyReview: onlyReview, groupBy: groupBy, category: filter?.category, tag: filter?.tag)
        let page = try await Core.shared.ask(Question("transactions", query: query), as: TransactionsAnswer.self)
        let state = try await Core.shared.ask(Question("state", month: month), as: AppState.self)
        let imports = try await Core.shared.ask(Question("imports"), as: Imports.self)
        version += 1
        withAnimation(self.page == nil ? nil : .default) { (self.page, self.state, self.imports) = (page, state, imports) }
    }

    func attempt(_ work: () async throws -> Void) async {
        do { try await work() } catch { self.error = error.localizedDescription }
    }
}

enum Folders {
    /// Not in Documents, which Files can show.
    static let copies = URL.temporaryDirectory.appending(path: "Receipts")
    static let reports = URL.temporaryDirectory.appending(path: "Reports")
    static let statements = URL.temporaryDirectory.appending(path: "Statements")
    #if TRIAL
    static let data = URL.applicationSupportDirectory.appending(path: SelfCheck.word(after: "--data") ?? "Offworld Budget")
    #else
    static let data = URL.applicationSupportDirectory.appending(path: "Offworld Budget")
    #endif

    /// Away from the main thread, as a file in iCloud Drive may have to be downloaded first. One that can't be read has no copy, and the import says so.
    @concurrent static func copy(_ files: [URL]) async -> [URL] {
        files.map { file in
            let isScoped = file.startAccessingSecurityScopedResource()
            defer { if isScoped { file.stopAccessingSecurityScopedResource() } }
            let copy = place(for: file.lastPathComponent)
            NSFileCoordinator().coordinate(readingItemAt: file, error: nil) { try? FileManager.default.copyItem(at: $0, to: copy) }
            // What another app sent here was put into a folder of this app for it.
            if file.pathComponents.contains("Inbox"), file.path.hasPrefix(URL.documentsDirectory.path) { try? FileManager.default.removeItem(at: file) }
            return copy
        }
    }

    /// In a folder of its own, as two files can have the same name.
    static func place(for name: String) -> URL {
        let folder = statements.appending(path: UUID().uuidString)
        try? FileManager.default.createDirectory(at: folder, withIntermediateDirectories: true)
        return folder.appending(path: name)
    }
}
