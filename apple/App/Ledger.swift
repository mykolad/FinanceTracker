import SwiftUI

/// The app's data as the screens see it. One month counts for the whole app.
@MainActor @Observable
final class Ledger {
    enum Tab: String { case money, transfers }

    private(set) var state = AppState(months: [], undo: nil, partner: nil, tags: [], toReview: 0)
    private(set) var page: TransactionsAnswer?
    private(set) var summary: Summary?
    private(set) var month = ""
    private(set) var tab = Tab.money
    private(set) var onlyReview = true
    var error: String?

    func start() async {
        await attempt {
            let folder = Folders.data.path
            try await Core.shared.tell(Question("open", folder: folder))
            // Until there is an import: the months that the design was drawn with.
            try await Core.shared.tell(Question("sample", folder: folder))
            self.month = try await Core.shared.ask(Question("state", month: "2026-01"), as: AppState.self).months.last ?? ""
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

    func neighbour(_ step: Int) -> String? {
        guard let at = state.months.firstIndex(of: month), state.months.indices.contains(at + step) else { return nil }
        return state.months[at + step]
    }

    func payment(_ id: String?) -> Payment? {
        id.flatMap { id in page?.days.lazy.flatMap(\.rows).first { $0.id == id } }
    }

    func categories(for payment: Payment) async -> Categories? {
        var found: Categories?
        await attempt { found = try await Core.shared.ask(Question("categoriesFor", id: payment.id), as: Categories.self) }
        return found
    }

    // MARK: Changes

    func file(_ payment: Payment, as category: String) async { await change(Question("setCategory", id: payment.id, category: category)) }
    func tag(_ payment: Payment, _ tag: String) async { await change(Question("setTag", id: payment.id, tag: tag)) }
    func answer(_ payment: Payment, isTransfer: Bool) async { await change(Question("sayTransfer", id: payment.id, yes: isTransfer)) }
    func answer(_ payment: Payment, isPayingBack: Bool) async { await change(Question("sayPayingBack", id: payment.id, yes: isPayingBack)) }
    func leaveOut(_ payment: Payment) async { await change(Question("leaveOut", id: payment.id)) }
    func undo() async { await change(Question("takeBack")) }

    /// What the list shows is right: its suggestions are confirmed, and what is done leaves it.
    func confirm() async {
        guard let page, !page.toConfirm.isEmpty else { return }
        await change(Question("confirm", ids: page.toConfirm))
    }

    private func change(_ question: Question) async {
        await attempt {
            try await Core.shared.tell(question)
            try await self.load()
        }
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
        let query = Question.Query(year: parts[0], month: parts[1], tab: tab.rawValue, onlyReview: onlyReview)
        let page = try await Core.shared.ask(Question("transactions", query: query), as: TransactionsAnswer.self)
        let state = try await Core.shared.ask(Question("state", month: month), as: AppState.self)
        let summary = try await Core.shared.ask(Question("summary", month: month), as: Summary.self)
        withAnimation(self.page == nil ? nil : .default) { (self.page, self.state, self.summary) = (page, state, summary) }
    }

    private func attempt(_ work: () async throws -> Void) async {
        do { try await work() } catch { self.error = error.localizedDescription }
    }
}

enum Folders {
    /// Not in Documents, which Files can show.
    static let data = URL.applicationSupportDirectory.appending(path: "Offworld Budget")
}
