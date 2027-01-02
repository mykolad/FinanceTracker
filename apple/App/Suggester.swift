import SwiftUI

/// Goes through the payments that nothing else covers, merchant by merchant, while the user carries on. What is asked and what becomes of it is in SuggestPage.cs.
@MainActor @Observable
final class Suggester {
    private struct Next: Decodable { let next: Merchant?; let hasNews: Bool; let generation: Int }
    private struct Merchant: Decodable { let ids, about: [String]; let left: Int; let instructions, prompt: String; let choices: [String] }

    /// Merchants still to look at, the one being looked at included.
    private(set) var left = 0
    /// Why it stopped before the end. It isn't tried again by itself.
    private(set) var problem: String?
    private var work: Task<Void, Never>?

    /// On this device only.
    var isOn = UserDefaults.standard.object(forKey: "suggestsCategories") as? Bool ?? true {
        didSet { UserDefaults.standard.set(isOn, forKey: "suggestsCategories"); problem = nil; if !isOn { work?.cancel() } }
    }

    /// Whenever the lists are read again, so whatever brought payments in, they are looked at.
    func start(_ ledger: Ledger) {
        #if TRIAL
        // The pictures show the suggestions of the sample.
        if SelfCheck.has("--sample") || measure?.isRunning == true { return }
        #endif
        guard isOn, work == nil, problem == nil, AppleModel.whyNot == nil else { return }
        work = Task {
            await run(ledger)
            (work, left) = (nil, 0)
        }
    }

    func askAgain(_ ledger: Ledger) async {
        problem = nil
        var question = Question("keepLocal")
        question.name = "askedAppleModel"
        await ledger.attempt { try await Core.shared.tell(question) }
        start(ledger)
    }

    private func run(_ ledger: Ledger) async {
        var (isShort, waits, failures, hasNews, shownAt) = (false, 0, 0, false, Date.now)
        // Locked, closed or replaced meanwhile: the question is refused, and the next start goes on.
        while !Task.isCancelled, let answer = try? await Core.shared.ask(Question("nextToSuggest", yes: isShort), as: Next.self) {
            if answer.hasNews { hasNews = true }
            guard let next = answer.next else { break }
            left = next.left
            var question = Question("suggested", ids: next.ids)
            (question.names, question.generation) = (next.about, answer.generation)
            do {
                question.note = try await AppleModel.answer(instructions: next.instructions, prompt: next.prompt, choices: next.choices, way: .list)
                (isShort, waits, failures) = (false, 0, 0)
            } catch {
                if Task.isCancelled { break }
                switch AppleModel.trouble(error) {
                case .tooLong where !isShort: isShort = true; continue
                case .busy where waits < 10:
                    // Such as while another app is in front.
                    waits += 1
                    try? await Task.sleep(for: .seconds(5))
                    continue
                case .busy: problem = "Apple Intelligence is busy. Try again later."
                case .noAnswer, .tooLong: isShort = false
                case .other:
                    failures += 1
                    if failures == 3 { problem = "Apple Intelligence stopped (\(AppleModel.name(of: error)))." }
                }
                if problem != nil { break }
            }
            guard (try? await Core.shared.tell(question)) != nil else { break }
            hasNews = true
            // Each time the list is worked out anew, so not for every answer.
            if Date.now.timeIntervalSince(shownAt) > 5, ledger.phase == .ready {
                try? await ledger.reload()
                (shownAt, hasNews) = (.now, false)
            }
        }
        if hasNews, ledger.phase == .ready { try? await ledger.reload() }
    }

    #if TRIAL
    // MARK: How good it is

    struct Result: Decodable, Sendable { let category: String?; let isRight, isNear: Bool }
    struct Asked: Decodable, Identifiable, Sendable { let id, title, prompt: String; let filed: [String]; let windows: Result? }
    struct Answer: Sendable { let result: Result?; let problem: String?; let seconds: Double }

    struct Measure {
        var asked: [Asked] = []
        var answers: [AppleModel.Way: [String: Answer]] = [:]
        var isRunning = true
        /// Those that were asked in every way.
        var done: [Asked] { asked.filter { one in AppleModel.Way.allCases.allSatisfy { answers[$0]?[one.id] != nil } } }
    }

    private(set) var measure: Measure?
    private var measuring: Task<Void, Never>?

    func stopMeasuring() { measuring?.cancel() }

    func startMeasuring(_ ledger: Ledger) {
        guard measure?.isRunning != true else { return }
        struct Questions: Decodable { let instructions: String; let choices: [String]; let questions: [Asked] }
        measure = Measure()
        measuring = Task {
            // The two would slow each other down.
            work?.cancel()
            await work?.value
            #if !os(macOS)
            UIApplication.shared.isIdleTimerDisabled = true
            defer { UIApplication.shared.isIdleTimerDisabled = false }
            #endif
            await ledger.attempt {
                let all = try await Core.shared.ask(Question("toMeasure"), as: Questions.self)
                measure?.asked = all.questions
                for one in all.questions {
                    for way in AppleModel.Way.allCases {
                        guard !Task.isCancelled else { return }
                        let start = ContinuousClock.now
                        var (said, problem): (String?, String?) = (nil, nil)
                        do { said = try await AppleModel.answer(instructions: all.instructions, prompt: one.prompt, choices: all.choices, way: way) } catch { problem = AppleModel.name(of: error) }
                        guard !Task.isCancelled else { return }
                        let seconds = (ContinuousClock.now - start) / .seconds(1)
                        var question = Question("measured", id: one.id)
                        question.note = said
                        let result = said == nil ? nil : try await Core.shared.ask(question, as: Result.self)
                        measure?.answers[way, default: [:]][one.id] = Answer(result: result, problem: problem, seconds: seconds)
                    }
                }
            }
            measure?.isRunning = false
            start(ledger)
        }
    }
    #endif
}

#if TRIAL
/// Only in test versions: asks the model about merchants the user filed already, and counts how often it says the same.
struct MeasurePage: View {
    @Environment(Ledger.self) private var ledger

    private var measure: Suggester.Measure? { ledger.suggester.measure }

    var body: some View {
        Form {
            Section {
                if let measure, measure.isRunning {
                    ProgressView(value: Double(measure.done.count), total: Double(max(measure.asked.count, 1))) { Text("\(measure.done.count) of \(Words.count(measure.asked.count, "merchant", "merchants"))") }
                    Button("Stop") { ledger.suggester.stopMeasuring() }
                } else {
                    Button(measure == nil ? "Start the test" : "Test again") { ledger.suggester.startMeasuring(ledger) }
                }
            } footer: {
                Text("Asks Apple Intelligence about up to 100 merchants that you filed or confirmed yourself, as if they were new, and compares. Nothing in your data changes, and nothing leaves this \(Words.device). Keep the app open until it’s done.")
            }
            if let measure, !measure.done.isEmpty {
                Section("Same category as yours") {
                    ForEach(AppleModel.Way.allCases, id: \.self) { way in score(title(way), measure.done.map { measure.answers[way]?[$0.id] }) }
                }
                let both = measure.done.filter { $0.windows != nil }
                if !both.isEmpty {
                    Section {
                        score("Windows app", both.map { Suggester.Answer(result: $0.windows, problem: nil, seconds: 0) })
                        ForEach(AppleModel.Way.allCases, id: \.self) { way in score(title(way), both.map { measure.answers[way]?[$0.id] }) }
                    } header: { Text("Only the \(Words.count(both.count, "merchant", "merchants")) that Windows had a suggestion for") } footer: {
                        Text("Windows was asked when you had filed less, so it had fewer examples. What you confirmed without changing counts as right for it.")
                    }
                }
                Section("Each merchant") {
                    ForEach(measure.done) { one in
                        VStack(alignment: .leading, spacing: 3) {
                            Text(one.title).fontWeight(.semibold)
                            Text("You: \(one.filed.joined(separator: ", "))")
                            ForEach(AppleModel.Way.allCases, id: \.self) { way in line(title(way), measure.answers[way]?[one.id]) }
                            if let windows = one.windows { line("Windows app", Suggester.Answer(result: windows, problem: nil, seconds: 0)) }
                        }
                        .font(.subheadline)
                    }
                }
            }
        }
        .formStyle(.grouped).background(Color.page, ignoresSafeAreaEdges: .all).navigationTitle("Test the suggestions")
    }

    private func title(_ way: AppleModel.Way) -> String { way == .list ? "Apple, held to the list" : "Apple, free text" }

    private func score(_ title: String, _ answers: [Suggester.Answer?]) -> some View {
        let answers = answers.compactMap(\.self)
        let right = answers.count { $0.result?.isRight == true }, near = answers.count { $0.result?.isNear == true }, none = answers.count { $0.result?.category == nil }
        let problems = Dictionary(grouping: answers.compactMap(\.problem)) { $0 }.map { "\($0.key) \($0.value.count)" }.sorted().joined(separator: ", ")
        let seconds = answers.map(\.seconds).reduce(0, +) / Double(max(answers.count, 1))
        return LabeledContent {
            Text("\(right) of \(answers.count)").fontWeight(.semibold).foregroundStyle(Color.primary).monospacedDigit()
        } label: {
            Text(title)
            Text("\(near) in the right group, \(answers.count - right - near - none) wrong, \(none) without an answer\(problems.isEmpty ? "" : " (\(problems))")\(seconds > 0 ? ", \(seconds.formatted(.number.precision(.fractionLength(1)))) s each" : "")")
        }
    }

    private func line(_ title: String, _ answer: Suggester.Answer?) -> some View {
        let isRight = answer?.result?.isRight == true
        return Label("\(title): \(answer?.result?.category ?? answer?.problem ?? "no answer")", systemImage: isRight ? "checkmark" : "xmark").foregroundStyle(isRight ? Color.accent : .secondary)
    }
}
#endif
