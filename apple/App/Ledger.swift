import SwiftUI

/// The app's data as the screens see it. One month counts for the whole app.
@MainActor @Observable
final class Ledger {
    enum Tab: String { case money, transfers }

    private(set) var state = AppState(months: [], undo: nil, partner: nil, tags: [], toReview: 0, events: [])
    private(set) var page: TransactionsAnswer?
    private(set) var summary: Summary?
    private(set) var month = ""
    private(set) var tab = Tab.money
    private(set) var onlyReview = true
    /// What the list is put together by. Nil is by day.
    private(set) var groupBy: String?
    private(set) var filter: Filter?
    /// Goes up with every change, so that what is shown of one payment is read again.
    private(set) var version = 0
    private(set) var groups: [Categories.Group] = []
    var error: String?

    /// One tag or one category, not both.
    struct Filter: Equatable { let name: String; var tag, category: String? }

    func start() async {
        await attempt {
            try? FileManager.default.removeItem(at: Folders.copies)
            let folder = Folders.data.path
            try await Core.shared.tell(Question("open", folder: folder))
            // Until there is an import: the months that the design was drawn with.
            try await Core.shared.tell(Question("sample", folder: folder))
            self.month = try await Core.shared.ask(Question("state", month: "2026-01"), as: AppState.self).months.last ?? ""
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

    func neighbour(_ step: Int) -> String? {
        guard let at = state.months.firstIndex(of: month), state.months.indices.contains(at + step) else { return nil }
        return state.months[at + step]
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

    func undo() async { await change(Question("takeBack")) }

    /// What the list shows is right: its suggestions are confirmed, and what is done leaves it.
    func confirm() async {
        guard let page, !page.toConfirm.isEmpty else { return }
        await change(Question("confirm", ids: page.toConfirm))
    }

    @discardableResult private func change(_ question: Question) async -> Bool {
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
        let summary = try await Core.shared.ask(Question("summary", month: month), as: Summary.self)
        version += 1
        withAnimation(self.page == nil ? nil : .default) { (self.page, self.state, self.summary) = (page, state, summary) }
    }

    private func attempt(_ work: () async throws -> Void) async {
        do { try await work() } catch { self.error = error.localizedDescription }
    }
}

enum Folders {
    /// Not in Documents, which Files can show.
    static let copies = URL.temporaryDirectory.appending(path: "Receipts")
    static let data = URL.applicationSupportDirectory.appending(path: "Offworld Budget")
}
