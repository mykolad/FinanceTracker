import SwiftUI

/// Settings, Data and lock: where the data is, what protects it, and when the app asks again.
struct DataSettings: View {
    enum Dialog: Identifiable {
        case encrypt, turnOff, change, face(Bool), move(URL, FolderLook), unlock, seal
        var id: String {
            switch self {
            case .encrypt: "encrypt"
            case .turnOff: "turnOff"
            case .change: "change"
            case .face: "face"
            case .move: "move"
            case .unlock: "unlock"
            case .seal: "seal"
            }
        }
    }

    @Environment(Ledger.self) private var ledger
    @State private var dialog: Dialog?
    @State private var isPicking = false
    @State private var isLeaving = false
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
                choice("OneDrive", !OneDrive.isReady ? Folders.whyNoCloud : ledger.isInOneDrive ? "In a folder of its own, in Apps" : "Shared with a Windows PC. You sign in with Microsoft, and the app gets one folder of its own.", isChosen: ledger.isInOneDrive) { if !ledger.isInOneDrive { useOneDrive() } }.disabled(!OneDrive.isReady)
                let chosen = ledger.isInOneDrive ? nil : folder
                choice(chosen.map { "\(URL(filePath: $0).lastPathComponent), the folder you chose" } ?? "A folder you choose", chosen == nil ? "In another cloud service, for example, to share it with your other devices" : "\(Words.tap) to choose another one", isChosen: chosen != nil) { isPicking = true }
                choice("Only on this \(Words.device)", "", isChosen: folder == nil) { if folder != nil { isLeaving = true } }
                if let needs = data?.needs { ask(needs) }
                if ledger.isInOneDrive, [.signIn, .otherAccount].contains(ledger.oneDriveProblem) {
                    AskRow(text: ledger.oneDriveProblem == .signIn ? "OneDrive needs you to sign in" : "This is another OneDrive", detail: ledger.oneDriveProblem?.errorDescription ?? "") { Button("Sign in…") { Task { await ledger.signInAgain() } } }
                        .listRowInsets(EdgeInsets())
                }
            } header: { Text("Where your data lives") } footer: { Text(whereNote) }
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
                    Button("Lock now") { Task { await ledger.lock() } }
                }
            } header: { Text("Lock") } footer: {
                Text(isEncrypted ? "Nobody can reset the passphrase for you. Keep it somewhere safe." : "Without it, whoever can read this \(Words.device)’s files\(folder == nil ? "" : " or the folder") can read your payments.")
            }
            .disabled(isBusy)
        }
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

    private var whereNote: String {
        if isBusy { return "Writing your data there…" }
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
