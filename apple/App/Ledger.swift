import SwiftUI

/// The app's data as the screens see it. One month counts for the whole app.
@MainActor @Observable
final class Ledger {
    enum Tab: String { case money, transfers }
    enum Phase: Equatable { case opening, locked(way: String), setup, ready }

    private(set) var phase = Phase.opening
    let suggester = Suggester()
    /// What the setup asks, and where the data is.
    private(set) var setup: SetupAnswer?

    private(set) var state = AppState(months: [], undo: nil, partner: nil, tags: [], toReview: 0, events: [])
    private(set) var page: TransactionsAnswer?
    private(set) var month = ""
    /// The pages that can show a year show the one that the month is in.
    var isYear = false
    private(set) var tab = Tab.money
    private(set) var onlyReview = true
    /// What the list is put together by. Nil is by day.
    private(set) var groupBy: String?
    private(set) var filter: Filter?
    /// Goes up with every change, so that what is shown of one payment is read again.
    private(set) var version = 0
    private(set) var groups: [Categories.Group] = []
    private(set) var imports = Imports(files: [], new: 0, toReview: 0, suggested: 0, reviewMonths: [], reviewTab: "", newestMonth: nil)
    private(set) var banks: [Banks.Bank] = []
    /// How many files are being read now.
    private(set) var reading = 0
    private(set) var addedAt = Date.now
    /// A page that something else than the sidebar opens.
    var goTo: Place?
    /// What that page is to open, which takes it and forgets it.
    var opening: Opening?

    enum Opening: Equatable { case payment(String), rule(String), ruleFrom(payment: String), rules(String), category(String), event(String), regular(String), bank }

    func open(_ what: Opening, on place: Place) { (opening, goTo) = (what, place) }

    /// In its month and tab, with the details open.
    func open(payment id: String) async {
        struct Where: Decodable { let id, month, tab: String }
        await attempt {
            let its = try await Core.shared.ask(Question("whereIs", id: id), as: Where.self)
            isYear = false
            (month, tab, filter, groupBy, onlyReview) = (its.month, Tab(rawValue: its.tab) ?? .money, nil, nil, false)
            try await load()
            open(.payment(its.id), on: .transactions)
        }
    }
    var isChoosingFiles = false
    var error: String?
    /// Says an error itself while it is open, as nothing can come up behind it.
    var openSheets = 0 { didSet { Core.hold(isHeld) } }
    /// What is typed outside a sheet and not saved yet.
    var unsaved: Set<UUID> = [] { didSet { Core.hold(isHeld) } }
    private var isHeld: Bool { openSheets > 0 || !unsaved.isEmpty }
    /// The page that is open.
    var place = Place.transactions
    /// The payments in Transactions that are open or ticked, which the menu bar is about.
    var selected: Set<String> = []
    var requested: AppCommands.Request?

    /// One tag or one category, not both.
    struct Filter: Equatable { let name: String; var tag, category: String? }

    private var isStarted = false

    /// Once for all windows, as they show the same. Another one may not take away the files or the import of the first.
    func start() {
        guard !isStarted else { return }
        isStarted = true
        Task {
            for folder in [Folders.rules, Folders.copies, Folders.statements, Folders.reports] { try? FileManager.default.removeItem(at: folder) }
            await open()
            await keepInSync()
        }
    }

    /// Opens the data, or says how it is locked.
    /// - Parameter isOwner: The device has just recognised its owner, which is all there is to ask where the data isn't encrypted.
    /// - Returns: False when what was given doesn't open it.
    @discardableResult func open(passphrase: String? = nil, secret: String? = nil, isOwner: Bool = false) async -> Bool {
        struct Opened: Decodable { let isLocked: Bool; let way: String? }
        #if TRIAL
        if let way = SelfCheck.word(after: "--locked") { phase = .locked(way: way); return false }
        #endif
        if Folders.asksForOwner, !isOwner, passphrase == nil, secret == nil { phase = .locked(way: "owner"); return false }
        isUnlocking = true
        defer { isUnlocking = false }
        await closing?.value
        var isOpen = false
        await attempt {
            var question = Question("open", folder: Folders.data.path)
            (question.deviceKey, question.passphrase, question.secret) = (Keys.device(), passphrase, secret)
            let opened = try await Core.shared.ask(question, as: Opened.self)
            if opened.isLocked { self.phase = .locked(way: opened.way ?? "passphrase"); return }
            isOpen = true
            #if TRIAL
            // For the pictures: the months that the design was drawn with.
            if SelfCheck.has("--sample") { try await Core.shared.tell(Question("sample", folder: Folders.data.path)) }
            if SelfCheck.has("--ready") { try await Core.shared.tell(Question("finishSetup")) }
            #endif
            let setup = try await Core.shared.ask(Question("setup"), as: SetupAnswer.self)
            await self.take(setup)
            if setup.data.folder != nil { try await self.reopenFolder() }
            if setup.isDone { try await self.begin() } else { self.phase = .setup }
        }
        return isOpen
    }

    private func begin() async throws {
        let newest = try await Core.shared.ask(Question("state", month: "2026-01"), as: AppState.self).months.last
        // After it was locked, it goes on where it was left.
        if month.isEmpty { month = newest ?? String(Words.stored(.now).prefix(7)) }
        if newest == nil { goTo = .importing }
        banks = try await Core.shared.ask(Question("banks"), as: Banks.self).banks
        groups = try await Core.shared.ask(Question("categoriesFor"), as: Categories.self).groups
        try await openMonth()
        phase = .ready
        Task { await syncIfOpen() }
    }

    // MARK: Setup and lock

    /// The setup asks again only once this went well, so what is wrong is thrown.
    func place(at folder: URL?, isKnown: Bool, passphrase: String?, usesFace: Bool) async throws {
        // Only made now, as an earlier one opens the data that is encrypted already.
        let isNew = setup?.data.isEncrypted != true && passphrase != nil
        let secret = isNew && usesFace && Keys.face != nil ? Keys.makeFace() : nil
        if isNew, usesFace, Keys.face != nil, secret == nil { throw CoreError(message: "This \(Words.device) didn’t keep a key for \(Keys.face ?? "Face ID"). Turn that off to go on.") }
        defer { connecting = nil }
        if let folder {
            try await bring(folder)
            connecting = Connecting(text: isKnown ? "Opening your data…" : "Setting up the folder…")
        }
        var question = Question("placeData")
        question.place = DataWish(folder: folder?.path, passphrase: passphrase, secret: secret, isKnown: isKnown)
        await take(try await Core.shared.ask(question, as: SetupAnswer.self))
        try await keepPlace(folder)
        // Encrypted data is opened by the key itself. Otherwise the device's own lock is asked.
        Folders.asksForOwner = usesFace && setup?.data.isEncrypted == false && Keys.face != nil
    }

    func look(at folder: URL) async throws -> FolderLook {
        try await bring(folder)
        return try await Core.shared.ask(Question("lookAt", folder: folder.path), as: FolderLook.self)
    }

    func lookAtCloud() async -> FolderLook? {
        guard let cloud = Folders.cloud else { return nil }
        return try? await look(at: cloud)
    }

    func save(names: [String]) async -> Bool {
        var question = Question("saveNames")
        question.names = names
        return await answer(question)
    }

    func save(sharing: SharingWish) async -> Bool {
        var question = Question("saveSharing")
        question.sharing = sharing
        return await answer(question)
    }

    func save(goal percent: Int?) async -> Bool {
        var question = Question("saveGoal")
        question.percent = percent
        return await answer(question)
    }

    func finishSetup() async {
        guard await answer(Question("finishSetup")) else { return }
        month = ""
        await attempt { try await self.begin() }
        if !state.months.isEmpty { goTo = .summary }
    }

    func answer(_ question: Question) async -> Bool {
        var isDone = false
        let isAboutEncryption = ["encryptData", "stopEncrypting", "changePassphrase", "goOnReadable", "unlockFolder"].contains(question.do)
        await attempt {
            // What another device has just done to the folder counts first. Without knowing that, the folder's encryption stays as it is.
            if self.isInOneDrive, isAboutEncryption { try await OneDrive.shared.fetch() }
            await self.take(try await Core.shared.ask(question, as: SetupAnswer.self)); isDone = true
        }
        return isDone
    }

    // MARK: Snapshots, and data that was replaced

    /// Says what became of the data, as the app begins again with what is there now.
    struct Notice: Equatable { let title, message: String; var hasSnapshots = false }
    var notice: Notice?
    private var isStartingAnew = false

    private func take(_ answer: SetupAnswer) async {
        let isNew = phase == .ready && setup.map { $0.generation != answer.generation } == true
        setup = answer
        if isNew { await startAnew() } else if !isStartingAnew { await Core.shared.know(generation: answer.generation) }
    }

    // All the data is another now, so no page may go on showing what there was, nor save what was typed there.
    private func startAnew() async {
        guard let setup else { return }
        isStartingAnew = true
        defer { isStartingAnew = false }
        (phase, page, filter, groupBy, isYear, tab, selected, opening) = (.opening, nil, nil, nil, false, .money, [], nil)
        // The pages close, and what they still want to save is refused, as the C# code is asked with the number of before.
        try? await Task.sleep(for: .milliseconds(400))
        await Core.shared.know(generation: setup.generation)
        month = ""
        await attempt { try await self.begin() }
        if !state.months.isEmpty { goTo = .transactions }
        let kept = await snapshots()
        let message = kept?.hasKept == true ? "What was on this \(Words.device) before is kept as a snapshot for \(kept?.days ?? 30) days." : ""
        notice = Notice(title: setup.replaced == "reset" ? "Your data was reset on another device" : setup.replaced == "restored" ? "Another device went back to a snapshot" : state.months.isEmpty ? "Your data was reset" : "You are back at the snapshot", message: message, hasSnapshots: kept?.snapshots.isEmpty == false)
    }

    func snapshots() async -> Snapshots? { try? await Core.shared.ask(Question("snapshots"), as: Snapshots.self) }
    func takeSnapshot() async { await attempt { try await Core.shared.tell(Question("takeSnapshot")) } }
    func delete(_ snapshot: Snapshots.Snapshot) async { await attempt { try await Core.shared.tell(Question("deleteSnapshot", id: snapshot.id)) } }

    /// Puts a snapshot, or nothing, in the place of all the data, here and on every device that syncs.
    /// - Parameters:
    ///   - file: From `file(of:)`.
    ///   - withSnapshots: With a reset, every snapshot goes too, on every device.
    func replaceData(with snapshot: Snapshots.Snapshot?, file: URL? = nil, withSnapshots: Bool = false) async {
        defer { if let file, isInOneDrive { try? FileManager.default.removeItem(at: file) } }
        // A sync that runs is about the data from before.
        while let syncing { await syncing.value }
        // It has to come after whatever another device has just done. Without a network it goes by what was there last.
        if isInOneDrive { try? await OneDrive.shared.fetch() }
        var question = snapshot.map { Question("restoreSnapshot", id: $0.id) } ?? Question("resetData", yes: withSnapshots)
        question.path = file?.path
        _ = await answer(question)
    }

    /// Another device's snapshot is only fetched when somebody goes back to it. Nil for one of this device.
    func file(of snapshot: Snapshots.Snapshot) async throws -> URL? {
        guard let name = snapshot.file, let folder = setup?.data.folder else { return nil }
        if isInOneDrive {
            guard let found = try await OneDrive.$isWatched.withValue(true, operation: { try await OneDrive.shared.get(name) }) else { throw CoreError(message: "This snapshot isn’t in your OneDrive yet. Try again later, or choose another one.") }
            return found
        }
        let file = URL(filePath: folder).appending(path: name)
        await SharedFolder.bring(file)
        return file
    }

    /// Whether something is asked for before the data shows.
    var canLock: Bool { phase == .ready && (Folders.asksForOwner || ["face", "passphrase"].contains(setup?.data.way)) }

    /// Whether the lock page may ask for the face by itself. It takes this away as it asks, so that it asks once.
    var mayAskForFace = true

    /// Neither the key nor a payment stays in the memory. Not while files are read, which would be cut off.
    /// - Parameter isByHand: Somebody wants it locked, and looking at the iPad must not open it again at once.
    func lock(isByHand: Bool = false) async {
        guard canLock, reading == 0 else { return }
        mayAskForFace = !isByHand
        let way = Folders.asksForOwner ? "owner" : setup?.data.way ?? "passphrase"
        (page, phase) = (nil, .locked(way: way))
        imports = Imports(files: [], new: 0, toReview: 0, suggested: 0, reviewMonths: [], reviewTab: "", newestMonth: nil)
        // Other devices may wait for what was changed here. Not for long, as the key is in the memory meanwhile, and not when somebody opens it again.
        let task = Task {
            var isSent = setup?.data.folder == nil
            if !isSent { Task { await sync(); isSent = true } }
            let end = ContinuousClock.now + .seconds(8)
            while !isSent, !isUnlocking, ContinuousClock.now < end { try? await Task.sleep(for: .milliseconds(100)) }
            await attempt { try await Core.shared.tell(Question("close")) }
            closing = nil
        }
        closing = task
        await task.value
    }

    private var closing: Task<Void, Never>?
    private var isUnlocking = false

    // MARK: The shared folder

    private(set) var syncedAt: Date?
    /// The copy of the user's OneDrive folder on this device, and what the folder is called there.
    private(set) var oneDrive: URL?
    private(set) var oneDriveName = ""
    /// Why OneDrive gets and brings nothing right now.
    private(set) var oneDriveProblem: OneDrive.Problem?
    var isInOneDrive: Bool { oneDrive != nil && setup?.data.folder == oneDrive?.path }

    /// What sync waits for the user to do, or nil.
    var syncNeeds: String? {
        if isInOneDrive, let problem = oneDriveProblem, [.signIn, .otherAccount].contains(problem) { return problem.errorDescription }
        return setup?.data.needs == nil ? nil : setup?.data.waiting ?? "The folder you chose needs an answer."
    }

    /// Asks for the account and looks at what is in the app's folder there. Nothing is written to it yet.
    func signInToOneDrive() async throws -> FolderLook {
        defer { connecting = nil }
        connecting = Connecting(text: "Waiting for you to sign in with Microsoft…")
        try await OneDrive.shared.signIn()
        connecting = Connecting(text: "Looking in your OneDrive…")
        let found = try await OneDrive.shared.open()
        (oneDrive, oneDriveName, oneDriveCopy) = (found.folder, found.called, found.name)
        await OneDrive.shared.use(found.folder)
        return try await look(at: found.folder)
    }

    /// The data stays where it is, and only the account is asked for again.
    func signInAgain() async {
        await attempt { do { try await OneDrive.shared.signIn() } catch OneDrive.Problem.cancelled {} }
        await sync()
    }

    private var oneDriveCopy: String?

    /// What the app does right now while somebody waits for it.
    struct Connecting: Equatable {
        let text: String
        var done = 0
        var total = 0
    }
    private(set) var connecting: Connecting?

    private func bring(_ folder: URL) async throws {
        if folder == oneDrive {
            defer { connecting = nil }
            connecting = Connecting(text: "Looking in your OneDrive…")
            return try await OneDrive.shared.fetch { done, total in
                await MainActor.run { self.connecting = Connecting(text: "Getting your data from OneDrive…", done: done, total: total) }
            }
        }
        Folders.hold(folder)
        await SharedFolder.fetch(folder)
    }

    // What the app needs to find the place at the next start. An account that isn't used any more is forgotten.
    private func keepPlace(_ folder: URL?) async throws {
        let isOneDrive = folder != nil && folder == oneDrive
        try await keepBookmark(isOneDrive ? nil : folder)
        var question = Question("keepLocal")
        (question.name, question.note) = ("oneDriveCopy", isOneDrive ? oneDriveCopy : nil)
        try await Core.shared.tell(question)
        if isOneDrive { await send() } else { await forgetOneDrive() }
    }

    func forgetOneDrive() async {
        guard oneDrive != nil else { return }
        (oneDrive, oneDriveCopy, oneDriveProblem) = (nil, nil, nil)
        await OneDrive.shared.use(nil)
        await OneDrive.shared.signOut()
        await OneDrive.close()
    }

    private func send() async {
        do { try await OneDrive.shared.send(); oneDriveProblem = nil } catch { oneDriveProblem = error as? OneDrive.Problem ?? .offline }
    }

    /// Later, in Settings. Nil is for this device only.
    func move(to folder: URL?, passphrase: String?) async -> Bool {
        // What was changed here last still goes to the place that the other devices know.
        if isInOneDrive, folder != oneDrive { await sync() }
        if let folder {
            var isThere = false
            await attempt { try await self.bring(folder); isThere = true }
            guard isThere else { return false }
        }
        var question = Question("moveData", folder: folder?.path)
        question.passphrase = passphrase
        guard await answer(question) else { return false }
        await attempt { try await self.keepPlace(folder); try await self.load() }
        syncedAt = folder == nil ? nil : .now
        return true
    }

    /// Every 15 seconds, as a cloud service doesn't always say when it has brought a file.
    private func keepInSync() async {
        while !Task.isCancelled {
            await syncIfOpen()
            try? await Task.sleep(for: .seconds(15))
        }
    }

    var isInFront = true
    private var syncing: Task<Void, Never>?
    private var isSyncDue = false

    func syncIfOpen() async { if phase == .ready { await sync() } }

    /// Somebody waits for this one, so they hear of it when it fails. A folder that needs an answer says so itself.
    func syncWhenAsked() async {
        await syncIfOpen()
        if isInOneDrive, syncNeeds == nil, let problem = oneDriveProblem { error = problem.errorDescription }
    }

    /// The app goes out of sight: what was changed is sent, and the folder isn't looked at any more, which the system asks for before the app sleeps.
    func leave() async {
        isInFront = false
        await sync()
        if !isInFront { SharedFolder.look(at: nil) }
    }

    /// One at a time. What was changed while one ran goes with the next.
    func sync() async {
        while let syncing { await syncing.value }
        let task = Task { await syncOnce(); syncing = nil }
        syncing = task
        await task.value
    }

    // A service brings several files at once.
    private func syncSoon() {
        guard !isSyncDue else { return }
        isSyncDue = true
        Task {
            try? await Task.sleep(for: .seconds(2))
            isSyncDue = false
            await syncIfOpen()
        }
    }

    private func syncOnce() async {
        guard let path = setup?.data.folder else { return SharedFolder.look(at: nil) }
        let isOneDrive = isInOneDrive
        if isOneDrive {
            SharedFolder.look(at: nil)
            // Without everything that is there, nothing is taken in or sent. It waits in the data.
            do { try await OneDrive.shared.fetch() } catch { oneDriveProblem = error as? OneDrive.Problem ?? .offline; return }
        } else {
            let folder = URL(filePath: path)
            if isInFront { SharedFolder.look(at: folder) { Task { @MainActor in self.syncSoon() } } }
            await SharedFolder.fetch(folder)
        }
        guard let received = await Core.sync(mayReplace: phase == .ready && !isHeld) else { return }
        if isOneDrive { await send() }
        // It can be closed by now.
        guard let now = try? await Core.shared.ask(Question("setup"), as: SetupAnswer.self) else { return }
        let before = setup?.generation
        await take(now)
        if setup?.data.waiting == nil, oneDriveProblem == nil { syncedAt = .now }
        if before != now.generation { return }
        if received > 0, phase == .ready { await attempt { try await self.load() } }
    }

    private func keepBookmark(_ folder: URL?) async throws {
        var question = Question("keepLocal")
        (question.name, question.note) = ("folderBookmark", try folder?.bookmarkData().base64EncodedString())
        try await Core.shared.tell(question)
    }

    // The app may use a folder outside its own only by the bookmark, and it can have moved.
    private func reopenFolder() async throws {
        struct Kept: Decodable { let value: String? }
        var question = Question("local"), isStale = false
        question.name = "oneDriveCopy"
        if let copy = try await Core.shared.ask(question, as: Kept.self).value {
            let folder = try await OneDrive.open(copy: copy)
            (oneDrive, oneDriveCopy) = (folder, copy)
            await OneDrive.shared.use(folder)
            // An update of the app can move all of its files.
            if folder.path != setup?.data.folder {
                try await Core.shared.tell(Question("folderIsAt", folder: folder.path))
                setup = try await Core.shared.ask(Question("setup"), as: SetupAnswer.self)
            }
            return
        }
        question.name = "folderBookmark"
        guard let kept = try await Core.shared.ask(question, as: Kept.self).value, let data = Data(base64Encoded: kept), let folder = try? URL(resolvingBookmarkData: data, bookmarkDataIsStale: &isStale) else { return }
        Folders.hold(folder)
        if folder.path != setup?.data.folder {
            try await Core.shared.tell(Question("connect", folder: folder.path))
            setup = try await Core.shared.ask(Question("setup"), as: SetupAnswer.self)
        }
        if isStale { try await keepBookmark(folder) }
    }

    // MARK: What is shown

    func show(month: String) async {
        self.month = month
        await attempt { try await self.openMonth() }
    }

    /// Between a month and its year, with the list as it opens.
    func showPeriod() async { await attempt { try await self.openMonth() } }

    func show(_ tab: Tab) async {
        self.tab = tab
        await attempt { try await self.openMonth() }
    }

    func show(onlyReview: Bool) async {
        self.onlyReview = onlyReview
        await attempt { try await self.load() }
    }

    func group(by: String?) async {
        groupBy = by
        await attempt { try await self.load() }
    }

    func show(only filter: Filter?) async {
        self.filter = filter
        await attempt { try await self.openMonth() }
    }

    /// The month before or after, also one without a statement between two that have one.
    func neighbour(_ step: Int) -> String? {
        guard let first = state.months.first, let last = state.months.last else { return nil }
        let next = Words.month(month, plus: step)
        return next >= first && next <= last ? next : nil
    }

    /// "2026-11", or "2026" while a year is shown.
    var period: String { isYear ? String(month.prefix(4)) : month }

    /// The same for the year before or after: the month of it that is nearest to the one of now.
    func neighbour(year step: Int) -> String? {
        guard let year = Int(month.prefix(4)) else { return nil }
        let months = state.months.filter { $0.hasPrefix("\(year + step)-") }
        return months.last { $0.suffix(2) <= month.suffix(2) } ?? months.first
    }

    // MARK: Summary

    func summary(_ period: String) async -> SummaryAnswer? {
        var answer: SummaryAnswer?
        await attempt { answer = try await Core.shared.ask(Question("summaryPage", month: period), as: SummaryAnswer.self) }
        return answer
    }

    func keep(_ choices: SummaryChoices) async {
        var question = Question("keepSummaryChoices")
        question.choices = choices
        await attempt { try await Core.shared.tell(question) }
    }

    /// What a figure is made of. A fact is about whole costs, whatever the page counts.
    func payments(behind what: String, in period: String, isFact: Bool = false) async -> SummaryPayments? {
        var question = Question("summaryPayments", month: period, yes: isFact)
        question.name = what
        // It can be gone after a change on the way.
        return try? await Core.shared.ask(question, as: SummaryPayments.self)
    }

    /// Makes the workbook, and says where it is or why there is none.
    func report(_ wish: ExportWish, ofEvent event: String? = nil) async -> Result<URL, any Error> {
        struct Answer: Decodable { let path: String }
        var question = Question(event == nil ? "exportReport" : "exportEvent", id: event, folder: Folders.reports.path)
        if event == nil { question.export = wish } else { question.mine = wish.mine }
        do { return .success(URL(filePath: try await Core.shared.ask(question, as: Answer.self).path)) } catch { return .failure(error) }
    }

    /// To what has no category yet.
    func sort(month: String) async {
        (tab, filter, groupBy) = (.money, nil, nil)
        await show(month: month)
        goTo = .transactions
    }

    func payment(_ id: String?) -> Payment? {
        id.flatMap { id in page?.days.lazy.flatMap(\.rows).first { $0.id == id } }
    }

    func categories(for payment: Payment?) async -> Categories? {
        var found: Categories?
        await attempt { found = try await Core.shared.ask(Question("categoriesFor", id: payment?.id), as: Categories.self) }
        return found
    }

    func extra(of payment: Payment) async -> PaymentExtra? {
        // One that was deleted or left out a moment ago is no error.
        try? await Core.shared.ask(Question("details", id: payment.id), as: PaymentExtra.self)
    }

    func usualTag(of typed: TypedPayment) async -> String? {
        struct Answer: Decodable { let tag: String? }
        var question = Question("usualTag")
        question.payment = typed
        return try? await Core.shared.ask(question, as: Answer.self).tag
    }

    /// A copy of a receipt to look at. It goes when the app starts again.
    func copy(of file: PaymentExtra.File, in payment: Payment) async -> URL? {
        struct Answer: Decodable { let path: String? }
        var question = Question("openFile", id: payment.id, folder: Folders.copies.path)
        question.file = file.id
        var path: String?
        await attempt { path = try await Core.shared.ask(question, as: Answer.self).path }
        return path.map { URL(filePath: $0) }
    }

    // MARK: Import

    /// Each file is copied first, as the app may read the original only now, and the user may set up its bank later.
    func add(statements files: [URL]) async {
        guard !files.isEmpty else { return }
        reading += files.count
        // They are for the data that is open now, and not for what another device may put in its place meanwhile.
        let generation = await Core.shared.generation
        let copies = await Folders.copy(files)
        await Core.$begunFor.withValue(generation) { await add(copies: copies) }
        reading -= files.count
    }

    func add(copies: [URL]) async {
        addedAt = .now
        var question = Question("addStatements")
        question.paths = copies.map(\.path)
        if await importing(question), let newest = imports.newestMonth { await show(month: newest) }
    }

    func importAnyway(_ file: StatementFile) async { if await importing(Question("importAnyway", id: file.id)), let newest = imports.newestMonth { await show(month: newest) } }
    func remove(_ file: StatementFile) async { await importing(Question("removeStatement", id: file.id)) }

    func set(account: String, of file: StatementFile) async {
        var question = Question("setAccount", id: file.id)
        question.name = account
        if await importing(question), let newest = imports.newestMonth { await show(month: newest) }
    }

    func rows(of file: StatementFile) async -> StatementRows? {
        var rows: StatementRows?
        await attempt { rows = try await Core.shared.ask(Question("statementRows", id: file.id), as: StatementRows.self) }
        return rows
    }

    func guess(_ file: StatementFile) async -> FormatGuess? {
        var guess: FormatGuess?
        await attempt { guess = try await Core.shared.ask(Question("guessFormat", id: file.id), as: FormatGuess.self) }
        return guess
    }

    func tryOut(_ format: FormatWish, on file: StatementFile) async -> FormatTry? {
        var question = Question("tryFormat", id: file.id)
        question.format = format
        return try? await Core.shared.ask(question, as: FormatTry.self)
    }

    func save(_ format: FormatWish, of file: StatementFile) async -> Bool {
        var question = Question("saveFormat", id: file.id)
        question.format = format
        guard await importing(question) else { return false }
        await attempt { self.banks = try await Core.shared.ask(Question("banks"), as: Banks.self).banks }
        if let newest = imports.newestMonth { await show(month: newest) }
        return true
    }

    /// Goes on to what came in. The next import starts a list of its own.
    func finishImport() async {
        let done = imports
        guard await importing(Question("finishImport")) else { return }
        if done.toReview > 0, let newest = done.reviewMonths.first {
            (tab, filter, groupBy) = (Tab(rawValue: done.reviewTab) ?? .money, nil, nil)
            await show(month: newest)
            goTo = .transactions
        } else {
            if let newest = done.newestMonth { await show(month: newest) }
            goTo = .summary
        }
    }

    @discardableResult private func importing(_ question: Question) async -> Bool { await change(question) }

    // MARK: Changes

    func file(_ payment: Payment, as category: String) async { await change(Question("setCategory", id: payment.id, category: category)) }
    func tag(_ payment: Payment, _ tag: String) async { await change(Question("setTag", id: payment.id, tag: tag)) }
    func answer(_ payment: Payment, isTransfer: Bool) async { await change(Question("sayTransfer", id: payment.id, yes: isTransfer)) }
    func answer(_ payment: Payment, isPayingBack: Bool) async { await change(Question("sayPayingBack", id: payment.id, yes: isPayingBack)) }
    func leaveOut(_ payment: Payment) async { await change(Question("leaveOut", id: payment.id)) }
    func file(_ ids: Set<String>, as category: String) async { await change(Question("setCategory", category: category, ids: Array(ids))) }
    func tag(_ ids: Set<String>, _ tag: String) async { await change(Question("setTag", tag: tag, ids: Array(ids))) }
    func join(_ payment: Payment) async { await change(Question("join", id: payment.id)) }
    func delete(_ payment: Payment) async { await change(Question("deleteByHand", id: payment.id)) }

    /// Without an event or a name, they are taken out of the ones they are in.
    func put(_ ids: Set<String>, inEvent event: String? = nil, named name: String? = nil) async {
        var question = Question("setEvent", ids: Array(ids))
        (question.event, question.name) = (event, name)
        await change(question)
    }

    func split(_ payment: Payment, into lines: [SplitWish]) async -> Bool {
        var question = Question("split", id: payment.id)
        question.lines = lines
        return await change(question)
    }

    func save(_ typed: TypedPayment) async -> Bool {
        var question = Question("saveByHand")
        question.payment = typed
        guard await change(question) else { return false }
        let its = String(typed.date.prefix(7))
        if its != month { await show(month: its) }
        return true
    }

    func note(_ payment: Payment, _ note: String) async {
        var question = Question("setNote", id: payment.id)
        question.note = note
        await change(question)
    }

    func add(file: URL, to payment: Payment) async {
        var question = Question("addFile", id: payment.id)
        question.path = file.path
        await change(question)
    }

    func remove(_ file: PaymentExtra.File, from payment: Payment) async {
        var question = Question("removeFile", id: payment.id)
        question.file = file.id
        await change(question)
    }

    func undo() async {
        await change(Question("takeBack"))
        // An import that is taken out can be all there was, or bring back a bank that isn't known.
        await attempt { self.banks = try await Core.shared.ask(Question("banks"), as: Banks.self).banks }
        if !state.months.isEmpty, !state.months.contains(month), let newest = state.months.last { await show(month: newest) }
    }

    /// What the list shows is right: its suggestions are confirmed, and what is done leaves it.
    func confirm() async {
        guard let page, !page.toConfirm.isEmpty else { return }
        await change(Question("confirm", ids: page.toConfirm))
    }

    @discardableResult func change(_ question: Question) async -> Bool {
        var isDone = false
        await attempt {
            try await Core.shared.tell(question)
            isDone = true
            try await self.load()
        }
        return isDone
    }

    // A month or a tab opens with what waits for the user, or with everything when nothing does.
    private func openMonth() async throws {
        onlyReview = true
        try await load()
        if page?.days.isEmpty == true {
            onlyReview = false
            try await load()
        }
    }

    func reload() async throws { try await load() }

    private func load() async throws {
        let parts = month.split(separator: "-").compactMap { Int($0) }
        guard parts.count == 2 else { return }
        let query = Question.Query(year: parts[0], month: isYear ? 0 : parts[1], tab: tab.rawValue, onlyReview: onlyReview, groupBy: groupBy, category: filter?.category, tag: filter?.tag)
        let page = try await Core.shared.ask(Question("transactions", query: query), as: TransactionsAnswer.self)
        let state = try await Core.shared.ask(Question("state", month: period), as: AppState.self)
        let imports = try await Core.shared.ask(Question("imports"), as: Imports.self)
        // A change can be about the categories themselves.
        if page.days.isEmpty || version > 0 { groups = try await Core.shared.ask(Question("categoriesFor"), as: Categories.self).groups }
        version += 1
        withAnimation(self.page == nil ? nil : .default) { (self.page, self.state, self.imports) = (page, state, imports) }
        suggester.start(self)
    }

    func attempt(_ work: () async throws -> Void) async {
        do { try await work() } catch { if (error as? CoreError)?.isStale != true { self.error = error.localizedDescription } }
    }
}

enum Folders {
    /// Needs the app's own place in iCloud, which Apple gives only to an app that is registered with it.
    static var cloud: URL? { nil }
    static let whyNoCloud = "Not in this test version yet."

    /// Whether the device asks for its owner before the app shows data that isn't encrypted. Says nothing about the data, so it may be outside it.
    static var asksForOwner: Bool {
        get { UserDefaults.standard.bool(forKey: "asksForOwner") }
        set { UserDefaults.standard.set(newValue, forKey: "asksForOwner") }
    }

    /// How many seconds another app may be in front before this one asks again.
    static let patienceKey = "patience", usualPatience = 300
    static var patience: TimeInterval { TimeInterval(UserDefaults.standard.object(forKey: patienceKey) as? Int ?? usualPatience) }

    /// Until the app ends: it writes there all the time.
    static func hold(_ folder: URL) { _ = folder.startAccessingSecurityScopedResource() }

    /// Not in Documents, which Files can show.
    static let copies = URL.temporaryDirectory.appending(path: "Receipts")
    static let rules = URL.temporaryDirectory.appending(path: "Rules")
    static let reports = URL.temporaryDirectory.appending(path: "Reports")
    static let statements = URL.temporaryDirectory.appending(path: "Statements")
    #if TRIAL
    static let data = URL.applicationSupportDirectory.appending(path: SelfCheck.word(after: "--data") ?? "Offworld Budget")
    #else
    static let data = URL.applicationSupportDirectory.appending(path: "Offworld Budget")
    #endif

    /// Away from the main thread, as a file in iCloud Drive may have to be downloaded first. One that can't be read has no copy, and the import says so.
    @concurrent static func copy(_ files: [URL]) async -> [URL] {
        files.map { file in
            let isScoped = file.startAccessingSecurityScopedResource()
            defer { if isScoped { file.stopAccessingSecurityScopedResource() } }
            let copy = place(for: file.lastPathComponent)
            NSFileCoordinator().coordinate(readingItemAt: file, error: nil) { try? FileManager.default.copyItem(at: $0, to: copy) }
            // What another app sent here was put into a folder of this app for it.
            if file.pathComponents.contains("Inbox"), file.path.hasPrefix(URL.documentsDirectory.path) { try? FileManager.default.removeItem(at: file) }
            return copy
        }
    }

    /// In a folder of its own, as two files can have the same name.
    static func place(for name: String) -> URL {
        let folder = statements.appending(path: UUID().uuidString)
        try? FileManager.default.createDirectory(at: folder, withIntermediateDirectories: true)
        return folder.appending(path: name)
    }
}
