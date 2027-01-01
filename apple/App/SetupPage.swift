import SwiftUI
import UniformTypeIdentifiers

/// The questions before the first statement. The C# code (SetupPage.cs) keeps the answers.
struct SetupPage: View {
    enum Step: Int { case welcome, data, name, sharing, goal, known }
    enum Location: Hashable { case cloud, oneDrive, folder, device }

    @Environment(Ledger.self) private var ledger
    @State private var step = Step.welcome
    @State private var isBusy = false
    @State private var problem = ""

    @State private var location: Location?
    @State private var folder: URL?
    @State private var found: FolderLook?
    @State private var cloudFound: FolderLook?
    @State private var driveFound: FolderLook?
    @State private var isPicking = false
    @State private var isEncrypting = false
    @State private var passphrase = ""
    @State private var again = ""
    @FocusState private var isOnPassphrase: Bool
    @State private var usesFace = Keys.face != nil

    @State private var name = ""
    @State private var otherName = ""
    @State private var shares: Bool?
    @State private var partner = ""
    @State private var mine = "1/2"
    @State private var shared: Set<String> = []
    @State private var goal = 0

    private static let device = Words.device

    var body: some View {
        ScrollViewReader { scroll in ScrollView {
            VStack(alignment: .leading, spacing: 20) {
                switch step {
                case .welcome: welcome
                case .data: data
                case .known: known
                case .name: names
                case .sharing: sharing
                case .goal: goals
                }
                if !problem.isEmpty { Text(problem).foregroundStyle(Color.decideText).padding(.horizontal, 16).accessibilityAddTraits(.updatesFrequently) }
            }
            .frame(maxWidth: 528, alignment: .leading).padding(.horizontal, 24).padding(.top, 40).padding(.bottom, 24)
            .frame(maxWidth: .infinity)
        }
        .scrollBounceBehavior(.basedOnSize)
        // The keyboard leaves little room on an iPad held sideways, and the system only makes sure of the line that is typed in.
        #if !os(macOS)
        .onReceive(NotificationCenter.default.publisher(for: UIResponder.keyboardDidShowNotification)) { _ in
            if isOnPassphrase { withAnimation { scroll.scrollTo("passphrase", anchor: .bottom) } }
        }
        #endif
        }
        .safeAreaInset(edge: .top) { bar }
        .safeAreaInset(edge: .bottom) { buttons }
        .background(Color.page, ignoresSafeAreaEdges: .all)
        .animation(.snappy, value: step)
        .animation(.snappy, value: shares)
        .fileImporter(isPresented: $isPicking, allowedContentTypes: [.folder]) { result in
            guard case .success(let url) = result else { return }
            Task { await use(url) }
        }
        .onChange(of: needsPassphrase) { isOnPassphrase = needsPassphrase }
        .task { cloudFound = await ledger.lookAtCloud() }
        .onAppear(perform: fill)
        #if TRIAL
        .task {
            guard let at = SelfCheck.word(after: "--step"), let number = Int(at), let next = Step(rawValue: number) else { return }
            (step, location, name, otherName, shares, partner, mine, goal) = (next, .device, "YOUR NAME", "Y. NAME", true, "Maya", "3/5", 10)
            if SelfCheck.has("--encrypt") { (isEncrypting, passphrase, again) = (true, "correct horse battery", "correct horse battery") }
        }
        #endif
    }

    // What another try or the other device said already.
    private func fill() {
        guard let known = ledger.setup else { return }
        (name, otherName) = (known.names.first ?? "", known.names.dropFirst().first ?? "")
        (shares, partner, mine, goal) = (known.shares, known.partner, known.mine ?? "1/2", known.goal ?? 0)
        shared = Set(known.categories.filter(\.isShared).map(\.id))
    }

    // MARK: Around the steps

    private var bar: some View {
        HStack {
            if step != .welcome {
                Button("Back", systemImage: "chevron.left") { back() }.labelStyle(.iconOnly).buttonStyle(.glass).buttonBorderShape(.circle).keyboardShortcut(.cancelAction)
            }
            Spacer()
            if step == .name || step == .sharing { Button("Skip") { next() }.buttonStyle(.glass) }
        }
        .controlSize(.large).disabled(isBusy).padding(.horizontal, 20).padding(.top, 12).frame(minHeight: 56)
    }

    private var buttons: some View {
        VStack(spacing: 14) {
            Button { Task { await go() } } label: {
                Group { if isBusy { ProgressView() } else { Text(action).fontWeight(.semibold) } }.frame(maxWidth: .infinity, minHeight: 34)
            }
            .buttonStyle(.borderedProminent).buttonBorderShape(.capsule).controlSize(.large).tint(.mainButton).keyboardShortcut(.defaultAction).disabled(!isComplete || isBusy)
            if step == .welcome { Button("I already use Offworld Budget") { step = .known }.buttonStyle(.borderless) }
        }
        .frame(maxWidth: 340).padding(.horizontal, 24).padding(.top, 12).padding(.bottom, 24).frame(maxWidth: .infinity).background(Color.page)
    }

    private var action: String {
        if [.data, .known].contains(step), needsPassphrase, passphrase.isEmpty { return "Enter the passphrase first" }
        return switch step {
        case .welcome: "Get started"
        case .known: "Open"
        case .goal: "Finish and import"
        default: "Continue"
        }
    }

    private var isComplete: Bool {
        switch step {
        case .welcome, .goal: true
        case .data: location != nil && (location == .device || place != nil) && (needsPassphrase ? !passphrase.isEmpty : !isEncrypting || (passphrase.count >= 10 && passphrase == again))
        case .known: place != nil && (!needsPassphrase || !passphrase.isEmpty)
        case .name: !name.trimmingCharacters(in: .whitespaces).isEmpty
        case .sharing: shares == false || (shares == true && !partner.trimmingCharacters(in: .whitespaces).isEmpty)
        }
    }

    private func back() {
        problem = ""
        step = switch step {
        case .sharing: .name
        case .goal: .sharing
        case .name: .data
        default: .welcome
        }
    }

    private func next() {
        problem = ""
        step = switch step {
        case .welcome: .data
        case .data: .name
        case .name: .sharing
        default: .goal
        }
    }

    private func go() async {
        problem = ""
        isBusy = true
        defer { isBusy = false }
        switch step {
        case .welcome: next()
        case .data, .known:
            do {
                try await ledger.place(at: place, isKnown: step == .known, passphrase: needsPassphrase || isEncrypting ? passphrase : nil, usesFace: usesFace)
                (passphrase, again) = ("", "")
                // Settings come with the data, so a second device is asked nothing.
                if step == .known || ledger.setup?.isAnswered == true || look?.hasData == true { await ledger.finishSetup() } else { fill(); next() }
            } catch {
                problem = error.localizedDescription
            }
        case .name: if await ledger.save(names: [name, otherName]) { next() }
        case .sharing: if await ledger.save(sharing: SharingWish(shares: shares == true, partner: partner, mine: mine, categories: Array(shared))) { next() }
        case .goal: if await ledger.save(goal: goal == 0 ? nil : goal) { await ledger.finishSetup() }
        }
    }

    private func title(_ text: String, _ below: String = "", number: Int? = nil) -> some View {
        VStack(alignment: .leading, spacing: 4) {
            if let number { Text("Step \(number) of 4").font(.subheadline).foregroundStyle(.secondary) }
            Text(text).font(.largeTitle.bold()).accessibilityAddTraits(.isHeader)
            if !below.isEmpty { Text(below).foregroundStyle(.secondary) }
        }
        .fixedSize(horizontal: false, vertical: true)
    }

    private func hint(_ text: String) -> some View { Text(text).font(.footnote).foregroundStyle(.secondary).padding(.horizontal, 16).padding(.top, -10) }

    // MARK: Welcome

    private var welcome: some View {
        VStack(alignment: .leading, spacing: 24) {
            AppMark()
            title("Offworld Budget", "A private budget for your household. See where your money goes and what you put aside.")
            promise("lock", "Private", "No account, no bank login, no server of ours.")
            promise("folder", "Sorted for you", "Payments go into categories, and it learns from your choices.")
            promise("calendar", "Month by month", "Spending, saving and what you share with somebody.")
        }
        .padding(.top, 20)
    }

    private func promise(_ symbol: String, _ title: String, _ text: String) -> some View {
        HStack(alignment: .top, spacing: 16) {
            Image(systemName: symbol).font(.title2).foregroundStyle(Color.accent).frame(width: 32).accessibilityHidden(true)
            VStack(alignment: .leading, spacing: 2) { Text(title).fontWeight(.semibold); Text(text).foregroundStyle(.secondary) }
        }
        .accessibilityElement(children: .combine)
    }

    // MARK: Where the data is

    private var place: URL? { location == .cloud ? Folders.cloud : location == .oneDrive ? ledger.oneDrive : location == .folder ? folder : nil }
    private var look: FolderLook? { location == .cloud ? cloudFound : location == .oneDrive ? driveFound : location == .folder ? found : nil }
    private var needsPassphrase: Bool { look?.isEncrypted == true }

    @ViewBuilder private var data: some View {
        title("Where should your data live?", number: 1)
        Card {
            ChoiceRow(title: "iCloud", detail: Folders.cloud == nil ? Folders.whyNoCloud : "The same data on your iPad and Mac", isChosen: location == .cloud) { location = .cloud }.disabled(Folders.cloud == nil)
            Divider().padding(.horizontal, 16)
            ChoiceRow(title: "OneDrive", detail: !OneDrive.isReady ? Folders.whyNoCloud : driveFound == nil ? "Shared with Offworld Budget on a Windows PC. You sign in with Microsoft, and the app gets one folder of its own." : driveFolder, isChosen: location == .oneDrive) { useOneDrive() }.disabled(!OneDrive.isReady)
            Divider().padding(.horizontal, 16)
            ChoiceRow(title: folder.map { "\($0.lastPathComponent), the folder you chose" } ?? "A folder you choose", detail: "In another cloud service, for example, to share it with your other devices", isChosen: location == .folder) {
                if folder == nil || location == .folder { isPicking = true }
                location = .folder
            }
            Divider().padding(.horizontal, 16)
            ChoiceRow(title: "Only on this \(Self.device)", detail: "Nothing is copied anywhere. If you lose the \(Self.device), you lose the data.", isChosen: location == .device) { location = .device }
        }
        if let now = ledger.connecting { ConnectingCard(now: now) }
        if needsPassphrase { passphraseCard } else if look?.hasData == true { hint("Your data is already here. Continue to use it.") }
        else if location == .oneDrive, driveFound != nil { hint("There is no data of Offworld Budget in this folder yet. If you use it on a Windows PC, check there which folder it uses.") }
        if !needsPassphrase || Keys.face != nil { Card {
            if !needsPassphrase {
                Toggle("Encrypt with a passphrase", isOn: $isEncrypting).padding(.horizontal, 16).frame(minHeight: 50)
                if isEncrypting {
                    Divider().padding(.horizontal, 16)
                    secure("Passphrase", $passphrase, "At least 10 characters")
                    Divider().padding(.horizontal, 16)
                    secure("Again", $again, "")
                }
            }
            if let face = Keys.face {
                if !needsPassphrase { Divider().padding(.horizontal, 16) }
                Toggle("Open with \(face)", isOn: $usesFace).padding(.horizontal, 16).frame(minHeight: 50)
            }
        } }
        hint(needsPassphrase || isEncrypting ? "Nobody can reset the passphrase for you. Keep it somewhere safe." + (usesFace ? "" : " You type it each time you open the app.") : "Without it, whoever can open the file can read it.")
    }

    @ViewBuilder private var known: some View {
        title("Where is your data?", "From your Mac, another iPad or a Windows PC.")
        Card {
            ChoiceRow(title: "iCloud", detail: Folders.cloud == nil ? Folders.whyNoCloud : cloudFound?.hasData == true ? "Your data is here" : "Nothing found in this iCloud account yet.", isChosen: location == .cloud) { location = .cloud }
                .disabled(Folders.cloud == nil || cloudFound?.hasData != true)
            Divider().padding(.horizontal, 16)
            ChoiceRow(title: "OneDrive", detail: !OneDrive.isReady ? Folders.whyNoCloud : driveFound == nil ? "Sign in with Microsoft to look there" : driveFound?.hasData == true ? "Your data is here" : "No data of Offworld Budget found in \(driveFolder) yet", isChosen: location == .oneDrive) { useOneDrive() }
                .disabled(!OneDrive.isReady)
            Divider().padding(.horizontal, 16)
            ChoiceRow(title: folder?.lastPathComponent ?? "Choose the folder…", detail: folder == nil ? "The one that Offworld Budget uses on your other device" : found?.hasData == true ? "Your data is here" : "No data of Offworld Budget found here yet", isChosen: location == .folder && folder != nil) {
                isPicking = true
            }
        }
        if let now = ledger.connecting { ConnectingCard(now: now) }
        if needsPassphrase { passphraseCard }
        if let face = Keys.face { Card { Toggle("Open with \(face)", isOn: $usesFace).padding(.horizontal, 16).frame(minHeight: 50) } }
    }

    /// The one thing left to do, so it stands out from the choices around it.
    private var passphraseCard: some View {
        VStack(alignment: .leading, spacing: 12) {
            Label("Enter your passphrase", systemImage: "lock").font(.title3.weight(.semibold)).accessibilityAddTraits(.isHeader)
            Text("Your data is encrypted. It opens with the passphrase you chose on your other device. Nobody can reset it for you.").foregroundStyle(.secondary).fixedSize(horizontal: false, vertical: true)
            SecureField("Passphrase", text: $passphrase).textFieldStyle(.plain).focused($isOnPassphrase).onSubmit { if isComplete, !isBusy { Task { await go() } } }
                .padding(.horizontal, 16).frame(height: 50).background(Color.page, in: .rect(cornerRadius: 14))
                .overlay { RoundedRectangle(cornerRadius: 14).strokeBorder(Color.accent, lineWidth: 2) }
        }
        .padding(16).frame(maxWidth: .infinity, alignment: .leading).background(Color.card, in: .rect(cornerRadius: 24)).id("passphrase")
    }

    private var driveFolder: String { "Apps › \(ledger.oneDriveName)" }

    private func useOneDrive() {
        problem = ""
        if driveFound?.hasData == true { location = .oneDrive; return }
        isBusy = true
        Task {
            defer { isBusy = false }
            do { driveFound = try await ledger.signInToOneDrive(); location = .oneDrive } catch { problem = error as? OneDrive.Problem == .cancelled ? "" : error.localizedDescription }
        }
    }

    private func use(_ url: URL) async {
        (folder, location, found, problem) = (url, .folder, nil, "")
        do { found = try await ledger.look(at: url) } catch { problem = error.localizedDescription }
    }

    private func secure(_ label: String, _ text: Binding<String>, _ prompt: String) -> some View {
        HStack {
            Text(label)
            SecureField(label, text: text, prompt: Text(prompt)).textFieldStyle(.plain).multilineTextAlignment(.trailing).labelsHidden()
        }
        .padding(.horizontal, 16).frame(minHeight: 50)
    }

    // MARK: Name

    @ViewBuilder private var names: some View {
        title("Your name on bank statements", "Then moves between your own accounts don’t count as spending.", number: 2)
        Card {
            written("Name", $name, "YOUR NAME")
            Divider().padding(.horizontal, 16)
            written("Also written", $otherName, "Y. NAME")
        }
        hint("It stays with your data. Look at a transfer between your accounts to see how your bank writes it.")
    }

    private func written(_ label: String, _ text: Binding<String>, _ prompt: String) -> some View {
        HStack {
            Text(label)
            TextField(label, text: text, prompt: Text(prompt)).textFieldStyle(.plain).multilineTextAlignment(.trailing).labelsHidden().autocorrectionDisabled()
        }
        .padding(.horizontal, 16).frame(minHeight: 50)
    }

    // MARK: Sharing

    @ViewBuilder private var sharing: some View {
        title("Do you share costs with somebody?", "The app can then work out who owes whom.", number: 3)
        Card {
            ChoiceRow(title: "Yes, some costs are shared", isChosen: shares == true) { shares = true }
            Divider().padding(.horizontal, 16)
            ChoiceRow(title: "No, I budget alone", isChosen: shares == false) { shares = false }
        }
        if shares == true {
            Card {
                written("Their name", $partner, "Maya")
                Divider().padding(.horizontal, 16)
                HStack {
                    Text("Your share")
                    Spacer()
                    Picker("Your share", selection: $mine) {
                        Text("Half").tag("1/2")
                        ForEach(["3/5", "2/3", "1/3"] + (["1/2", "3/5", "2/3", "1/3"].contains(mine) ? [] : [mine]), id: \.self) { Text($0).tag($0) }
                    }
                    .pickerStyle(.segmented).labelsHidden().fixedSize()
                }
                .padding(.horizontal, 16).frame(minHeight: 50)
            }
            hint("Only a name. You never import their statements.")
            CardTitle("Usually shared")
            Card {
                Flowing(spacing: 8) {
                    ForEach(ledger.setup?.categories ?? []) { category in
                        let isOn = shared.contains(category.id)
                        Button { if isOn { shared.remove(category.id) } else { shared.insert(category.id) } } label: {
                            HStack(spacing: 8) { CategoryIcon(name: category.icon); Text(category.name) }
                                .foregroundStyle(isOn ? Color.accent : .primary).padding(.horizontal, 14).frame(minHeight: 44)
                                .background(isOn ? Color.accent.opacity(0.14) : Color.gray.opacity(0.14), in: .capsule)
                                .overlay { if isOn { Capsule().strokeBorder(Color.accent, lineWidth: 1.5) } }.contentShape(.capsule)
                        }
                        .buttonStyle(.plain).accessibilityAddTraits(isOn ? .isSelected : [])
                    }
                }
                .padding(16)
            }
            hint("You can change it for each category and each payment later.")
        }
    }

    // MARK: Goal

    @ViewBuilder private var goals: some View {
        title("How much do you want to invest?", "Each month, as a part of your income. Summary shows how far you are.", number: 4)
        Card {
            ForEach([0, 5, 10, 15, 20] + ([0, 5, 10, 15, 20].contains(goal) ? [] : [goal]), id: \.self) { percent in
                if percent != 0 { Divider().padding(.horizontal, 16) }
                ChoiceRow(title: percent == 0 ? "No goal" : "\(percent)% of income", isChosen: goal == percent) { goal = percent }
            }
        }
    }
}

/// What the app does while somebody waits for it, and how far it is.
struct ConnectingCard: View {
    let now: Ledger.Connecting

    var body: some View {
        VStack(alignment: .leading, spacing: 10) {
            HStack(spacing: 12) {
                if now.total == 0 { ProgressView() }
                Text(now.text).fontWeight(.semibold)
            }
            if now.total > 0 {
                ProgressView(value: Double(now.done), total: Double(now.total)).tint(.accent)
                Text("\(now.done) of \(Words.count(now.total, "file", "files")). Only the first time takes this long.").font(.subheadline).foregroundStyle(.secondary).monospacedDigit()
            }
        }
        .padding(16).frame(maxWidth: .infinity, alignment: .leading).background(Color.card, in: .rect(cornerRadius: 24)).accessibilityElement(children: .combine)
    }
}

/// A line to choose, with a tick.
struct ChoiceRow: View {
    @Environment(\.isEnabled) private var isEnabled
    let title: String
    var detail = ""
    let isChosen: Bool
    let choose: () -> Void

    var body: some View {
        Button(action: choose) {
            HStack(spacing: 12) {
                VStack(alignment: .leading, spacing: 2) {
                    Text(title).foregroundStyle(isEnabled ? Color.primary : .secondary)
                    if !detail.isEmpty { Text(detail).font(.subheadline).foregroundStyle(.secondary) }
                }
                .multilineTextAlignment(.leading)
                Spacer(minLength: 8)
                if isChosen { Image(systemName: "checkmark").fontWeight(.semibold).foregroundStyle(Color.accent) }
            }
            .padding(.horizontal, 16).padding(.vertical, 8).frame(minHeight: 48)
        }
        .buttonStyle(LineStyle()).accessibilityAddTraits(isChosen ? .isSelected : [])
    }
}

/// Beside each other, and on the next line where there is no room left.
struct Flowing: Layout {
    var spacing: CGFloat = 8

    func sizeThatFits(proposal: ProposedViewSize, subviews: Subviews, cache: inout Void) -> CGSize {
        let width = proposal.width ?? .infinity
        let places = places(width, subviews)
        let bottom = zip(places, subviews).map { $0.y + $1.sizeThatFits(.unspecified).height }.max() ?? 0
        return CGSize(width: width.isFinite ? width : zip(places, subviews).map { $0.x + $1.sizeThatFits(.unspecified).width }.max() ?? 0, height: bottom)
    }

    func placeSubviews(in bounds: CGRect, proposal: ProposedViewSize, subviews: Subviews, cache: inout Void) {
        for (place, view) in zip(places(bounds.width, subviews), subviews) {
            view.place(at: CGPoint(x: bounds.minX + place.x, y: bounds.minY + place.y), proposal: ProposedViewSize(width: min(view.sizeThatFits(.unspecified).width, bounds.width), height: nil))
        }
    }

    private func places(_ width: CGFloat, _ subviews: Subviews) -> [CGPoint] {
        var (x, y, height): (CGFloat, CGFloat, CGFloat) = (0, 0, 0)
        return subviews.map { view in
            let size = view.sizeThatFits(.unspecified)
            if x > 0, x + size.width > width { (x, y, height) = (0, y + height + spacing, 0) }
            defer { (x, height) = (x + size.width + spacing, max(height, size.height)) }
            return CGPoint(x: x, y: y)
        }
    }
}
