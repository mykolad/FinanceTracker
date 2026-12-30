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
    var event, name, note, path, file: String?
    var lines: [SplitWish]?
    var payment: TypedPayment?
    var paths: [String]?
    var format: FormatWish?

    init(_ what: String, id: String? = nil, category: String? = nil, tag: String? = nil, folder: String? = nil, month: String? = nil, yes: Bool? = nil, ids: [String]? = nil, query: Query? = nil) {
        (self.do, self.id, self.category, self.tag) = (what, id, category, tag)
        (self.folder, self.month, self.yes, self.ids, self.query) = (folder, month, yes, ids, query)
    }

    struct Query: Encodable, Sendable {
        let year, month: Int
        let tab: String
        let onlyReview: Bool
        let groupBy, category, tag: String?
    }
}

/// A line of a split. The first one gets what the others leave.
struct SplitWish: Encodable, Sendable {
    let categoryId: String
    let tag, amount: String?
}

/// A payment that the user types in. With an id, one that was typed in before.
struct TypedPayment: Encodable, Hashable, Sendable {
    let id: String?
    let date, what, amount: String
    let category, tag: String?
}

/// Which column is which in the files of a bank that the app doesn't know. What is nil the file doesn't have, or the app works it out.
struct FormatWish: Codable, Hashable, Sendable {
    var bank: String
    var date, amount, description: Int?
    var account, dateFormat, decimalSeparator, currencyCode: String?
    var counterparty, currency, balance, reference, accountColumn, direction, moneyIn: Int?
}

// What the C# code answers: ImportPage.cs, TransactionsPage.cs says what each of them means.

struct AppState: Decodable, Sendable {
    struct Tag: Decodable, Identifiable, Hashable, Sendable { let id, name, kind: String }
    let months: [String]
    let undo, partner: String?
    let tags: [Tag]
    let toReview: Int
    let events: [Event]
    struct Event: Decodable, Identifiable, Hashable, Sendable { let id, name: String }
}

struct TransactionsAnswer: Decodable, Sendable {
    struct Day: Decodable, Identifiable, Sendable {
        let date: String
        let rows: [Payment]
        let title: String?
        var id: String { date + (title ?? "") + (rows.first?.id ?? "") }
    }
    let transactions, toReview, done, suggested, toDecide, possibleTransfers: Int
    let lastDay: String?
    let toConfirm: [String]
    let days: [Day]
}

struct Payment: Decodable, Identifiable, Sendable {
    let id, date, title, second, amount, currency, group, category, icon, account, why: String
    let categoryId, tag, tagName, how, event, toAccount, partnerPart, asks: String?
    let hasTag, isPayingBack, isByHand: Bool
    let strength, lines: Int
    let guesses: [CategoryChoice]
}

struct CategoryChoice: Decodable, Identifiable, Hashable, Sendable {
    let id, group, name, icon: String
    let strength: Int
}

struct Categories: Decodable, Sendable {
    struct Group: Decodable, Identifiable, Hashable, Sendable {
        let id, name, section, icon: String
        let categories: [CategoryChoice]
    }
    let guesses, recent: [CategoryChoice]
    let groups: [Group]
}

/// What the details need besides the row.
struct PaymentExtra: Decodable, Sendable {
    struct File: Decodable, Identifiable, Sendable { let id, name: String; let size: Int; let isHere: Bool }
    struct Line: Decodable, Sendable { let categoryId: String?; let group, name, icon: String; let tag: String?; let amount: String }
    struct Field: Decodable, Sendable { let name, value: String }
    let note: String?
    let files: [File]
    let lines: [Line]
    let canSplit, canBeInEvent, isByHand: Bool
    let eventId, bankText: String?
    let bankLine: [Field]
}

struct Summary: Decodable, Sendable {
    struct Line: Decodable, Identifiable, Sendable {
        let name, total: String
        var id: String { name }
    }
    let income, spending, invested, net: String
    let categories: [Line]
}

struct Imports: Decodable, Sendable {
    let files: [StatementFile]
    let new, toReview, suggested: Int
    let reviewMonths: [String]
    let reviewTab: String
    let newestMonth: String?
}

struct StatementFile: Decodable, Identifiable, Sendable {
    let id, name, state, bank: String
    let from, to, reason, firstUnread, otherAccount: String?
    let rows, new, known, unread: Int
    let difference: Difference?
    let accounts: [String]
}

struct Difference: Decodable, Sendable { let account, currency, sum, stated, missing: String }

struct StatementRows: Decodable, Sendable {
    struct Account: Decodable, Sendable { let name: String; let rows: [Row]; let count: Int; let difference: Difference? }
    struct Row: Decodable, Sendable { let date, title, amount, currency: String; let missing: String? }
    struct Unread: Decodable, Sendable { let place, message, hint, raw: String }
    let accounts: [Account]
    let unread: [Unread]
}

struct Banks: Decodable, Sendable {
    struct Bank: Decodable, Identifiable, Sendable {
        let name, export, covers, format: String
        let isAdded: Bool
        var id: String { name }
    }
    let banks: [Bank]
}

struct FormatGuess: Decodable, Sendable {
    let name: String
    let columns, dateFormats: [String]
    let rows: [[String]]
    let wish: FormatWish
}

struct FormatTry: Decodable, Sendable {
    let first: StatementRows.Row?
    let readable, unread: Int
    let problem: String?
    let isAllIn: Bool
    let dateFormat, decimalSeparator: String
}
