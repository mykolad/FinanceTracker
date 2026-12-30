import Foundation

/// Asks the C# code. It answers one question at a time, so this is an actor and never holds up the screen.
actor Core {
    static let shared = Core()

    nonisolated static func ask(_ question: String) -> String {
        guard let answer = ob_call(question) else { return "" }
        defer { ob_free(answer) }
        return String(cString: answer)
    }

    private struct State: Decodable { let ok: Bool; let error: String? }

    func ask<T: Decodable>(_ question: [String: Any], as type: T.Type) throws -> T {
        let text = String(decoding: try JSONSerialization.data(withJSONObject: question), as: UTF8.self)
        let answer = Data(Core.ask(text).utf8)
        let state = try JSONDecoder().decode(State.self, from: answer)
        guard state.ok else { throw CoreError(message: state.error ?? "") }
        return try JSONDecoder().decode(type, from: answer)
    }

    func tell(_ question: [String: Any]) throws { _ = try ask(question, as: Nothing.self) }
    private struct Nothing: Decodable {}
}

struct CoreError: LocalizedError {
    let message: String
    var errorDescription: String? { message }
}

struct Payment: Decodable, Identifiable, Sendable {
    let id, date, description, counterparty, account, amount, currency, source: String
    let category, tag: String?
    let needsReview: Bool
}

struct Summary: Decodable, Sendable {
    struct Line: Decodable, Identifiable, Sendable {
        let name, shared, total: String
        var id: String { name }
    }
    let income, spending, invested, net: String
    let categories: [Line]
}

/// The same questions as the console program asks, so that the answers can be compared.
enum SelfCheck {
    static func run() {
        let files = FileManager.default
        let home = Demo.home
        try? files.removeItem(at: home.appending(path: "check"))
        try? files.createDirectory(at: home.appending(path: "check/shared"), withIntermediateDirectories: true)
        let questions = (try? String(contentsOf: Demo.bundled.appending(path: "questions.jsonl"), encoding: .utf8)) ?? ""
        let answers = questions.split(separator: "\n").map {
            Core.ask(String($0).replacing("$FILES", with: Demo.bundled.appending(path: "Fixtures").path).replacing("$DATA", with: home.appending(path: "check").path))
        }
        try? (answers.joined(separator: "\n") + "\n").write(to: home.appending(path: "answers.txt"), atomically: true, encoding: .utf8)
        let rest = [#"{"do":"device"}"#, #"{"do":"speed","rows":5000,"folder":""# + home.appending(path: "speed").path + #""}"#].map(Core.ask)
        try? (rest.joined(separator: "\n") + "\n").write(to: home.appending(path: "speed.txt"), atomically: true, encoding: .utf8)
    }
}

enum Demo {
    static let home = URL.documentsDirectory.appending(path: "offworld-trial")
    static let bundled = Bundle.main.resourceURL!.appending(path: "Check")
}
