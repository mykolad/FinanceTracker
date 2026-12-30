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
    private struct Nothing: Decodable {}

    func ask<T: Decodable & Sendable>(_ question: Question, as type: T.Type) throws -> T {
        let answer = Data(Core.ask(String(decoding: try JSONEncoder().encode(question), as: UTF8.self)).utf8)
        let state = try JSONDecoder().decode(State.self, from: answer)
        guard state.ok else { throw CoreError(message: state.error ?? "") }
        return try JSONDecoder().decode(type, from: answer)
    }

    func tell(_ question: Question) throws { _ = try ask(question, as: Nothing.self) }
}

struct CoreError: LocalizedError {
    let message: String
    var errorDescription: String? { message }
}

/// One question. What isn't set isn't sent.
struct Question: Encodable, Sendable {
    let `do`: String
    var id, category, tag, folder, month: String?
    var yes: Bool?
    var ids: [String]?
    var query: Query?

    init(_ what: String, id: String? = nil, category: String? = nil, tag: String? = nil, folder: String? = nil, month: String? = nil, yes: Bool? = nil, ids: [String]? = nil, query: Query? = nil) {
        (self.do, self.id, self.category, self.tag) = (what, id, category, tag)
        (self.folder, self.month, self.yes, self.ids, self.query) = (folder, month, yes, ids, query)
    }

    struct Query: Encodable, Sendable {
        let year, month: Int
        let tab: String
        let onlyReview: Bool
    }
}

// What the C# code answers: TransactionsPage.cs says what each of them means.

struct AppState: Decodable, Sendable {
    struct Tag: Decodable, Identifiable, Hashable, Sendable { let id, name, kind: String }
    let months: [String]
    let undo, partner: String?
    let tags: [Tag]
    let toReview: Int
}

struct TransactionsAnswer: Decodable, Sendable {
    struct Day: Decodable, Identifiable, Sendable {
        let date: String
        let rows: [Payment]
        var id: String { date }
    }
    let transactions, toReview, done, suggested, toDecide, possibleTransfers: Int
    let lastDay: String?
    let toConfirm: [String]
    let days: [Day]
}

struct Payment: Decodable, Identifiable, Sendable {
    let id, date, title, second, amount, currency, group, category, icon, account, why: String
    let categoryId, tag, tagName, how, event, toAccount, partnerPart, asks: String?
    let hasTag, isPayingBack: Bool
    let strength, lines: Int
    let guesses: [CategoryChoice]
}

struct CategoryChoice: Decodable, Identifiable, Hashable, Sendable {
    let id, group, name, icon: String
    let strength: Int
}

struct Categories: Decodable, Sendable {
    struct Group: Decodable, Identifiable, Hashable, Sendable {
        let name, section, icon: String
        let categories: [CategoryChoice]
        var id: String { section + "/" + name }
    }
    let guesses, recent: [CategoryChoice]
    let groups: [Group]
}

struct Summary: Decodable, Sendable {
    struct Line: Decodable, Identifiable, Sendable {
        let name, total: String
        var id: String { name }
    }
    let income, spending, invested, net: String
    let categories: [Line]
}
