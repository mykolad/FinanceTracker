import SwiftUI

/// Settings, Data and lock: where the data is, what protects it, and when the app asks again.
struct DataSettings: View {
    enum Dialog: Identifiable {
        case encrypt, turnOff, change, face(Bool), move(URL, FolderLook), unlock, seal, restore, reset
        var id: String {
            switch self {
            case .encrypt: "encrypt"
            case .turnOff: "turnOff"
            case .change: "change"
            case .face: "face"
            case .move: "move"
            case .unlock: "unlock"
            case .seal: "seal"
            case .restore: "restore"
            case .reset: "reset"
            }
        }
    }

    @Environment(Ledger.self) private var ledger
    @State private var dialog: Dialog?
    @State private var isPicking = false
    @State private var isLeaving = false
    @State private var kept: Snapshots?
    @State private var isNewInOneDrive: FolderLook?
    @State private var isBusy = false
    @State private var asksForOwner = Folders.asksForOwner
    @AppStorage(Folders.patienceKey) private var patience = Folders.usualPatience

    private var data: SetupAnswer.Place? { ledger.setup?.data }
    private var isEncrypted: Bool { data?.isEncrypted == true }
    private var folder: String? { data?.folder }
    private var opensWithFace: Bool { isEncrypted ? data?.way == "face" : asksForOwner }

    var body: some View {
        SettingsForm {
            Section {
                choice("iCloud", Folders.cloud == nil ? Folders.whyNoCloud : "The same data on your iPad and Mac", isChosen: false) {}.disabled(Folders.cloud == nil)
                choice("OneDrive", !OneDrive.isReady ? Folders.whyNoCloud : ledger.isInOneDrive ? "In a folder of its own, in Apps" : "Shared with a Windows PC. You sign in with Microsoft, and the app gets one folder of its own.", isChosen: ledger.isInOneDrive) { if !ledger.isInOneDrive { useOneDrive() } else if data?.waiting != nil { putAgain() } }.disabled(!OneDrive.isReady)
                let chosen = ledger.isInOneDrive ? nil : folder
                choice(chosen.map { "\(URL(filePath: $0).lastPathComponent), the folder you chose" } ?? "A folder you choose", chosen == nil ? "In another cloud service, for example, to share it with your other devices" : "\(Words.tap) to choose another one", isChosen: chosen != nil) { isPicking = true }
                choice("Only on this \(Words.device)", "", isChosen: folder == nil) { if folder != nil { isLeaving = true } }
                if isBusy, let now = ledger.connecting { ConnectingCard(now: now).listRowInsets(EdgeInsets()) }
                if let needs = data?.needs { ask(needs) }
                if ledger.isInOneDrive, [.signIn, .otherAccount].contains(ledger.oneDriveProblem) {
                    AskRow(text: ledger.oneDriveProblem == .signIn ? "OneDrive needs you to sign in" : "This is another OneDrive", detail: ledger.oneDriveProblem?.errorDescription ?? "") { Button("Sign in…") { Task { await ledger.signInAgain() } } }
                        .listRowInsets(EdgeInsets())
                }
            } header: { Text("Where your data lives") } footer: { Text(whereNote) }
            .disabled(isBusy)
            Section {
                Button("Take a snapshot") { Task { await ledger.takeSnapshot(); kept = await ledger.snapshots() } }
                if kept?.snapshots.isEmpty == false { Button("Go back to a snapshot…") { dialog = .restore } }
            } header: { Text("Snapshots") } footer: { Text(snapshotNote) }
            .disabled(isBusy)
            Section {
                Button("Reset all data…", role: .destructive) { dialog = .reset }
            } footer: {
                Text(folder == nil ? "Deletes everything in the app on this \(Words.device), so that you can start again." : "Deletes everything in the app, on this \(Words.device) and on every other device that uses \(ledger.isInOneDrive ? "your OneDrive" : "this folder").")
            }
            .disabled(isBusy)
            Section {
                Toggle("Encrypt with a passphrase", isOn: Binding { isEncrypted } set: { dialog = $0 ? .encrypt : .turnOff })
                if isEncrypted { Button("Change passphrase…") { dialog = .change } }
                if let face = Keys.face ?? (opensWithFace ? "Face ID" : nil) { Toggle("Open with \(face)", isOn: Binding { opensWithFace } set: { setFace($0) }) }
                if isEncrypted || asksForOwner {
                    Picker("Ask again", selection: $patience) {
                        Text("Right away").tag(0)
                        Text("After 1 minute").tag(60)
                        Text("After 5 minutes").tag(300)
                        Text("After 15 minutes").tag(900)
                    }
                    Button("Lock now") { Task { await ledger.lock(isByHand: true) } }
                }
            } header: { Text("Lock") } footer: {
                Text(isEncrypted ? "Nobody can reset the passphrase for you. Keep it somewhere safe." : "Without it, whoever can read this \(Words.device)’s files\(folder == nil ? "" : " or the folder") can read your payments.")
            }
            .disabled(isBusy)
        }
        .task(id: ledger.version) { kept = await ledger.snapshots() }
        .fileImporter(isPresented: $isPicking, allowedContentTypes: [.folder]) { result in
            guard case .success(let url) = result else { return }
            Task { await use(url) }
        }
        .confirmationDialog("Keep your data only on this \(Words.device)?", isPresented: $isLeaving, titleVisibility: .visible) {
            Button("Only on this \(Words.device)") { Task { await working { await ledger.move(to: nil, passphrase: nil) } } }
        } message: { Text("What you change here no longer goes to the folder. The files in it stay, and your other devices go on with them.") }
        // A folder that the user's PC doesn't use would take the data and share it with nobody.
        .confirmationDialog("Put your data into Apps › \(ledger.oneDriveName) in OneDrive?", isPresented: Binding { isNewInOneDrive != nil } set: { if !$0 { isNewInOneDrive = nil } }, titleVisibility: .visible, presenting: isNewInOneDrive) { look in
            Button("Put it there") {
                guard let url = ledger.oneDrive else { return }
                if isEncrypted { dialog = .move(url, look) } else { Task { await working { await ledger.move(to: url, passphrase: nil) } } }
            }
            Button("Cancel", role: .cancel) { Task { await ledger.forgetOneDrive() } }
        } message: { _ in Text("There is no data of Offworld Budget in this folder yet. If you use it on a Windows PC, check there which folder it uses.") }
        .sheet(item: $dialog) { sheet($0) }
        #if TRIAL
        .onAppear { if SelfCheck.has("--pass") { dialog = .change } }
        #endif
    }

    private func choice(_ title: String, _ detail: String, isChosen: Bool, choose: @escaping () -> Void) -> some View {
        ChoiceRow(title: title, detail: detail, isChosen: isChosen, choose: choose).listRowInsets(EdgeInsets())
    }

    private func useOneDrive() {
        isBusy = true
        Task {
            defer { isBusy = false }
            do {
                let look = try await ledger.signInToOneDrive()
                guard let url = ledger.oneDrive else { return }
                if !look.hasData { isNewInOneDrive = look } else if look.isEncrypted || isEncrypted { dialog = .move(url, look) } else { _ = await ledger.move(to: url, passphrase: nil) }
            } catch { if error as? OneDrive.Problem != .cancelled { ledger.error = error.localizedDescription } }
        }
    }

    private var snapshotNote: String {
        guard let kept, let last = kept.snapshots.first else { return "A snapshot keeps all your data as it is now, so that you can go back to it. The app also takes one before you import." }
        return "\(Words.count(kept.snapshots.count, "snapshot", "snapshots")), the last from \(Words.moment(last.made)). The app also takes one before you import, and keeps the latest \(kept.imports) of those.\(folder == nil ? "" : " Your other devices can use them too.")"
    }

    // What becomes of the other devices.
    private func elsewhere(_ what: String) -> String {
        if folder == nil { return "Sync is off, so this is about this \(Words.device) only." }
        return ledger.syncNeeds == nil ? "\(what) the next time they sync, also those that are off or locked now." : "\(what) the next time they sync. Sync waits for your answer above first."
    }

    private var whereNote: String {
        if isBusy { return ledger.connecting == nil ? "Writing your data there…" : "" }
        guard folder != nil else { return "Nothing is copied anywhere. If you lose the \(Words.device), you lose the data." }
        if ledger.isInOneDrive, let problem = ledger.oneDriveProblem {
            // The line above it says so then.
            return [.signIn, .otherAccount].contains(problem) ? "" : problem.errorDescription ?? ""
        }
        if let waiting = data?.waiting { return waiting }
        let isReadable = isEncrypted && data?.isFolderEncrypted == false && data?.needs == nil
        return (ledger.syncedAt.map { "Last synced at \($0.formatted(date: .omitted, time: .shortened))." } ?? "Not synced yet.") + (isReadable ? " The folder isn’t encrypted." : "")
    }

    /// What the folder waits for. Until then nothing goes there.
    @ViewBuilder private func ask(_ needs: String) -> some View {
        SwiftUI.Group {
            switch needs {
            case "passphrase": AskRow(text: "The folder needs its passphrase", detail: "Another device encrypted it. Until you enter the passphrase, nothing goes there or comes from there.") { Button("Enter passphrase…") { dialog = .unlock } }
            case "emptied":
                AskRow(text: "Your files aren’t in the folder any more", detail: "Somebody may have emptied it, or they are still on their way. Until you say so, nothing goes there.") { Button("Put my data there") { putAgain() } }
            case "newer": AskRow(text: "Update the app on this \(Words.device)", detail: "A newer version encrypted the folder.") {}
            default:
                AskRow(text: needs == "readable" ? "Did you stop encrypting the folder?" : "The folder isn’t encrypted", detail: needs == "readable" ? "It says that it isn’t encrypted any more. If that wasn’t you, encrypt it again." : "Until you say whether to encrypt it, nothing goes there.") {
                    Button("Encrypt…") { dialog = .seal }
                    Button("Go on without") { Task { await working { await ledger.answer(Question("goOnReadable")) } } }
                }
            }
        }
        .listRowInsets(EdgeInsets())
    }

    private func working(_ work: () async -> Bool) async {
        isBusy = true
        _ = await work()
        isBusy = false
    }

    private func use(_ url: URL) async {
        do {
            let look = try await ledger.look(at: url)
            // A readable folder needs no word, as long as nothing encrypted would go there.
            if look.isEncrypted || isEncrypted { dialog = .move(url, look) } else { await working { await ledger.move(to: url, passphrase: nil) } }
        } catch { ledger.error = error.localizedDescription }
    }

    private func putAgain() {
        guard let url = ledger.isInOneDrive ? ledger.oneDrive : folder.map({ URL(filePath: $0) }) else { return }
        Task {
            await ledger.attempt {
                let look = try await ledger.look(at: url)
                if look.isEncrypted || isEncrypted { dialog = .move(url, look) } else { await working { await ledger.move(to: url, passphrase: nil) } }
            }
        }
    }

    private func setFace(_ isOn: Bool) {
        if isEncrypted { dialog = .face(isOn); return }
        Task {
            // Whoever finds the app open can't take the lock off.
            switch await Keys.isOwner() {
            case .secret: Folders.asksForOwner = isOn
            case .cancelled: break
            case .failed(let why): ledger.error = why
            }
            asksForOwner = Folders.asksForOwner
        }
    }

    @ViewBuilder private func sheet(_ dialog: Dialog) -> some View {
        let (face, inFolder) = (Keys.face ?? "Face ID", folder != nil)
        switch dialog {
        case .encrypt where data?.isFolderEncrypted == true:
            PassphraseSheet(title: "Encrypt your data", action: "Encrypt", note: "The folder is encrypted already. After this the data on this \(Words.device) is too, with the same passphrase.", canUseFace: true) { await encrypt($0, usesFace: $2) }
        case .encrypt:
            PassphraseSheet(title: "Encrypt your data", action: "Encrypt", isNew: true, hasNow: false,
                note: "\(inFolder ? "Your other devices ask for it once. " : "")Nobody can reset it for you, and without it the data is lost. Excel files you export stay readable.", canUseFace: true) { await encrypt($1, usesFace: $2) }
        case .seal:
            PassphraseSheet(title: "Encrypt the folder", action: "Encrypt", isNew: !isEncrypted, hasNow: isEncrypted,
                note: isEncrypted ? "The folder gets the passphrase that you have now. Your other devices ask for it once." : "Your data on this \(Words.device) is encrypted too. Nobody can reset the passphrase for you.", canUseFace: !isEncrypted) { await encrypt(isEncrypted ? $0 : $1, usesFace: $2) }
        case .turnOff:
            PassphraseSheet(title: "Turn off encryption?", action: "Turn off", note: "The data is written again so that \(inFolder ? "anybody who can open the folder" : "whoever has a copy of it") can read it.") { now, _, _ in
                var question = Question("stopEncrypting")
                question.passphrase = now
                let hadFace = opensWithFace
                guard await ledger.answer(question) else { return false }
                // The device goes on asking, though there is no key any more for it to hand out.
                Folders.asksForOwner = hadFace && Keys.face != nil
                asksForOwner = Folders.asksForOwner
                return true
            }
        case .change:
            PassphraseSheet(title: "Change passphrase", action: "Change", isNew: true, note: "\(inFolder ? "Your other devices ask for the new one the next time they open the data. " : "")Nobody can reset it for you.") { now, next, _ in
                var question = Question("changePassphrase")
                (question.passphrase, question.next) = (now, next)
                return await ledger.answer(question)
            }
        case .face(let isOn):
            PassphraseSheet(title: isOn ? "Open with \(face)?" : "Open with the passphrase only?", action: isOn ? "Use \(face)" : "Use the passphrase", note: isOn ? "The passphrase works too." : "The app then asks for it every time.") { now, _, _ in
                var question = Question("setWay")
                question.passphrase = now
                if isOn {
                    guard let secret = Keys.makeFace() else { ledger.error = "This \(Words.device) didn’t keep a key for \(face)."; return false }
                    question.secret = secret
                }
                return await ledger.answer(question)
            }
        case .move(let url, let look):
            PassphraseSheet(title: url == ledger.oneDrive ? "OneDrive" : url.lastPathComponent, action: "Use this folder", note: look.isEncrypted ? "This folder is encrypted. Enter its passphrase, which then opens the data on this \(Words.device) too." : "Your data is encrypted, and so is what goes into this folder. Enter your passphrase to go on.") { now, _, _ in
                await ledger.move(to: url, passphrase: now)
            }
        case .restore:
            RestoreSheet(kept: $kept, isShared: folder != nil, elsewhere: elsewhere("Your other devices get the same data")) { snapshot, file in Task { await working { await ledger.replaceData(with: snapshot, file: file); return true } } }
        case .reset:
            ResetSheet(days: kept?.days ?? 30, isShared: folder != nil, elsewhere: elsewhere("Your other devices are emptied too,")) { withSnapshots in Task { await working { await ledger.replaceData(with: nil, withSnapshots: withSnapshots); return true } } }
        case .unlock:
            PassphraseSheet(title: "The folder is encrypted", action: "Open", note: "Enter the passphrase that you chose on your other device. The data on this \(Words.device) has the same one after that.") { now, _, _ in
                var question = Question("unlockFolder")
                question.passphrase = now
                return await ledger.answer(question)
            }
        }
    }

    private func encrypt(_ passphrase: String, usesFace: Bool) async -> Bool {
        var question = Question("encryptData")
        question.passphrase = passphrase
        if usesFace, !isEncrypted, Keys.face != nil {
            guard let secret = Keys.makeFace() else { ledger.error = "This \(Words.device) didn’t keep a key for \(Keys.face ?? "Face ID"). Turn that off to go on."; return false }
            question.secret = secret
        }
        guard await ledger.answer(question) else { return false }
        // The key itself asks from now on.
        Folders.asksForOwner = false
        asksForOwner = false
        return true
    }
}

/// Which snapshot to go back to. They can be deleted here too.
private struct RestoreSheet: View {
    @Environment(Ledger.self) private var ledger
    @State private var chosen: Snapshots.Snapshot?
    @State private var deleting: Snapshots.Snapshot?
    @State private var isFetching = false
    @Binding var kept: Snapshots?
    /// With the user's other devices.
    let isShared: Bool
    let elsewhere: String
    let restore: (Snapshots.Snapshot, URL?) -> Void

    // Another device's has to come first, and the sheet stays until it is here.
    private func fetch() async -> Bool {
        guard let chosen else { return false }
        isFetching = true
        defer { isFetching = false }
        do { restore(chosen, try await ledger.file(of: chosen)); return true } catch { ledger.error = error.localizedDescription; return false }
    }

    var body: some View {
        SheetFrame(title: "Go back to a snapshot", action: "Go back", isReady: chosen != nil && !isFetching, run: fetch) {
            if isFetching { Section { HStack(spacing: 12) { ProgressView(); Text("Getting the snapshot…") } } }
            Section {
                ForEach(kept?.snapshots ?? []) { snapshot in
                    HStack {
                        Button { chosen = snapshot } label: {
                            HStack(spacing: 12) {
                                Image(systemName: chosen == snapshot ? "checkmark.circle.fill" : "circle").foregroundStyle(chosen == snapshot ? Color.accent : .secondary).accessibilityHidden(true)
                                VStack(alignment: .leading, spacing: 2) {
                                    Text(Words.moment(snapshot.made)).foregroundStyle(Color.primary)
                                    Text(Self.what(snapshot)).font(.subheadline).foregroundStyle(.secondary)
                                    Text(Self.why(snapshot)).font(.subheadline).foregroundStyle(.secondary)
                                    if snapshot.file != nil { Text(snapshot.isThere ? "From another device" : "From another device, still on its way").font(.subheadline).foregroundStyle(.secondary) }
                                }
                                Spacer(minLength: 8)
                            }
                            .contentShape(.rect)
                        }
                        .buttonStyle(.plain).accessibilityAddTraits(chosen == snapshot ? .isSelected : [])
                        Button("Delete the snapshot of \(Words.moment(snapshot.made))", systemImage: "trash") { deleting = snapshot }.labelStyle(.iconOnly).buttonStyle(.borderless).foregroundStyle(Color.secondary)
                    }
                }
                if kept?.snapshots.isEmpty == true { Text("There are no snapshots any more.").foregroundStyle(.secondary) }
            } header: {
                Text("Everything in the app will be as it was then. Later changes and imports are gone.\(isShared ? " All your devices share these snapshots, so one you delete goes on each." : "")").textCase(nil)
            } footer: {
                Text(elsewhere + (kept?.isToKeep == true ? "\n\nWhat there is now is kept as a snapshot for \(kept?.days ?? 30) days." : ""))
            }
        }
        .alert("Delete this snapshot?", isPresented: Binding { deleting != nil } set: { if !$0 { deleting = nil } }, presenting: deleting) { snapshot in
            Button("Delete", role: .destructive) {
                Task {
                    await ledger.delete(snapshot)
                    if chosen == snapshot { chosen = nil }
                    kept = await ledger.snapshots()
                }
            }
            Button("Cancel", role: .cancel) {}
        } message: { Text("It is from \(Words.moment($0.made)). Nothing brings it back.") }
    }

    private static func what(_ snapshot: Snapshots.Snapshot) -> String {
        let count = Words.count(snapshot.transactions, "transaction", "transactions")
        guard let from = snapshot.from, let to = snapshot.to else { return count }
        return "\(count), \(Words.range(from, to))\(from.prefix(4) == to.prefix(4) ? " \(to.prefix(4))" : "")"
    }

    private static func why(_ snapshot: Snapshots.Snapshot) -> String {
        switch snapshot.why {
        case "you": "Yours"
        case "reset": "Automatic, before you reset your data"
        case "import": "Automatic, before an import"
        case "restore": "Automatic, before you went back to a snapshot"
        case "resetElsewhere": "Automatic, before a reset on another device"
        default: "Automatic, before another device went back to a snapshot"
        }
    }
}

/// Deletes all the data, and the snapshots only when that is asked for.
private struct ResetSheet: View {
    @State private var withSnapshots = false
    let days: Int
    /// With the user's other devices.
    let isShared: Bool
    let elsewhere: String
    let reset: (Bool) -> Void

    var body: some View {
        SheetFrame(title: "Reset all data?", action: "Reset", isReady: true, run: { reset(withSnapshots); return true }) {
            Section { Text("This deletes your transactions, categories, rules, events, notes, files and the choices you made in Settings. The app then starts as new.\n\n\(elsewhere)") }
            Section {
                Toggle(isShared ? "Delete all snapshots too, on every device" : "Delete all snapshots too", isOn: $withSnapshots)
            } footer: {
                Text(withSnapshots ? "Nothing is kept, so there is no way back." : "What was there is kept as a snapshot for \(days) days\(isShared ? ", on each device its own" : ""). Earlier snapshots stay too.")
            }
        }
    }
}

/// The passphrase in use, a new one, or both.
private struct PassphraseSheet: View {
    @State private var now = ""
    @State private var next = ""
    @State private var again = ""
    @State private var usesFace = Keys.face != nil
    @State private var isBusy = false
    @FocusState private var isTyping: Bool
    let title, action: String
    var isNew = false
    var hasNow = true
    let note: String
    var canUseFace = false
    /// The one in use, the new one, and whether the device's own lock opens it too.
    let run: (String, String, Bool) async -> Bool

    private static let shortest = 10
    private var isReady: Bool { !isBusy && (!hasNow || !now.isEmpty) && (!isNew || (next.count >= Self.shortest && next == again)) }

    var body: some View {
        SheetFrame(title: title, action: action, isReady: isReady, run: { await go() }) {
            if hasNow { Section { box(isNew ? "Now" : "Passphrase", $now, "").focused($isTyping) } footer: { if !isNew { Text(note) } } }
            if isNew {
                Section { box(hasNow ? "New" : "Passphrase", $next, "Several words are best"); box("Again", $again, "") } footer: {
                    Text(!next.isEmpty && next.count < Self.shortest ? "Use at least \(Self.shortest) characters. A few words are easy to remember." : !again.isEmpty && next != again ? "The two aren’t the same yet." : note)
                }
            }
            if canUseFace, let face = Keys.face { Section { Toggle("Open with \(face)", isOn: $usesFace) } }
        }
        .onAppear { isTyping = true }
    }

    private func box(_ name: String, _ text: Binding<String>, _ prompt: String) -> some View {
        LabeledContent(name) { SecureField(name, text: text, prompt: Text(prompt)).labelsHidden().multilineTextAlignment(.trailing) }
    }

    private func go() async -> Bool {
        isBusy = true
        defer { isBusy = false }
        return await run(now, next, usesFace)
    }
}
