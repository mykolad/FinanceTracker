import Foundation

/// Asks the C# code. It answers one question at a time, so this is an actor and never holds up the screen.
actor Core {
    static let shared = Core()

    /// Something is being edited, so a reset or a snapshot of another device waits. Said at once, as a sync may be on its way.
    nonisolated static func hold(_ isHeld: Bool) { _ = ask(#"{"do":"hold","yes":\#(isHeld)}"#) }

    nonisolated static func ask(_ question: String) -> String {
        guard let answer = ob_call(question) else { return "" }
        defer { ob_free(answer) }
        return String(cString: answer)
    }

    private struct State: Decodable { let ok: Bool; let error, kind, at: String?; let isStale: Bool? }
    /// Where in the code the last error was, for a report. Never its message, which can hold a merchant.
    private(set) var lastProblem: String?
    private struct Nothing: Decodable {}

    /// Which data the screens show. What they ask about data that was replaced since is refused, or something typed before would go into the new one.
    private(set) var generation: Int?
    /// For what takes its time before it asks, such as loading a photo: the data it was begun for.
    @TaskLocal static var begunFor: Int?
    func know(generation: Int) { self.generation = generation }

    func ask<T: Decodable & Sendable>(_ question: Question, as type: T.Type) throws -> T {
        if ["open", "close"].contains(question.do) { generation = nil }
        var question = question
        // One that was begun earlier, such as the answer of Apple's model, says itself which data it is about.
        question.generation = question.generation ?? Core.begunFor ?? generation
        let answer = Data(Core.ask(String(decoding: try JSONEncoder().encode(question), as: UTF8.self)).utf8)
        let state = try JSONDecoder().decode(State.self, from: answer)
        if let kind = state.kind {
            let places = (state.at ?? "").split(separator: "\n").prefix(5).map { $0.components(separatedBy: " in ")[0].trimmingCharacters(in: .whitespaces) }
            lastProblem = ([question.do, kind] + places).joined(separator: "\n")
        }
        guard state.ok else { throw CoreError(message: state.error ?? "", isStale: state.isStale == true) }
        return try JSONDecoder().decode(type, from: answer)
    }

    /// Away from this actor, as the shared folder can take its time. The C# code holds up the other questions only while it takes in what came.
    /// - Parameter mayReplace: Whether a reset or a snapshot of another device may take the place of all that is shown.
    @concurrent static func sync(mayReplace: Bool) async -> Int? {
        struct Answer: Decodable { let ok: Bool; let received: Int? }
        return try? JSONDecoder().decode(Answer.self, from: Data(ask(#"{"do":"syncNow","yes":\#(mayReplace)}"#).utf8)).received
    }

    func tell(_ question: Question) throws { _ = try ask(question, as: Nothing.self) }
}

struct CoreError: LocalizedError {
    let message: String
    var isStale = false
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
    var choices: SummaryChoices?
    var export: ExportWish?
    var paid: PartnerWish?
    var date, owed: String?
    var always: Bool?
    var deviceKey, passphrase, secret: String?
    var names: [String]?
    var sharing: SharingWish?
    var percent: Int?
    var place: DataWish?
    var rule: RuleWish?
    var node: CategoryWish?
    var search: EventSearch?
    var every, other, range: String?
    var varies, mine: Bool?
    var next: String?
    var share: ShareWish?
    var cloud: CloudFile?
    var clouds: [CloudFile]?
    var generation: Int?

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
    /// Which of the lines it was so far, or nil for a new one.
    let was: Int?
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

/// What Summary counts, and how it shows it.
struct SummaryChoices: Codable, Hashable, Sendable {
    var tag: String?
    var mine, leaveOutEvents: Bool
    var view: String?
}

struct ExportWish: Encodable, Hashable, Sendable {
    let from, to: String
    let mine: Bool
}

struct SharingWish: Encodable, Sendable {
    let shares: Bool
    let partner, mine: String?
    let categories: [String]
}

/// Where the data is to be. The secret is what the device's own lock opens.
struct DataWish: Encodable, Sendable {
    let folder, passphrase, secret: String?
    let isKnown: Bool
}

/// A rule as the sheet has it. What it goes by besides stays, except what is in `without`.
struct RuleWish: Encodable, Hashable, Sendable {
    let id: String?
    let match, name: String
    let direction, from, to, category, tag: String?
    let without: [String]
    let moves: Bool
}

struct EventSearch: Encodable, Hashable, Sendable {
    var text = ""
    var from, to, event: String?
    /// Payments that stay on top.
    var first: [String] = []
    var chosen: [String] = []
}

struct CategoryWish: Encodable, Sendable {
    let name, under: String
    let usual, icon: String?
}

/// Something the partner paid. Without a kind it gets the usual one of its category.
struct PartnerWish: Encodable, Hashable, Sendable {
    let id: String?
    let date, what, amount: String
    let kind, category: String?
}

// What the C# code answers: ImportPage.cs, SetupPage.cs, SummaryPage.cs, PartnerPage.cs, TransactionsPage.cs says what each of them means.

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
    let categoryId, tag, tagName, how, event, toAccount, partnerPart, asks, repeats, whole, wholePartnerPart: String?
    let hasTag, isPayingBack, isByHand: Bool
    let strength, lines: Int
    let guesses: [CategoryChoice]
    /// All of it, also where the list shows only the lines of a split payment that fit.
    var all: String { whole ?? amount }
    var allOfPartner: String? { whole == nil ? partnerPart : wholePartnerPart }
}

struct CategoryChoice: Decodable, Identifiable, Hashable, Sendable {
    let id, group, name, icon: String
    let strength: Int
    /// With the section too, which is what it is found by. Empty for what a row shows.
    var fullPath = ""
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

struct SummaryAnswer: Decodable, Sendable {
    struct Amount: Decodable, Identifiable, Sendable { let id, name, amount: String }
    struct Check: Decodable, Identifiable, Sendable { let kind: String; let count: Int; var id: String { kind } }
    struct Line: Decodable, Identifiable, Sendable {
        let id, name, icon, total: String
        let percent, payments: Int
        let part, sharedPart: Double
        let children: [Line]
    }
    struct Calendar: Decodable, Sendable {
        struct Cell: Decodable, Identifiable, Sendable { let id, spent: String; let level: Int; let isKnown: Bool }
        let limits: [String]
        let before: Int
        let cells: [Cell]
    }
    struct Flow: Decodable, Sendable {
        struct End: Decodable, Sendable { let kind: String; let id: String?; let name, amount: String; let isShared: Bool; let bands: [Double] }
        let sources, targets: [End]
    }
    struct Facts: Decodable, Sendable {
        struct Fact: Decodable, Sendable { let kind, name, amount: String; let before, date, opens: String?; let percent, count: Int }
        struct Account: Decodable, Sendable { let account, date: String }
        let facts: [Fact]
        let isWhole, isWaiting: Bool
        let behind: [Account]
    }
    struct Month: Decodable, Identifiable, Sendable { let month, income, out: String; let hasData: Bool; var id: String { month } }
    struct Investing: Decodable, Sendable { let goal: String?; let percent: Int?; let missing: String; let reached: Double; let total, since: String }

    let period, currency, income, spending, invested, net, uncategorizedAmount, shared, `private`, untagged: String
    let isYear, hasData, hasTags, hasRatio, hasEvents, isSoFar: Bool
    let choices: SummaryChoices
    let ratio, forPartner, from, to, before, incomeBefore, spendingBefore, otherSpending, investedOutside, owed, uncategorizedMonth: String?
    let transactions, transfers, byPartner, months, uncategorized: Int
    let events: [Amount]
    let checks: [Check]
    let lines: [Line]
    let calendar: Calendar
    let flow: Flow
    let facts: Facts?
    let inOut: [Month]
    let investing: Investing
}

/// The payments behind a figure.
struct SummaryPayments: Decodable, Sendable {
    struct Payment: Decodable, Identifiable, Sendable { let id, title, category, amount, currency, date: String; let isByPartner: Bool; let yours, effect: String? }
    let kind, name, currency: String
    let sum: String?
    let payments: [Payment]
}

struct PartnerAnswer: Decodable, Sendable {
    struct Line: Decodable, Identifiable, Sendable { let kind, amount: String; let whole, ratio, account, date: String?; let count: Int; var id: String { kind } }
    struct Ask: Decodable, Identifiable, Sendable { let id, name, amount, currency, date: String }
    struct Made: Decodable, Identifiable, Sendable { let id, what, date, amount, currency: String; let yours, kind: String?; let category: CategoryChoice? }
    struct Month: Decodable, Identifiable, Sendable { let month, end, paidBack: String; let isSettled: Bool; var id: String { month } }
    let period, state, currency, startOwed, now, end, unsortedAmount, spending, startsOn: String
    let isYear, isNow: Bool
    let countedFrom, from, to, lastPayment, settledOn, joint, unsortedMonth: String?
    let otherCurrency, unsorted: Int
    let lines: [Line]
    let asks: [Ask]
    let categories: [SummaryAnswer.Line]
    let made: [Made]
    let months: [Month]
    let kinds: [PartnerKind]
}

struct PartnerKind: Decodable, Identifiable, Sendable { let id, name, mine, theirs: String; let isForUser: Bool }

struct PartnerTry: Decodable, Sendable {
    let yours, kind, then, why: String?
    let kinds: [PartnerKind]
}

struct SetupAnswer: Decodable, Sendable {
    struct Category: Decodable, Identifiable, Sendable { let id, name, icon: String; let isShared: Bool }
    struct Place: Decodable, Sendable { let folder, way, needs, waiting: String?; let isEncrypted, isFolderEncrypted: Bool }
    let isDone, isAnswered: Bool
    let names: [String]
    let shares: Bool?
    let partner: String
    let mine: String?
    let categories: [Category]
    let goal: Int?
    let data: Place
    let generation: Int
    let replaced: String?
}

struct Snapshots: Decodable, Sendable {
    struct Snapshot: Decodable, Identifiable, Hashable, Sendable { let id, why: String; let made, transactions: Int; let from, to: String?; let isThere: Bool
        /// Where it is in the sync folder, when another device took it.
        let file: String?
    }
    let snapshots: [Snapshot]
    /// How long those are kept that the app made before the data was replaced, and how many of those before an import.
    let days, imports: Int
    /// Whether going back would keep what there is now, and whether what was replaced last was kept.
    let isToKeep, hasKept: Bool
}

/// A file as the cloud lists it. The name is the one within the sync folder.
struct CloudFile: Codable, Hashable, Sendable {
    let name, id, tag: String
    let size: Int
}

struct FolderLook: Decodable, Sendable { let hasData, isEncrypted: Bool }

struct SearchAnswer: Decodable, Sendable {
    struct Place: Decodable, Identifiable, Sendable { let kind, id, name, group, icon: String }
    struct Payment: Decodable, Identifiable, Sendable { let id, date, title, category, icon, amount, currency: String; let tag, tagName: String?; let isByPartner: Bool }
    let goTo: [Place]
    let count, others: Int
    let sum, currency: String
    let payments: [Payment]
}

struct RulesAnswer: Decodable, Sendable {
    struct Rule: Decodable, Identifiable, Sendable {
        let id, name, section, category, icon, state: String
        let number, rank, payments: Int
        let direction, from, to, tag: String?
        let blockedBy: Int?
    }
    let rules, tagRules: [Rule]
}

struct RuleForm: Decodable, Sendable {
    struct Other: Decodable, Identifiable, Sendable { let id, text: String }
    let id, direction, from, to, tag: String?
    let match, name: String
    let category: CategoryChoice?
    let others: [Other]
    let canSave: Bool
}

struct RuleTry: Decodable, Sendable {
    struct Place: Decodable, Sendable { let name: String; let count: Int }
    let fits, taken, yours, toMove, toRetag: Int
    let takenBy, usualTag, problem: String?
    let moving: [Place]
    let canLeave, isAnyPayment: Bool
}

struct RulesImported: Decodable, Sendable { let rules, tagRules, categories: Int; let problems: [String] }

struct CategoryTree: Decodable, Sendable {
    struct Section: Decodable, Identifiable, Sendable { let id, name: String; let usually: Bool; let categories: [Node] }
    struct Node: Decodable, Identifiable, Sendable {
        let id, name, icon: String
        let usual: String?
        let payments, rules: Int
        let canChange, isGroup: Bool
        let children: [Node]
    }
    let sections: [Section]
}

struct CategoryHomes: Decodable, Sendable {
    let name: String
    let payments, rules: Int
    let homes, mergeInto: [CategoryChoice]
}

struct EventsAnswer: Decodable, Sendable {
    struct Line: Decodable, Identifiable, Sendable {
        let id, name, total: String
        let first, last: String?
        let count, others: Int
        let part, sharedPart: Double
    }
    let currency: String
    let hasTags: Bool
    let events: [Line]
}

struct EventDetail: Decodable, Sendable {
    struct Month: Decodable, Identifiable, Sendable { let month, total: String; let count: Int; let payments: [SearchAnswer.Payment]; var id: String { month } }
    let id, name, currency, total, shared, `private`, untagged: String
    let mine: String?
    let hasTags: Bool
    let count, others, uncategorized: Int
    let first, last: SearchAnswer.Payment?
    let busiest: Month?
    let months: [Month]
    let categories: [SummaryAnswer.Line]
    let mergeInto: [AppState.Event]
}

struct EventFound: Decodable, Sendable {
    struct Candidate: Decodable, Identifiable, Sendable { let payment: SearchAnswer.Payment; let isRegular: Bool; let now: String?; var id: String { payment.id } }
    let from, to, total, currency: String
    let count, chosen: Int
    let payments: [Candidate]
    let firstDay, lastDay, nameProblem: String?
}

struct RegularAnswer: Decodable, Sendable {
    struct Line: Decodable, Identifiable, Sendable {
        let id, name, every, category, icon, amount, currency, perYear, when, date: String
        let tag, tagName: String?
        let varies, isNew: Bool
    }
    struct Group: Decodable, Identifiable, Sendable { let every, total: String; let payments: [Line]; var id: String { every } }
    struct News: Decodable, Identifiable, Sendable { let kind, id, name, date, amount, currency: String; let before, perYear, other: String?; var key: String { kind + id + date } }
    struct Once: Decodable, Identifiable, Sendable { let id, name, icon, date, amount, currency: String }
    let currency, perMonth, perYear, until, expectedTotal: String
    let hasTags, isTooEarly: Bool
    let count, others, expected: Int
    let groups: [Group]
    let news: [News]
    let maybeYearly: [Once]
    let ended, turnedDown: [Line]
}

struct RegularDetail: Decodable, Sendable {
    struct Bar: Decodable, Sendable { let date, amount: String; let part: Double; let isOld: Bool }
    struct Price: Decodable, Sendable { let amount, since: String; let payments: Int }
    let line: RegularAnswer.Line
    let day, otherNames: Int
    let isEnded, isTurnedDown: Bool
    let since, total: String
    let paid: [Bar]
    let prices: [Price]
}

struct RegularGuess: Decodable, Identifiable, Sendable {
    let id, name, since, every, amount, currency: String
    let payments: Int
    let varies: Bool
    let regular: String?
}

struct RegularNames: Decodable, Sendable {
    struct Name: Decodable, Identifiable, Sendable { let key, name, first, last: String; let payments: Int; let isJoined, isLikely: Bool; var id: String { key } }
    let name: String
    let names: [Name]
}

struct HistoryAnswer: Decodable, Sendable {
    struct Month: Decodable, Sendable { let month, total: String }
    struct Period: Decodable, Identifiable, Sendable { let id, total, shared, `private`, untagged: String; let hasData, isOpen: Bool }
    struct Row: Decodable, Identifiable, Hashable, Sendable { let what, name, icon, total: String; let perMonth: String?; let payments: Int; let bars: [Double]; var id: String { what } }
    let range, currency, total, shared, `private`, untagged, eventsTotal, name: String
    let ranges: [String]
    let choices: SummaryChoices
    let hasTags, hasRatio, hasEvents: Bool
    let ratio, forPartner, from, to, average, open, uncategorizedMonth: String?
    let covers, payments, uncategorized: Int
    let highest, lowest: Month?
    let periods: [Period]
    let lines, accounts: [Row]
    let events: [SummaryAnswer.Amount]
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
    let rows, new, known, twice, unread: Int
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
