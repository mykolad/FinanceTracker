import SwiftUI

/// What opens over the list or the details for one payment, or for several.
enum PaymentDialog: Identifiable {
    case add, change(Payment), split(Payment), newEvent(Set<String>), regular(Payment)

    var id: String {
        switch self {
        case .add: "add"
        case .change(let payment): "change " + payment.id
        case .split(let payment): "split " + payment.id
        case .newEvent: "event"
        case .regular(let payment): "regular " + payment.id
        }
    }
}

extension View {
    func paymentDialogs(_ dialog: Binding<PaymentDialog?>) -> some View { modifier(PaymentDialogs(dialog: dialog)) }
}

struct PaymentDialogs: ViewModifier {
    @Binding var dialog: PaymentDialog?

    func body(content: Content) -> some View {
        content.sheet(item: $dialog) { dialog in
            switch dialog {
            case .add: TypedPaymentSheet(known: nil)
            case .change(let payment): TypedPaymentSheet(known: payment)
            case .split(let payment): SplitSheet(payment: payment)
            case .newEvent(let ids): EventSheet(first: ids.sorted()).presentationSizing(.form)
            case .regular(let payment): MarkSheet(start: payment.id).presentationSizing(.form)
            }
        }
    }
}

/// Marks a payment as regular, or opens the one it belongs to.
struct RegularButton: View {
    @Environment(Ledger.self) private var ledger
    let payment: Payment
    @Binding var dialog: PaymentDialog?

    var body: some View {
        if payment.repeats == "yes" {
            Button("Open in Regular payments", systemImage: Place.regular.symbol) { ledger.open(.regular(payment.id), on: .regular) }
        } else if payment.repeats == "can" {
            Button("Mark as regular payment…", systemImage: Place.regular.symbol) { dialog = .regular(payment) }
        }
    }
}

/// The events, as the choices of a menu.
struct EventChoices: View {
    @Environment(Ledger.self) private var ledger
    let ids: Set<String>
    var isIn = true
    var selected: String?
    @Binding var dialog: PaymentDialog?

    var body: some View {
        ForEach(ledger.state.events) { event in
            Button { Task { await ledger.put(ids, inEvent: event.id) } } label: {
                if event.id == selected { Label(event.name, systemImage: "checkmark") } else { Text(event.name) }
            }
        }
        Divider()
        Button("New event…", systemImage: "plus") { dialog = .newEvent(ids) }
        if isIn { Button("No event", systemImage: "xmark") { Task { await ledger.put(ids) } } }
    }
}

/// A sheet with Cancel, a title and one button that does it.
struct SheetFrame<Content: View>: View {
    @Environment(\.dismiss) private var dismiss
    @Environment(Ledger.self) private var ledger
    let title: String
    var cancel = "Cancel"
    /// Without one there is only the button that closes it.
    let action: String?
    let isReady: Bool
    let run: () async -> Bool
    @ViewBuilder let content: () -> Content
    // Pressed twice, it would do it twice, such as add the same payment again.
    @State private var isRunning = false

    var body: some View {
        NavigationStack {
            Form { content() }
                .formStyle(.grouped)
                .navigationTitle(title)
                #if !os(macOS)
                .navigationBarTitleDisplayMode(.inline)
                #endif
                .toolbar {
                    ToolbarItem(placement: .cancellationAction) { Button(cancel) { dismiss() } }
                    if let action {
                        ToolbarItem(placement: .confirmationAction) {
                            Button(action) {
                                guard !isRunning else { return }
                                isRunning = true
                                Task { if await run() { dismiss() } else { isRunning = false } }
                            }
                            .disabled(!isReady || isRunning)
                        }
                    }
                }
        }
        .onAppear { ledger.openSheets += 1 }
        .onDisappear { ledger.openSheets = max(0, ledger.openSheets - 1) }
        .alert("That didn’t work", isPresented: Binding { ledger.error != nil } set: { if !$0 { ledger.error = nil } }) { Button("OK") {} } message: { Text(ledger.error ?? "") }
        #if os(macOS)
        .frame(minWidth: 520, minHeight: 380)
        #endif
    }
}

/// A category as a button that opens the list.
struct CategoryButton: View {
    @State private var isPicking = false
    let payment: Payment?
    let choice: CategoryChoice?
    let pick: (CategoryChoice) -> Void

    var body: some View {
        Button { isPicking = true } label: {
            HStack(spacing: 8) {
                if let choice {
                    CategoryIcon(name: choice.icon).foregroundStyle(Color.secondary).frame(width: 26)
                    VStack(alignment: .leading, spacing: 0) {
                        if !choice.group.isEmpty { Text(choice.group).font(.caption).foregroundStyle(Color.secondary) }
                        Text(choice.name).foregroundStyle(Color.primary)
                    }
                } else {
                    Text("Choose a category").foregroundStyle(Color.accent)
                }
                Image(systemName: "chevron.up.chevron.down").imageScale(.small).foregroundStyle(Color.secondary)
            }
            .lineLimit(1).contentShape(.rect)
        }
        .buttonStyle(.borderless)
        .popover(isPresented: $isPicking) {
            CategoryPicker(payment: payment, selected: choice?.id) { found in
                isPicking = false
                pick(found)
            }
        }
    }
}

// MARK: - Split

struct SplitSheet: View {
    struct Line: Identifiable {
        let id = UUID()
        var choice: CategoryChoice?
        var tag: String?
        var amount = ""
        var was: Int?
    }

    @Environment(Ledger.self) private var ledger
    @State private var lines: [Line] = []
    /// The first line can be below zero, such as a discount, only where it was so before.
    @State private var restBefore: Decimal?
    let payment: Payment

    private var total: Decimal { abs(Decimal(string: payment.all) ?? 0) }
    private var rest: Decimal { lines.dropFirst().reduce(total) { $0 - (Words.typed($1.amount) ?? 0) } }
    private var isReady: Bool {
        lines.count > 1 && lines.allSatisfy { $0.choice != nil } && lines.dropFirst().allSatisfy { (Words.typed($0.amount) ?? 0) != 0 } && (rest > 0 || (rest < 0 && rest == restBefore))
    }

    var body: some View {
        SheetFrame(title: "Split payment", action: "Split", isReady: isReady, run: split) {
            Section {
                ForEach($lines) { line in
                    let isFirst = line.id == lines.first?.id
                    HStack(spacing: 12) {
                        CategoryButton(payment: payment, choice: line.wrappedValue.choice) { line.wrappedValue.choice = $0 }
                        Spacer(minLength: 8)
                        if !ledger.state.tags.isEmpty {
                            Picker("Tag", selection: line.tag) {
                                ForEach(ledger.state.tags) { Label($0.name, systemImage: $0.symbol).tag(Optional($0.id)) }
                            }
                            .pickerStyle(.menu).labelsHidden().fixedSize()
                        }
                        if isFirst {
                            VStack(alignment: .trailing, spacing: 0) {
                                Text(Words.amount("\(rest)", payment.currency)).foregroundStyle(rest > 0 || rest == restBefore ? Color.primary : .red)
                                Text("what is left").font(.caption).foregroundStyle(.secondary)
                            }
                            .monospacedDigit().frame(width: 96, alignment: .trailing)
                        } else {
                            AmountField(text: line.amount).textFieldStyle(.roundedBorder).frame(width: 96)
                        }
                    }
                    .deleteDisabled(isFirst || lines.count <= 2)
                }
                .onDelete { lines.remove(atOffsets: $0) }
                Button("Add a line", systemImage: "plus") { lines.append(Line(tag: lines.first?.tag)) }
            } header: {
                HStack { Text(payment.title); Spacer(); Text(Words.amount(payment.all, payment.currency)).monospacedDigit() }.font(.headline).foregroundStyle(Color.primary).textCase(nil)
            } footer: {
                Text(rest > 0 || rest == restBefore ? "The first line always gets what the others leave." : "The other lines leave nothing for the first one.")
            }
            if payment.lines > 0 {
                Section { RemoveSplit(payment: payment) }
            }
        }
        .task { await fill() }
    }

    private func fill() async {
        guard lines.isEmpty else { return }
        let saved = payment.lines > 0 ? await ledger.extra(of: payment)?.lines ?? [] : []
        if saved.isEmpty {
            let its = payment.categoryId.map { CategoryChoice(id: $0, group: payment.group, name: payment.category, icon: payment.icon, strength: 0) }
            let tag = payment.tag ?? ledger.state.tags.first?.id
            lines = [Line(choice: its, tag: tag), Line(tag: tag)]
        } else {
            restBefore = Decimal(string: saved[0].amount)
            lines = saved.enumerated().map { at, line in Line(choice: line.categoryId.map { CategoryChoice(id: $0, group: line.group, name: line.name, icon: line.icon, strength: 0) }, tag: line.tag, amount: line.amount, was: at) }
        }
    }

    private func split() async -> Bool {
        await ledger.split(payment, into: lines.map { SplitWish(categoryId: $0.choice?.id ?? "", tag: $0.tag, amount: Words.typed($0.amount).map { "\($0)" }, was: $0.was) })
    }
}

private struct RemoveSplit: View {
    @Environment(\.dismiss) private var dismiss
    @Environment(Ledger.self) private var ledger
    let payment: Payment

    var body: some View {
        Button("Remove the split", role: .destructive) {
            dismiss()
            Task { await ledger.join(payment) }
        }
    }
}

struct AmountField: View {
    @Binding var text: String

    var body: some View {
        TextField("Amount", text: $text, prompt: Text(verbatim: "0.00")).labelsHidden().multilineTextAlignment(.trailing).monospacedDigit()
            #if !os(macOS)
            .keyboardType(.decimalPad)
            #endif
    }
}

// MARK: - Typed in

struct TypedPaymentSheet: View {
    @Environment(Ledger.self) private var ledger
    @State private var isPaid = true
    @State private var amount = ""
    @State private var what = ""
    @State private var date = Date.now
    @State private var choice: CategoryChoice?
    @State private var usual: String?
    /// Only what the user picked. The usual tag goes with the category.
    @State private var tag: String?
    @FocusState private var isOnAmount: Bool
    /// The one that is changed, or nil for a new one.
    let known: Payment?

    private var sum: Decimal { Words.typed(amount) ?? 0 }
    private var typed: TypedPayment {
        TypedPayment(id: known?.id, date: Words.stored(date), what: what.trimmingCharacters(in: .whitespaces), amount: "\(isPaid ? -sum : sum)", category: known == nil ? choice?.id : nil, tag: tag)
    }

    var body: some View {
        SheetFrame(title: known == nil ? "Add a transaction" : "Change this transaction", action: known == nil ? "Add" : "Save", isReady: sum > 0 && typed.what != "", run: { await ledger.save(typed) }) {
            Section {
                Picker("Direction", selection: $isPaid) { Text("Paid").tag(true); Text("Received").tag(false) }.pickerStyle(.segmented).labelsHidden()
            }
            Section {
                LabeledContent("Amount") { AmountField(text: $amount).focused($isOnAmount) }
                LabeledContent("What for") { TextField("What for", text: $what, prompt: Text(isPaid ? "Eggs from the farm" : "Birthday money")).labelsHidden().multilineTextAlignment(.trailing) }
                DatePicker("Date", selection: $date, in: ...max(Date.now, date), displayedComponents: .date)
            }
            if known == nil {
                Section {
                    LabeledContent("Category") { CategoryButton(payment: nil, choice: choice) { (choice, tag) = ($0, nil) } }
                    if let usual {
                        Picker("Tag", selection: Binding { tag ?? usual } set: { tag = $0 }) { ForEach(ledger.state.tags) { Text($0.name).tag($0.id) } }.pickerStyle(.segmented).labelsHidden()
                    }
                }
            }
            Section {} footer: {
                Text("For what is in no bank statement, such as cash. It is kept in an account called Cash." + (isPaid ? " If the cash came from an ATM, file that withdrawal as a transfer between your own accounts, or the money counts twice." : ""))
            }
        }
        .onAppear {
            if let known {
                (isPaid, amount, what, date) = (known.all.hasPrefix("-"), known.all.replacing("-", with: ""), known.title, Words.day(stored: known.date))
            }
            isOnAmount = true
        }
        // Money that came in for something else than it was paid for has another category.
        .onChange(of: isPaid) { if known == nil { (choice, tag, usual) = (nil, nil, nil) } }
        .task(id: "\(choice?.id ?? "") \(what) \(isPaid)") { usual = known == nil && isPaid && choice != nil ? await ledger.usualTag(of: typed) : nil }
    }
}
