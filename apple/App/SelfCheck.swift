#if TRIAL
import SwiftUI

/// Only in the trial version, which is for trying things and for GitHub: asks the same questions as the console program, and opens what a picture is to show.
@MainActor
enum SelfCheck {
    private static let home = URL.documentsDirectory.appending(path: "offworld-trial")
    private static let bundled = Bundle.main.resourceURL!.appending(path: "Check")
    nonisolated private static var words: [String] { ProcessInfo.processInfo.arguments }

    static func runIfAsked() {
        guard words.contains("--check") else { return }
        let files = FileManager.default
        try? files.removeItem(at: home.appending(path: "check"))
        try? files.createDirectory(at: home.appending(path: "check/shared"), withIntermediateDirectories: true)
        let questions = (try? String(contentsOf: bundled.appending(path: "questions.jsonl"), encoding: .utf8)) ?? ""
        let answers = questions.split(separator: "\n").map {
            Core.ask(String($0).replacing("$FILES", with: bundled.appending(path: "Fixtures").path).replacing("$DATA", with: home.appending(path: "check").path))
        }
        write(answers, "answers.txt")
        #if os(macOS)
        let missing = CategoryIcon.symbols.values.filter { NSImage(systemSymbolName: $0, accessibilityDescription: nil) == nil }
        #else
        let missing = (Array(CategoryIcon.symbols.values) + Place.allCases.map(\.symbol)).filter { UIImage(systemName: $0) == nil }
        #endif
        write([#"{"do":"device"}"#, #"{"do":"speed","rows":5000,"folder":""# + home.appending(path: "speed").path + #""}"#].map(Core.ask) + ["Symbols that don't exist: \(missing)"], "speed.txt")
        #if !os(macOS)
        // Or the app would be stopped while it fills in the sample months, and the pictures would miss some.
        exit(0)
        #endif
    }

    private static func write(_ lines: [String], _ name: String) {
        try? (lines.joined(separator: "\n") + "\n").write(to: home.appending(path: name), atomically: true, encoding: .utf8)
    }

    /// "--category PARCEL SHOP": the payment that the word after it names.
    static func payment(_ word: String, _ ledger: Ledger) -> String? {
        guard let at = words.firstIndex(of: word), words.indices.contains(at + 1) else { return nil }
        return ledger.page?.days.flatMap(\.rows).first { $0.title == words[at + 1] }?.id
    }

    nonisolated static func word(after word: String) -> String? {
        guard let at = words.firstIndex(of: word), words.indices.contains(at + 1) else { return nil }
        return words[at + 1]
    }

    nonisolated static func has(_ word: String) -> Bool { words.contains(word) }

    /// Invented statements that show every state a file can be in.
    static func addStatements(to ledger: Ledger) async {
        let names = ["everyday-december.csv", "travel-card.csv", "savings.csv", "export(3).csv"]
        await ledger.add(statements: names.map { bundled.appending(path: "Import/\($0)") })
    }

    static func open(_ ledger: Ledger, go: (Place) -> Void) async {
        #if os(macOS)
        // Started from a script, it stays behind the Finder, and its pictures come out grey.
        NSApp.activate(ignoringOtherApps: true)
        #endif
        while ledger.page == nil, ledger.error == nil { try? await Task.sleep(for: .milliseconds(50)) }
        if let month = word(after: "--month") { await ledger.show(month: month) }
        if words.contains("--transfers") { await ledger.show(.transfers) }
        if words.contains("--all") { await ledger.show(onlyReview: false) }
        if words.contains("--group") { await ledger.group(by: "category") }
        if words.contains("--confirm") { await ledger.confirm() }
        // As when somebody goes there, and not while the window still finds its size.
        if words.contains("--later") { try? await Task.sleep(for: .seconds(2)) }
        if let at = words.firstIndex(of: "--go"), let place = Place(rawValue: words[at + 1]) { go(place) }
    }
}
#endif
