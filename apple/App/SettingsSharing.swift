import SwiftUI

/// Settings, Sharing costs: who with, at which share, and since when it is counted who owes whom.
struct SharingSettings: View {
    enum Dialog: Identifiable {
        case first, share(Settings.Kind), step(Settings.Kind, Settings.Step), kind, rename(Settings.Kind), delete(Settings.Kind), start(PartnerAnswer)
        var id: String {
            switch self {
            case .first: "first"
            case .share(let kind): "share \(kind.id)"
            case .step(_, let step): "step \(step.id)"
            case .kind: "kind"
            case .rename(let kind): "rename \(kind.id)"
            case .delete(let kind): "delete \(kind.id)"
            case .start: "start"
            }
        }
    }

    @Environment(Ledger.self) private var ledger
    @State private var dialog: Dialog?
    @State private var partner = ""
    @State private var payee = ""
    @FocusState private var focus: Field?
    let settings: Settings

    private enum Field { case partner, payee }
    private var sharing: Settings.Sharing { settings.sharing }

    var body: some View {
        SettingsForm {
            Section {
                Toggle("Share costs with somebody", isOn: Binding { sharing.isOn } set: { isOn in
                    Task {
                        // Without a share there is nothing to turn on yet.
                        await ledger.set("setShares", yes: isOn)
                        if isOn, ledger.state.partner == nil { dialog = .first }
                    }
                })
            } footer: {
                if !sharing.isOn { Text("The tags and You and \(sharing.name) are hidden. Your choices are kept in case you turn it on again.") }
            }
            if sharing.isOn, sharing.kinds.isEmpty { Section { Button("Set your share…") { dialog = .first } } }
            if sharing.isOn, !sharing.kinds.isEmpty {
                shares
                if let kind = sharing.kinds.first, sharing.kinds.count == 1, kind.steps.count > 1 { history(kind, title: "Your share over time") }
                ForEach(sharing.kinds.count > 1 ? sharing.kinds.filter { $0.steps.count > 1 } : []) { history($0, title: "\($0.name) over time") }
                counting
            }
        }
        .onAppear { (partner, payee) = (sharing.partner, sharing.payee) }
        .onChange(of: sharing.partner) { if focus != .partner { partner = sharing.partner } }
        .onChange(of: sharing.payee) { if focus != .payee { payee = sharing.payee } }
        .onChange(of: focus) { was, _ in if was != nil { save(was) } }
        .sheet(item: $dialog) { sheet($0) }
        #if TRIAL
        .onAppear {
            if SelfCheck.has("--share"), let kind = sharing.usual { dialog = .share(kind) }
            if SelfCheck.has("--kind") { dialog = .kind }
        }
        #endif
    }

    // MARK: Who with, and the shares

    private var shares: some View {
        Section {
            LabeledContent("Their name") {
                TextField("Their name", text: $partner, prompt: Text("Name")).labelsHidden().multilineTextAlignment(.trailing).focused($focus, equals: .partner).onSubmit { save(.partner) }
            }
            if let one = sharing.kinds.first, sharing.kinds.count == 1 {
                Button { dialog = .share(one) } label: { ValueLabel(name: "Your share", value: Settings.pair(one.mine, one.theirs, sharing.name), symbol: "chevron.right") }.buttonStyle(.plain)
            } else {
                ForEach(sharing.kinds) { kind in
                    HStack {
                        Button { dialog = .share(kind) } label: { ValueLabel(name: kind.name + (kind.isUsual ? ", the usual one" : ""), value: Settings.pair(kind.mine, kind.theirs, sharing.name), symbol: "chevron.right") }.buttonStyle(.plain)
                        Menu("More for \(kind.name)", systemImage: "ellipsis") { more(kind) }.labelStyle(.iconOnly).buttonStyle(.borderless).fixedSize()
                    }
                }
            }
            Button("Add another kind of shared…") { dialog = .kind }
        } footer: {
            Text("A new share counts from a date you choose. Earlier payments keep the old one. What you buy for \(sharing.name) alone gets the tag For \(sharing.name) instead, and counts as owed in full.")
        }
    }

    @ViewBuilder private func more(_ kind: Settings.Kind) -> some View {
        Button("Rename…") { dialog = .rename(kind) }
        Button("Make it the usual one") { Task { await ledger.set("makeUsual", id: kind.id) } }.disabled(kind.isUsual)
        Divider()
        // The usual one can go once another one is.
        Button("Delete…", role: .destructive) { dialog = .delete(kind) }.disabled(kind.isUsual)
    }

    private func history(_ kind: Settings.Kind, title: String) -> some View {
        Section(title) {
            ForEach(kind.steps) { step in
                Button { dialog = .step(kind, step) } label: {
                    ValueLabel(name: step.from.map { "From \(Words.longDay($0))" } ?? "Before", value: Settings.pair(step.mine, step.theirs, sharing.name), symbol: "chevron.right")
                }
                .buttonStyle(.plain)
            }
        }
    }

    // MARK: Who owes whom

    private var counting: some View {
        Section {
            if let from = sharing.from {
                LabeledContent("Counted since", value: Words.longDay(from))
                LabeledContent("Owed on that day", value: Words.number(sharing.owed) == 0 ? "Nothing" : Words.owedThen(sharing.owed, settings.currency, partner: sharing.name))
                LabeledContent("\(sharing.name)’s name at the bank") {
                    TextField("Name at the bank", text: $payee, prompt: Text("As the bank writes it")).labelsHidden().multilineTextAlignment(.trailing).autocorrectionDisabled().focused($focus, equals: .payee).onSubmit { save(.payee) }
                }
                if !sharing.payee.isEmpty { Toggle("Always count money from or to it as paying back", isOn: Binding { sharing.isPayeeSure } set: { isOn in Task { await ledger.set("setPayeeSure", yes: isOn) } }) }
            }
            Button(sharing.from == nil ? "Start counting…" : "Change the starting point…") { Task { if let page = await ledger.partnerPage(ledger.month) { dialog = .start(page) } } }
        } header: { Text("Who owes whom") } footer: {
            if sharing.from != nil, !sharing.isPayeeSure { Text("Transactions asks whether money from or to that name is paying back.") }
        }
    }

    private func save(_ field: Field?) {
        let (name, bank) = (partner.trimmingCharacters(in: .whitespaces), payee.trimmingCharacters(in: .whitespaces))
        if field == .partner { if name.isEmpty { partner = sharing.partner } else if name != sharing.partner { Task { await ledger.set("setPartner", name: name) } } }
        if field == .payee, bank != sharing.payee { Task { await ledger.set("setPayee", name: bank) } }
    }

    @ViewBuilder private func sheet(_ dialog: Dialog) -> some View {
        switch dialog {
        case .first: FirstShareSheet(partner: sharing.partner)
        case .share(let kind): ShareSheet(kind: kind, step: nil, sharing: sharing, currency: settings.currency)
        case .step(let kind, let step): ShareSheet(kind: kind, step: step, sharing: sharing, currency: settings.currency)
        case .kind: KindSheet(sharing: sharing)
        case .rename(let kind): RenameKindSheet(kind: kind)
        case .delete(let kind): DeleteKindSheet(kind: kind, others: sharing.kinds.filter { $0.id != kind.id })
        case .start(let page): StartSheet(page: page)
        }
    }
}

/// The usual shares, and one that is typed.
struct SharePicker: View {
    @State private var isOther = false
    @State private var typed = ""
    @Binding var share: String
    let partner: String

    private static let common = [("1/2", "1/2"), ("3/5", "2/5"), ("2/3", "1/3"), ("1/3", "2/3")]

    var body: some View {
        Picker("Your share", selection: Binding { isOther ? "" : share } set: { chosen in
            isOther = chosen.isEmpty
            share = chosen.isEmpty ? typed : chosen
        }) {
            ForEach(Self.common, id: \.0) { Text(Settings.pair($0.0, $0.1, partner)).tag($0.0) }
            Text("Another share").tag("")
        }
        .pickerStyle(.inline).labelsHidden()
        .onAppear { if !Self.common.contains(where: { $0.0 == share }) { (isOther, typed) = (true, share) } }
        if isOther {
            LabeledContent("Your share") {
                TextField("Your share", text: $typed, prompt: Text("3/7 or 45%")).labelsHidden().multilineTextAlignment(.trailing).onChange(of: typed) { share = typed }
            }
        }
    }
}

/// Where sharing was turned on and nothing is known yet.
private struct FirstShareSheet: View {
    @Environment(Ledger.self) private var ledger
    @State private var name = ""
    @State private var share = "1/2"
    let partner: String

    var body: some View {
        SheetFrame(title: "Who do you share costs with?", action: "Done", isReady: !name.trimmingCharacters(in: .whitespaces).isEmpty && !share.isEmpty, run: { await save() }) {
            Section { LabeledContent("Their name") { TextField("Their name", text: $name, prompt: Text("First name")).labelsHidden().multilineTextAlignment(.trailing) } } footer: {
                Text("Only a name. You never import their statements.")
            }
            Section("Your share") { SharePicker(share: $share, partner: name.isEmpty ? "the other" : name) }
        }
        .onAppear { name = partner }
    }

    private func save() async -> Bool {
        var question = Question("startSharing")
        (question.name, question.note) = (name, share)
        return await ledger.change(question)
    }
}

/// A new share from a day on, or one of those there were.
private struct ShareSheet: View {
    @Environment(Ledger.self) private var ledger
    @Environment(\.dismiss) private var dismiss
    @State private var share = ""
    @State private var date = Date.now
    @State private var isForAll = false
    @State private var tried: ShareTry?
    let kind: Settings.Kind
    /// Nil for a new one.
    let step: Settings.Step?
    let sharing: Settings.Sharing
    let currency: String

    private var from: String { Words.stored(date) }
    private var isMoved: Bool { step?.from != nil && step?.from != from }
    private var isChanged: Bool { share != (step?.mine ?? kind.mine) }
    /// One after the other, as each is a change of its own.
    private var wishes: [ShareWish] {
        guard let step else { return isForAll ? isChanged || kind.steps.count > 1 ? [ShareWish(do: "correct", kind: kind.id, mine: share)] : [] : isChanged ? [ShareWish(do: "add", kind: kind.id, from: from, mine: share)] : [] }
        return (isChanged ? [ShareWish(do: "correct", kind: kind.id, step: step.id, mine: share)] : []) + (isMoved ? [ShareWish(do: "move", kind: kind.id, step: step.id, from: from)] : [])
    }

    var body: some View {
        SheetFrame(title: title, action: "Save", isReady: !wishes.isEmpty && tried?.why == nil && tried != nil, run: { await save() }) {
            Section(step == nil ? "Now \(Settings.pair(kind.mine, kind.theirs, sharing.name).replacing("Half", with: "half"))" : "Your share") { SharePicker(share: $share, partner: sharing.name) }
            Section {
                if step == nil { Toggle("For all payments, also the earlier ones", isOn: $isForAll) }
                if step == nil ? !isForAll : step?.from != nil { DatePicker("From", selection: $date, in: range, displayedComponents: .date) }
            } footer: { Text(result) }
            if let step, step.from != nil {
                Section { Button("Remove this change…", role: .destructive) { Task { if await ledger.save(ShareWish(do: "remove", kind: kind.id, step: step.id)) { dismiss() } } } } footer: {
                    Text("The share before it then goes on.")
                }
            }
        }
        .onAppear {
            share = step?.mine ?? kind.mine
            // The first day of the next month, as a new share seldom begins in the middle of one.
            date = Words.day(stored: step?.from ?? Words.month(String(Words.stored(.now).prefix(7)), plus: 1) + "-01")
        }
        .task(id: wishes) { tried = if let wish = wishes.first { await ledger.tryOut(wish) } else { nil } }
    }

    private var title: String { sharing.kinds.count > 1 ? "Your share of \(kind.name)" : "Your share" }

    private var range: ClosedRange<Date> {
        let first = Words.day(stored: step?.first ?? "2000-01-01"), last = Words.day(stored: step?.last ?? "2099-12-31")
        return min(first, last)...max(first, last)
    }

    private var result: String {
        if let why = tried?.why { return why }
        var says = [step == nil && !isForAll ? "Payments before \(Words.longDay(from)) keep the old share. No earlier total changes." : isForAll ? "This changes every shared payment so far, and the totals of those months." : nil]
        if let tried, !wishes.isEmpty {
            says.append(tried.payments == 0 ? tried.joint == 0 ? "None of your payments so far change." : nil
                : "\(Words.count(tried.payments, "shared payment changes", "shared payments change")). \(sharing.name)’s share of \(tried.payments == 1 ? "it" : "them") goes from \(Words.size(tried.before, currency)) to \(Words.size(tried.after, currency)).")
            if tried.joint > 0 { says.append("Your share of \(Words.count(tried.joint, "payment", "payments")) from a joint account changes.") }
            if let then = tried.then, wishes.count == 1 { says.append("Then \(Words.inside(Words.owed(then, currency, partner: sharing.name))).") }
        }
        return says.compactMap { $0 }.joined(separator: " ")
    }

    private func save() async -> Bool {
        for wish in wishes where await !ledger.save(wish) { return false }
        return true
    }
}

private struct KindSheet: View {
    @Environment(Ledger.self) private var ledger
    @State private var name = ""
    @State private var share = "1/2"
    @State private var first = "Household"
    let sharing: Settings.Sharing

    private var isSecond: Bool { sharing.kinds.count == 1 }
    private var isReady: Bool { [name, isSecond ? first : "x", share].allSatisfy { !$0.trimmingCharacters(in: .whitespaces).isEmpty } }

    var body: some View {
        SheetFrame(title: "Another kind of shared", action: "Add", isReady: isReady, run: { await save() }) {
            Section { LabeledContent("Name") { TextField("Name", text: $name, prompt: Text("Holidays")).labelsHidden().multilineTextAlignment(.trailing) } }
            Section("Your share") { SharePicker(share: $share, partner: sharing.name) }
            if isSecond {
                Section { LabeledContent("Name") { TextField("Name of what you share now", text: $first, prompt: Text("Household")).labelsHidden().multilineTextAlignment(.trailing) } } header: { Text("What you share now") } footer: {
                    Text("New shared payments get this one, unless you choose the other.")
                }
            }
        }
    }

    private func save() async -> Bool {
        var question = Question("addKind")
        (question.name, question.note, question.other) = (name, share, isSecond ? first : nil)
        return await ledger.change(question)
    }
}

private struct RenameKindSheet: View {
    @Environment(Ledger.self) private var ledger
    @State private var name = ""
    let kind: Settings.Kind

    var body: some View {
        SheetFrame(title: "Rename \(kind.name)", action: "Rename", isReady: !name.trimmingCharacters(in: .whitespaces).isEmpty && name != kind.name, run: { await save() }) {
            Section { TextField("Name", text: $name).labelsHidden() }
        }
        .onAppear { name = kind.name }
    }

    private func save() async -> Bool {
        var question = Question("renameKind", id: kind.id)
        question.name = name
        return await ledger.change(question)
    }
}

private struct DeleteKindSheet: View {
    @Environment(Ledger.self) private var ledger
    @State private var into = ""
    let kind: Settings.Kind
    let others: [Settings.Kind]

    var body: some View {
        SheetFrame(title: "Delete \(kind.name)?", action: "Delete", isReady: !into.isEmpty, run: { await delete() }) {
            Section {
                if kind.payments == 0 { Text("No payment is of this kind.") } else {
                    Picker("Its \(Words.count(kind.payments, "payment becomes", "payments become"))", selection: $into) {
                        ForEach(others) { Text($0.name).tag($0.id) }
                        Text("Private").tag("Private")
                    }
                }
            } footer: { if kind.payments > 0 { Text(into == "Private" ? "They’re then all yours, and no part of shared costs." : "They’re then shared at the other kind’s share of their date.") } }
        }
        .onAppear { into = (others.first(where: \.isUsual) ?? others.first)?.id ?? "Private" }
    }

    private func delete() async -> Bool {
        var question = Question("deleteKind", id: kind.id)
        question.other = into
        return await ledger.change(question)
    }
}
