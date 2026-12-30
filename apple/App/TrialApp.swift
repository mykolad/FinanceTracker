import SwiftUI

@main
struct TrialApp: App {
    @State private var ledger = Ledger()

    init() {
        if CommandLine.arguments.contains("--check") { SelfCheck.run() }
    }

    var body: some Scene {
        WindowGroup {
            RootView().environment(ledger).task { await ledger.start() }
        }
    }
}

@MainActor @Observable
final class Ledger {
    private(set) var payments: [Payment] = []
    private(set) var categories: [String] = []
    private(set) var summary: Summary?
    private(set) var changes = 0
    var error: String?
    private let month = "2026-01"

    var days: [(date: String, payments: [Payment])] {
        Dictionary(grouping: payments, by: \.date).sorted { $0.key > $1.key }.map { ($0.key, $0.value) }
    }

    func start() async {
        await attempt {
            struct Categories: Decodable, Sendable { let categories: [String] }
            let files = try FileManager.default.contentsOfDirectory(at: Demo.bundled.appending(path: "Fixtures"), includingPropertiesForKeys: nil)
                .map(\.path).filter { !$0.contains("simple") }.sorted()
            try await Core.shared.tell(["do": "open", "folder": Demo.home.appending(path: "demo").path])
            try await Core.shared.tell(["do": "import", "files": files])
            self.categories = try await Core.shared.ask(["do": "categories"], as: Categories.self).categories
            try await self.reload()
        }
    }

    func file(_ payment: Payment, as category: String) async {
        await attempt {
            try await Core.shared.tell(["do": "file", "id": payment.id, "category": category])
            self.changes += 1
            try await self.reload()
        }
    }

    func undo() async {
        await attempt {
            try await Core.shared.tell(["do": "undo"])
            self.changes -= 1
            try await self.reload()
        }
    }

    private func reload() async throws {
        struct Rows: Decodable, Sendable { let rows: [Payment] }
        payments = try await Core.shared.ask(["do": "rows", "month": month], as: Rows.self).rows
        summary = try await Core.shared.ask(["do": "summary", "month": month], as: Summary.self)
    }

    private func attempt(_ work: () async throws -> Void) async {
        do { try await work() } catch { self.error = error.localizedDescription }
    }
}

struct RootView: View {
    @Environment(Ledger.self) private var ledger
    @State private var page = CommandLine.arguments.contains("--summary") ? "summary" : "transactions"

    var body: some View {
        TabView(selection: $page) {
            Tab("Summary", systemImage: "chart.bar", value: "summary") { NavigationStack { SummaryPage() } }
            Tab("Transactions", systemImage: "list.bullet", value: "transactions") { NavigationStack { TransactionsPage() } }
                .badge(ledger.payments.filter(\.needsReview).count)
        }
        .tabViewStyle(.sidebarAdaptable)
        .alert("Something went wrong", isPresented: .constant(ledger.error != nil)) { Button("OK") { ledger.error = nil } } message: { Text(ledger.error ?? "") }
    }
}

struct TransactionsPage: View {
    @Environment(Ledger.self) private var ledger

    var body: some View {
        List {
            ForEach(ledger.days, id: \.date) { day in
                Section(Self.title(day.date)) {
                    ForEach(day.payments) { PaymentRow(payment: $0) }
                }
            }
        }
        .navigationTitle("Transactions")
        .toolbar {
            Button("Undo", systemImage: "arrow.uturn.backward") { Task { await ledger.undo() } }
                .disabled(ledger.changes == 0).keyboardShortcut("z")
        }
    }

    static func title(_ date: String) -> String {
        guard let day = try? Date(date, strategy: .iso8601.year().month().day()) else { return date }
        return day.formatted(Date.FormatStyle(timeZone: .gmt).weekday(.wide).day().month(.wide))
    }
}

struct PaymentRow: View {
    @Environment(Ledger.self) private var ledger
    let payment: Payment

    var body: some View {
        HStack(alignment: .firstTextBaseline) {
            VStack(alignment: .leading, spacing: 4) {
                Text(payment.description).lineLimit(1)
                HStack {
                    Menu(payment.category ?? "Choose a category") {
                        ForEach(ledger.categories, id: \.self) { name in
                            Button(name) { Task { await ledger.file(payment, as: name) } }
                        }
                    }
                    if let tag = payment.tag { Label(tag, systemImage: tag == "Shared" ? "person.2" : "person").foregroundStyle(.secondary) }
                    Text(payment.account).foregroundStyle(.secondary)
                }
                .font(.subheadline)
            }
            Spacer()
            Text(Decimal(string: payment.amount) ?? 0, format: .currency(code: payment.currency)).monospacedDigit()
        }
        .listRowBackground(payment.needsReview ? Color.yellow.opacity(0.18) : nil)
    }
}

struct SummaryPage: View {
    @Environment(Ledger.self) private var ledger

    var body: some View {
        List {
            if let summary = ledger.summary {
                Section("January 2026") {
                    LabeledContent("Income", value: summary.income)
                    LabeledContent("Spending", value: summary.spending)
                    LabeledContent("Invested", value: summary.invested)
                    LabeledContent("Net", value: summary.net)
                }
                Section("Spending by category") {
                    ForEach(summary.categories) { LabeledContent($0.name, value: $0.total) }
                }
            }
        }
        .navigationTitle("Summary")
    }
}
