import SwiftUI

/// The menu bar, on the Mac and on an iPad with a keyboard. What can't be used now is dimmed and never hidden, so that nobody looks for it.
struct AppCommands: Commands {
    /// What a page does itself, as it has the sheet or the list for it.
    enum Request: Equatable { case add, newEvent, export, details, category, split, event, regular }

    let ledger: Ledger

    private var isReady: Bool { ledger.phase == .ready && ledger.openSheets == 0 }
    /// The payments that are open or ticked.
    private var chosen: [Payment] { ledger.place == .transactions ? ledger.selected.compactMap { ledger.payment($0) } : [] }
    private var one: Payment? { chosen.count == 1 ? chosen[0] : nil }

    var body: some Commands {
        CommandGroup(replacing: .newItem) {
            command("New transaction…", "n") { ledger.request(.add, on: .transactions) }
            command("New event…", "n", [.command, .shift]) { ledger.request(.newEvent, on: .events) }
        }
        CommandGroup(after: .newItem) {
            command("Import statements…", "i") { (ledger.goTo, ledger.isChoosingFiles) = (.importing, true) }
            command("Export to Excel…", "e", can: !ledger.state.months.isEmpty) { ledger.request(.export, on: ledger.place == .history ? .history : .summary) }
        }
        CommandGroup(replacing: .undoRedo) {
            // Never dimmed, as nothing tells this menu that something is typed, in a sheet too or before there is any change to take back.
            Button(ledger.state.undo.map { "Undo: \($0)" } ?? "Undo") { if !Typing.undo(), isReady, ledger.state.undo != nil { Task { await ledger.undo() } } }.keyboardShortcut("z")
        }
        CommandGroup(after: .pasteboard) {
            Divider()
            command("Find…", "f") { ledger.goTo = .search }
        }
        CommandGroup(before: .sidebar) { view }
        CommandMenu("Transaction") { transaction }
        CommandGroup(replacing: .appSettings) {
            command("Settings…", ",") { ledger.goTo = .settings }
            // Control, Command and Q lock the whole device.
            command("Lock", "l", [.command, .shift], can: ledger.canLock) { Task { await ledger.lock(isByHand: true) } }
        }
    }

    @ViewBuilder private var view: some View {
        command("Summary", "1") { ledger.goTo = .summary }
        command("Transactions", "2") { ledger.goTo = .transactions }
        command("Import", "3") { ledger.goTo = .importing }
        command(Place.partner.title(partner: ledger.state.partner), "4", can: ledger.state.partner != nil) { ledger.goTo = .partner }
        command("Search", "5") { ledger.goTo = .search }
        Divider()
        month(-1, "[")
        month(1, "]")
        command("Needs review", "r", [.command, .shift], can: ledger.place == .transactions) { Task { await ledger.show(onlyReview: !ledger.onlyReview) } }
        Divider()
    }

    private func month(_ step: Int, _ key: KeyEquivalent) -> some View {
        let isYear = ledger.isYear
        let hasMonth = [.summary, .partner, .transactions].contains(ledger.place)
        let next = !hasMonth ? nil : isYear ? ledger.neighbour(year: step) : ledger.neighbour(step)
        return command("\(step < 0 ? "Previous" : "Next") \(isYear ? "year" : "month")", key, can: next != nil) { if let next { Task { await ledger.show(month: next) } } }
    }

    @ViewBuilder private var transaction: some View {
        let ids = Set(chosen.map(\.id))
        let isOwn = one.map { $0.toAccount == nil && !$0.isPayingBack } ?? false
        command("Details", "d", can: one != nil) { ledger.request(.details, on: .transactions) }
        command("Category…", can: !chosen.isEmpty) { ledger.request(.category, on: .transactions) }
        tag("Shared", "Shared", "s", [.command, .option], ids)
        tag("Private", "Private", "p", [.command, .option], ids)
        // Option, Command and M is the Mac's own, for all windows.
        tag("For \(ledger.partner)", "partner", "m", [.command, .shift], ids)
        command("Split…", "d", [.command, .shift], can: isOwn) { ledger.request(.split, on: .transactions) }
        command("Add to event…", "e", [.command, .option], can: !chosen.isEmpty && chosen.allSatisfy { $0.toAccount == nil }) { ledger.request(.event, on: .transactions) }
        command("Note and files…", can: one != nil) { ledger.request(.details, on: .transactions) }
        command("Mark as regular payment…", can: one?.repeats == "can") { ledger.request(.regular, on: .transactions) }
        command("Make a rule from this…", "r", [.command, .option], can: isOwn) { if let one { ledger.open(.ruleFrom(payment: one.id), on: .rules) } }
        Divider()
        command("Leave out", can: one != nil && one?.isByHand == false) { if let one { Task { await ledger.leaveOut(one) } } }
        Divider()
        let suggested = ledger.page?.suggested ?? 0
        command(suggested > 0 ? "Confirm \(Words.count(suggested, "suggestion", "suggestions"))" : "Confirm suggestions", .return, can: ledger.place == .transactions && suggested > 0) { Task { await ledger.confirm() } }
    }

    private func tag(_ name: String, _ id: String, _ key: KeyEquivalent, _ modifiers: EventModifiers, _ ids: Set<String>) -> some View {
        command(name, key, modifiers, can: !chosen.isEmpty && chosen.allSatisfy(\.hasTag) && ledger.state.tags.contains { $0.id == id }) { Task { await ledger.tag(ids, id) } }
    }

    private func command(_ name: String, _ key: KeyEquivalent, _ modifiers: EventModifiers = .command, can: Bool = true, run: @escaping () -> Void) -> some View {
        Button(name, action: run).keyboardShortcut(key, modifiers: modifiers).disabled(!can || !isReady)
    }

    private func command(_ name: String, can: Bool, run: @escaping () -> Void) -> some View { Button(name, action: run).disabled(!can || !isReady) }
}

extension Ledger {
    func request(_ what: AppCommands.Request, on place: Place) { (requested, goTo) = (what, place) }

    /// What the menu bar wants of the page that asks. Each is taken once.
    func take(_ wanted: [AppCommands.Request]) -> AppCommands.Request? {
        guard let requested, wanted.contains(requested) else { return nil }
        self.requested = nil
        return requested
    }
}

/// While something is typed, Undo is about the text.
@MainActor enum Typing {
    static func undo() -> Bool {
        #if os(macOS)
        guard let text = NSApp.keyWindow?.firstResponder as? NSTextView else { return false }
        text.undoManager?.undo()
        return true
        #else
        UIResponder.first = nil
        UIApplication.shared.sendAction(#selector(UIResponder.noteAsFirst), to: nil, from: nil, for: nil)
        guard let first = UIResponder.first, first is any UITextInput else { return false }
        first.undoManager?.undo()
        return true
        #endif
    }
}

#if !os(macOS)
extension UIResponder {
    fileprivate static weak var first: UIResponder?
    @objc fileprivate func noteAsFirst() { UIResponder.first = self }
}
#endif
