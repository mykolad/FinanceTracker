import SwiftUI

struct PaymentRow: View {
    @Environment(Ledger.self) private var ledger
    let payment: Payment
    @Binding var picking: String?
    /// Nil while the user isn't selecting.
    var isChosen: Bool?

    var body: some View {
        HStack(alignment: .top, spacing: 14) {
            if let isChosen {
                Image(systemName: isChosen ? "checkmark.circle.fill" : "circle").font(.title2).foregroundStyle(isChosen ? Color.accent : .secondary)
                    .accessibilityLabel(isChosen ? "Selected" : "Not selected")
            }
            Group {
                if payment.asks != nil { Image(systemName: "exclamationmark.triangle").foregroundStyle(Color.decideText) }
                else if payment.isPayingBack { Image(systemName: "arrow.turn.up.left") }
                else if payment.lines > 0 { Image(systemName: "arrow.branch") }
                else { CategoryIcon(name: payment.icon) }
            }
            .font(.title3).foregroundStyle(.secondary).frame(width: 28).padding(.top, 2).accessibilityHidden(true)
            VStack(alignment: .leading, spacing: 6) {
                HStack(alignment: .firstTextBaseline, spacing: 8) {
                    Text(payment.title).lineLimit(1)
                    if !payment.second.isEmpty { Text(payment.second).font(.subheadline).foregroundStyle(.secondary).lineLimit(1) }
                }
                secondLine
            }
            Spacer(minLength: 12)
            VStack(alignment: .trailing, spacing: 6) {
                Text(payment.toAccount == nil ? Words.amount(payment.amount, payment.currency, signed: true) : Words.amount(payment.amount.replacing("-", with: ""), payment.currency))
                    .foregroundStyle(payment.toAccount == nil && !payment.amount.hasPrefix("-") ? Color.moneyIn : .primary)
                if let part = payment.partnerPart, let partner = ledger.state.partner { Text("\(partner) \(Words.amount(part, payment.currency))").font(.subheadline).foregroundStyle(.secondary) }
            }
            .monospacedDigit().lineLimit(1).fixedSize()
        }
        .frame(minHeight: 52)
        .contentShape(.rect)
        // The row whose details are open has a light background, so its text stays dark.
        .foregroundStyle(Color.primary, Color.secondary)
        .environment(\.backgroundProminence, .standard)
    }

    @ViewBuilder private var secondLine: some View {
        switch payment.asks {
        case "category":
            ViewThatFits(in: .horizontal) {
                HStack { guesses }
                VStack(alignment: .leading) { guesses }
            }
        case "transfer":
            question("Looks like a transfer to your own account", "Transfer", "Not a transfer") { await ledger.answer(payment, isTransfer: $0) }
        case "payingBack":
            question(payment.amount.hasPrefix("-") ? "Is it you paying \(ledger.state.partner ?? "") back?" : "Is it \(ledger.state.partner ?? "") paying you back?", "Paying back", "Something else") { await ledger.answer(payment, isPayingBack: $0) }
        default:
            HStack(spacing: 14) {
                categoryButton
                if let tag = payment.tag, let name = payment.tagName { small(name, AppState.Tag.symbol(tag)) }
                if payment.how == "suggested" { HStack(spacing: 5) { Text("Suggested"); StrengthBars(strength: payment.strength) } }
                if payment.how == "you" { small("You", "person") }
                if payment.how == "confirmed" { small("Confirmed", "checkmark") }
                if let event = payment.event { small(event, "airplane") }
                if let to = payment.toAccount { Text("\(payment.account) → \(to)").lineLimit(1) }
            }
            .font(.subheadline).foregroundStyle(.secondary)
        }
    }

    private func small(_ text: String, _ symbol: String) -> some View {
        HStack(spacing: 4) { Image(systemName: symbol).imageScale(.small); Text(text).lineLimit(1) }
    }

    private var categoryButton: some View {
        Button { picking = payment.id } label: {
            HStack(spacing: 4) {
                if !payment.group.isEmpty { Text(payment.group + " ›").foregroundStyle(Color.secondary) }
                // The category is what the row is about, so its group gives way first.
                Text(payment.category).layoutPriority(1).foregroundStyle(Color.primary).fontWeight(.medium)
                Image(systemName: "chevron.up.chevron.down").imageScale(.small).foregroundStyle(Color.secondary)
            }
            .lineLimit(1)
        }
        .layoutPriority(1)
        .buttonStyle(.borderless).disabled(payment.lines > 0 || payment.isPayingBack)
        .popover(isPresented: isPicking) { CategoryPicker(payment: payment) { choice in
            picking = nil
            Task { await ledger.file(payment, as: choice.id) }
        } }
    }

    @ViewBuilder private var guesses: some View {
        ForEach(isChosen == nil ? payment.guesses : []) { guess in
            Button { Task { await ledger.file(payment, as: guess.id) } } label: { HStack(spacing: 6) { CategoryIcon(name: guess.icon); Text(guess.name) }.lineLimit(1).foregroundStyle(Color.primary) }
        }
        .buttonStyle(GuessStyle())
        Button(payment.guesses.isEmpty || isChosen != nil ? "Choose a category…" : "Other…") { picking = payment.id }
            .foregroundStyle(Color.accent)
            .buttonStyle(GuessStyle())
            .popover(isPresented: isPicking) { CategoryPicker(payment: payment) { choice in
            picking = nil
            Task { await ledger.file(payment, as: choice.id) }
        } }
    }

    private func question(_ text: String, _ yes: String, _ no: String, answer: @escaping (Bool) async -> Void) -> some View {
        VStack(alignment: .leading, spacing: 8) {
            Text(text).font(.subheadline).foregroundStyle(Color.decideText)
            HStack {
                Button(yes) { Task { await answer(true) } }
                Button(no) { Task { await answer(false) } }
            }
            .buttonStyle(GuessStyle())
        }
    }

    private var isPicking: Binding<Bool> { Binding { picking == payment.id } set: { if !$0, picking == payment.id { picking = nil } } }
}
