import AuthenticationServices
import CryptoKit
import Foundation

/// The user's OneDrive, for an iPad, whose Files app can't hand over a folder there. The app signs in with Microsoft itself and may use one folder only: its own, in
/// Apps. Nothing goes through a server of anybody else.
///
/// It keeps a copy of that folder on the device, which is what the C# code syncs with (CloudMirror.cs says what to fetch, send and remove).
actor OneDrive {
    static let shared = OneDrive()

    /// The number that Microsoft gave the app. It isn't a secret, as every copy of the app has it.
    private static let appId = "a690a68e-e535-40c8-998a-6cab93655021"
    private static let scheme = "msauth.io.github.mykolad.offworldbudget.trial"
    private static let redirect = scheme + "://auth"
    private static let scope = "Files.ReadWrite.AppFolder offline_access"

    #if TRIAL
    /// "--onedrive http://localhost:8123": a made-up one.
    private static let test = SelfCheck.word(after: "--onedrive")
    #else
    private static let test: String? = nil
    #endif
    // Only personal accounts.
    private static let login = (test ?? "https://login.microsoftonline.com") + "/consumers/oauth2/v2.0"
    private static let root = (test ?? "https://graph.microsoft.com") + "/v1.0/me/drive"
    private static let app = test == nil ? appId : "test"

    static var isReady: Bool { !app.isEmpty }

    enum Problem: LocalizedError, Equatable {
        case signIn, offline, full, otherAccount, cancelled, changing, busy, refused(Int), login(String)

        var errorDescription: String? {
            switch self {
            case .signIn: "Sign in to OneDrive again. Until then nothing goes there or comes from there."
            case .offline: "OneDrive can’t be reached right now. What you change is kept and sent later."
            case .full: "Your OneDrive is full. What you change is kept and sent when there is room."
            case .otherAccount: "This is another OneDrive than the one your data is in. Sign in with that account."
            case .cancelled: nil
            case .changing: "Another device is changing the files in OneDrive. The app looks again in a moment."
            case .login(let why): "Microsoft didn’t let the app sign in (\(why)). Try again later."
            case .busy: "OneDrive is busy. What you change is kept and sent later."
            case .refused(let code): "OneDrive didn’t do what was asked (error \(code)). What you change is kept, and the app tries again."
            }
        }
    }

    // MARK: Signing in

    private struct Token: Decodable {
        let access_token: String
        let refresh_token: String?
        let expires_in: Int
    }

    private var access: (token: String, until: Date)?
    private var refreshing: Task<String, any Error>?
    private var pause = Date.distantPast

    private static let page = Page()

    /// Microsoft's own page asks for the account. The app sees neither the address nor the password.
    func signIn() async throws {
        let (secret, state) = (Self.random(), Self.random())
        var address = URLComponents(string: Self.login + "/authorize")!
        address.queryItems = [
            "client_id": Self.app, "response_type": "code", "redirect_uri": Self.redirect, "response_mode": "query", "scope": Self.scope, "state": state,
            "code_challenge": Self.plain(Data(SHA256.hash(data: Data(secret.utf8)))), "code_challenge_method": "S256", "prompt": "select_account",
        ].map { URLQueryItem(name: $0.key, value: $0.value) }
        let back = try await Self.page.open(address.url!, scheme: Self.scheme)
        let said = Dictionary((URLComponents(url: back, resolvingAgainstBaseURL: false)?.queryItems ?? []).map { ($0.name, $0.value ?? "") }) { $1 }
        guard said["state"] == state, let code = said["code"] else { throw said["error"] == "access_denied" ? Problem.cancelled : Problem.login(said["error"] ?? "no answer") }
        _ = try await token(["grant_type": "authorization_code", "code": code, "redirect_uri": Self.redirect, "code_verifier": secret])
        pause = .distantPast
    }

    /// Forgets the account on this device. The files stay in OneDrive.
    func signOut() {
        (access, refreshing) = (nil, nil)
        Keys.keep(nil, as: "oneDrive")
    }

    private func token(_ asked: [String: String]) async throws -> String {
        var request = URLRequest(url: URL(string: Self.login + "/token")!)
        request.httpMethod = "POST"
        request.setValue("application/x-www-form-urlencoded", forHTTPHeaderField: "Content-Type")
        let fields = asked.merging(["client_id": Self.app, "scope": Self.scope]) { mine, _ in mine }
        request.httpBody = Data(fields.map { "\($0.key)=\($0.value.addingPercentEncoding(withAllowedCharacters: .unreserved) ?? "")" }.joined(separator: "&").utf8)
        let (data, answer) = try await Self.reach { [request] in try await URLSession.shared.data(for: request) }
        switch answer.statusCode {
        case 200: break
        case 400, 401:
            struct Refusal: Decodable { let error: String?; let error_codes: [Int]? }
            let refusal = try? JSONDecoder().decode(Refusal.self, from: data)
            // What the device kept doesn't count any more.
            if refusal?.error == "invalid_grant", asked["grant_type"] == "refresh_token" { throw Problem.signIn }
            throw Problem.login(refusal?.error_codes?.first.map(String.init) ?? refusal?.error ?? "\(answer.statusCode)")
        default: throw Problem.refused(answer.statusCode)
        }
        let token = try JSONDecoder().decode(Token.self, from: data)
        // Each one replaces the one before.
        if let next = token.refresh_token, !Keys.keep(next, as: "oneDrive") { throw Problem.login("this \(Words.device) didn’t keep it") }
        access = (token.access_token, .now + TimeInterval(token.expires_in - 120))
        return token.access_token
    }

    private func allowed() async throws -> String {
        if let access, access.until > .now { return access.token }
        if let refreshing { return try await refreshing.value }
        guard let kept = Keys.kept("oneDrive") else { throw Problem.signIn }
        let task = Task { try await token(["grant_type": "refresh_token", "refresh_token": kept]) }
        refreshing = task
        defer { refreshing = nil }
        return try await task.value
    }

    // MARK: Asking OneDrive

    private static let session = URLSession(configuration: {
        let made = URLSessionConfiguration.ephemeral
        (made.timeoutIntervalForRequest, made.requestCachePolicy) = (30, .reloadIgnoringLocalCacheData)
        return made
    }(), delegate: Redirects(), delegateQueue: nil)

    /// A file comes from another server, which doesn't get the key to the account.
    private final class Redirects: NSObject, URLSessionTaskDelegate {
        func urlSession(_ session: URLSession, task: URLSessionTask, willPerformHTTPRedirection response: HTTPURLResponse, newRequest request: URLRequest) async -> URLRequest? {
            var request = request
            if request.url?.host() != response.url?.host() { request.setValue(nil, forHTTPHeaderField: "Authorization") }
            return request
        }
    }

    private static func reach<T: Sendable>(_ work: @Sendable () async throws -> (T, URLResponse)) async throws -> (T, HTTPURLResponse) {
        do {
            let (found, answer) = try await work()
            guard let answer = answer as? HTTPURLResponse else { throw Problem.offline }
            return (found, answer)
        } catch is URLError { throw Problem.offline }
    }

    private func ask<T: Sendable>(_ address: String, _ method: String = "GET", also fine: Set<Int> = [], _ run: @Sendable (URLRequest) async throws -> (T, URLResponse)) async throws -> (T, Int) {
        guard let url = URL(string: address) else { throw Problem.refused(0) }
        for _ in 0..<5 where Self.isWatched {
            do { return try await askOnce(url, method, also: fine, run) } catch Problem.busy {
                guard pause.timeIntervalSinceNow < 60 else { throw Problem.busy }
                try await Task.sleep(for: .seconds(max(1, pause.timeIntervalSinceNow)))
            }
        }
        return try await askOnce(url, method, also: fine, run)
    }

    /// Somebody looks on and waits for it. Then a OneDrive that is busy for a moment is asked again, which in the background is left to the next sync.
    @TaskLocal static var isWatched = false

    private func askOnce<T: Sendable>(_ url: URL, _ method: String, also fine: Set<Int>, _ run: @Sendable (URLRequest) async throws -> (T, URLResponse)) async throws -> (T, Int) {
        guard pause <= .now else { throw Problem.busy }
        for isLast in [false, true] {
            var request = URLRequest(url: url)
            request.httpMethod = method
            request.setValue("Bearer \(try await allowed())", forHTTPHeaderField: "Authorization")
            let (found, answer) = try await Self.reach { [request] in try await run(request) }
            switch answer.statusCode {
            case 200..<300: return (found, answer.statusCode)
            case let code where fine.contains(code): return (found, code)
            case 401 where !isLast: access = nil
            case 401: throw Problem.signIn
            case 429, 503:
                throw busy(answer)
            case 507: throw Problem.full
            case let code: throw Problem.refused(code)
            }
        }
        throw Problem.signIn
    }

    /// Nothing is asked before the time that OneDrive gives.
    private func busy(_ answer: HTTPURLResponse) -> Problem {
        pause = .now + min(600, max(5, TimeInterval(answer.value(forHTTPHeaderField: "Retry-After") ?? "") ?? 30))
        return .busy
    }

    private struct Item: Decodable {
        struct Folder: Decodable {}
        let id, name: String
        let size: Int?
        let cTag, eTag: String?
        let folder: Folder?

        func file(in folder: String = "") -> CloudFile { CloudFile(name: folder + name, id: id, tag: cTag ?? eTag ?? "", size: size ?? -1) }
    }

    /// The app's own folder. OneDrive makes it when it isn't there.
    private func ownFolder() async throws -> Item {
        try JSONDecoder().decode(Item.self, from: try await ask(Self.root + "/special/approot") { try await Self.session.data(for: $0) }.0)
    }

    private func list(_ folder: String?) async throws -> [Item] {
        struct Page: Decodable {
            let value: [Item]
            let next: String?
            enum CodingKeys: String, CodingKey { case value, next = "@odata.nextLink" }
        }
        var found: [Item] = [], next: String? = Self.root + "/special/approot" + (folder.map { ":/\(Self.path($0)):" } ?? "") + "/children?$top=200&$select=id,name,size,cTag,eTag,folder"
        while let address = next {
            // Only there is the key to the account sent.
            guard address.hasPrefix(Self.root) else { throw Problem.refused(0) }
            let (data, code) = try await ask(address, also: folder == nil ? [] : [404]) { try await Self.session.data(for: $0) }
            // Removed since its name was read.
            if code == 404 { return [] }
            let page = try JSONDecoder().decode(Page.self, from: data)
            found += page.value
            next = page.next
        }
        return found
    }

    private static func path(_ name: String) -> String { name.split(separator: "/").map { $0.addingPercentEncoding(withAllowedCharacters: .unreserved) ?? "" }.joined(separator: "/") }

    // MARK: The copy on the device

    private static let copies = Folders.data.deletingLastPathComponent().appending(path: Folders.data.lastPathComponent + " copies")
    private static let fetched = URL.temporaryDirectory.appending(path: "OneDrive")

    private struct Opened: Decodable { let value: String }

    /// The copy for the account that is signed in.
    /// - Returns: Its name, for the next start, and where it is.
    func open() async throws -> (name: String, folder: URL, called: String) {
        let own = try await ownFolder(), id = own.id
        let name = "OneDrive-" + SHA256.hash(data: Data(id.utf8)).prefix(4).map { String(format: "%02x", $0) }.joined()
        return (name, try await Self.open(copy: name), own.name)
    }

    /// Without asking OneDrive, as at a start without a network.
    static func open(copy name: String) async throws -> URL {
        var home = copies.appending(path: name)
        let folder = URL(filePath: try await Core.shared.ask(Question("mirrorOpen", folder: home.path), as: Opened.self).value)
        // It is all in OneDrive.
        var its = URLResourceValues()
        its.isExcludedFromBackup = true
        try? home.setResourceValues(its)
        return folder
    }

    /// The copies go, and the files in OneDrive stay.
    static func close() async {
        try? await Core.shared.tell(Question("mirrorClose"))
        try? FileManager.default.removeItem(at: copies)
    }

    /// Brings everything that is new. Only after that may the copy be synced with: until then it can lack what is in OneDrive.
    func fetch() async throws { try await fetchOnce { _, _ in } }

    /// The same for somebody who waits for it.
    /// - Parameter tell: How many files of how many are here.
    func fetch(tell: @escaping @Sendable (Int, Int) async -> Void) async throws {
        try await Self.$isWatched.withValue(true) {
            // Another device can remove files while they are fetched. What has arrived stays, so this soon ends.
            for _ in 0..<3 { do { return try await fetchOnce(tell) } catch Problem.changing {} }
            try await fetchOnce(tell)
        }
    }

    private func fetchOnce(_ tell: @Sendable (Int, Int) async -> Void) async throws {
        struct Wanted: Decodable { let isOther: Bool; let fetch: [CloudFile] }
        let own = try await ownFolder()
        let first = try await list(nil)
        var files = first.filter { $0.folder == nil }.map { $0.file() }
        try await withThrowingTaskGroup(of: [CloudFile].self) { group in
            for device in first where device.folder != nil && (device.name.hasPrefix("device-") || device.name == "snapshots") {
                group.addTask { try await self.list(device.name).filter { $0.folder == nil }.map { $0.file(in: device.name + "/") } }
            }
            for try await more in group { files += more }
        }
        var question = Question("mirrorListed")
        (question.name, question.clouds) = (own.id, files)
        let wanted = try await Core.shared.ask(question, as: Wanted.self)
        if wanted.isOther { throw Problem.otherAccount }
        // What says how the rest is encrypted comes first. Of the others, several are on their way at once, as most of the time goes by waiting for an answer.
        var left = wanted.fetch.drop { !$0.name.contains("/") }, done = wanted.fetch.count - left.count
        for file in wanted.fetch.prefix(done) { try await fetch(file) }
        if !left.isEmpty { await tell(done, wanted.fetch.count) }
        try await withThrowingTaskGroup(of: Void.self) { group in
            for _ in 0..<Self.atOnce { if let file = left.popFirst() { group.addTask { try await self.fetch(file) } } }
            while try await group.next() != nil {
                done += 1
                await tell(done, wanted.fetch.count)
                if let file = left.popFirst() { group.addTask { try await self.fetch(file) } }
            }
        }
    }

    private static let atOnce = 8

    private func fetch(_ file: CloudFile) async throws {
        struct Taken: Decodable { let isTaken: Bool }
        let found = try await get(file.name)
        defer { if let found { try? FileManager.default.removeItem(at: found) } }
        // Removed or changed since it was listed. The next list says how it is now.
        guard let found else { throw Problem.changing }
        var question = Question("mirrorArrived")
        (question.cloud, question.path) = (file, found.path)
        guard try await Core.shared.ask(question, as: Taken.self).isTaken else { throw Problem.changing }
    }

    /// Fetches one file, which whoever asks has to remove.
    /// - Returns: Nil when OneDrive doesn't have it.
    func get(_ name: String) async throws -> URL? {
        let (found, code) = try await ask(Self.root + "/special/approot:/\(Self.path(name)):/content", also: [404]) { request in
            let (found, answer) = try await Self.session.download(for: request)
            // It is only there until this returns to the system.
            try FileManager.default.createDirectory(at: Self.fetched, withIntermediateDirectories: true)
            let kept = Self.fetched.appending(path: UUID().uuidString)
            try FileManager.default.moveItem(at: found, to: kept)
            return (kept, answer)
        }
        guard code != 404 else { try? FileManager.default.removeItem(at: found); return nil }
        return found
    }

    /// Sends what is new here, and then removes what the sync removed, as the new files can hold what was in the old ones.
    func send() async throws {
        struct Names: Decodable { let names: [String] }
        let names = try await Core.shared.ask(Question("mirrorToSend"), as: Names.self).names
        try await send(names.filter { !$0.hasPrefix("snapshots/") })
        try await remove()
        // One can be large, and nothing else may wait for it.
        try await send(names.filter { $0.hasPrefix("snapshots/") })
    }

    private func remove() async throws {
        struct Gone: Decodable { struct File: Decodable { let name, id: String }; let files: [File] }
        guard copy != nil else { return }
        for file in try await Core.shared.ask(Question("mirrorToRemove"), as: Gone.self).files {
            _ = try await ask(Self.root + "/items/\(Self.path(file.id))", "DELETE", also: [404]) { try await Self.session.data(for: $0) }
            var question = Question("mirrorRemoved")
            question.name = file.name
            try await Core.shared.tell(question)
        }
    }

    private func send(_ names: [String]) async throws {
        guard let copy else { return }
        for name in names {
            let content: Data
            // The sync can have removed it since. One that is there and can't be read ends this, as what it replaces may not go before it is sent.
            // Not read into memory at once, as a snapshot holds every receipt.
            do { content = try Data(contentsOf: copy.appending(path: name), options: .mappedIfSafe) } catch CocoaError.fileReadNoSuchFile { continue }
            let item = content.count > Self.most ? try await sendInParts(name, content) : try await sendWhole(name, content)
            // Cut short on the way: it is sent again.
            guard item.size == content.count else { throw Problem.changing }
            var question = Question("mirrorSent")
            question.cloud = CloudFile(name: name, id: item.id, tag: item.cTag ?? item.eTag ?? "", size: content.count)
            try await Core.shared.tell(question)
        }
    }

    /// OneDrive takes up to 250 MB at once. Well below that, as a connection that drops means sending all of it again.
    private static let most = 50 << 20
    /// It has to be a multiple of 320 KiB, and less than 60 MiB.
    private static let part = 32 * 320 << 10

    private func sendWhole(_ name: String, _ content: Data) async throws -> Item {
        let (data, _) = try await ask(Self.root + "/special/approot:/\(Self.path(name)):/content", "PUT") { request in
            var request = request
            request.timeoutInterval = 120
            request.setValue("application/octet-stream", forHTTPHeaderField: "Content-Type")
            return try await Self.session.upload(for: request, from: content)
        }
        return try JSONDecoder().decode(Item.self, from: data)
    }

    /// The file is there only once its last part is, so one that is given up halfway leaves nothing behind.
    private func sendInParts(_ name: String, _ content: Data) async throws -> Item {
        struct Upload: Decodable { let uploadUrl: String }
        let wish = Data(#"{"item":{"@microsoft.graph.conflictBehavior":"replace","fileSize":\#(content.count)}}"#.utf8)
        let (made, _) = try await ask(Self.root + "/special/approot:/\(Self.path(name)):/createUploadSession", "POST") { request in
            var request = request
            request.setValue("application/json", forHTTPHeaderField: "Content-Type")
            return try await Self.session.upload(for: request, from: wish)
        }
        guard let address = URL(string: try JSONDecoder().decode(Upload.self, from: made).uploadUrl) else { throw Problem.refused(0) }

        var start: Int? = 0, failures = 0, sent: Item?
        while sent == nil {
            do {
                // After a failure OneDrive says where to go on, as the part can have arrived all the same.
                let from = if let start { start } else { try await next(at: address, in: content) }
                sent = try await send(content, from: from, to: address)
                (start, failures) = (from + Self.part < content.count ? from + Self.part : nil, 0)
            } catch let problem as Problem where problem != .full && failures < 3 && pause.timeIntervalSinceNow < 60 {
                (start, failures) = (nil, failures + 1)
                try await Task.sleep(for: .seconds(max(Double(failures * 2), pause.timeIntervalSinceNow)))
            }
        }
        return try await withTag(sent!)
    }

    /// The address is for this file alone and needs no key to the account, which may not go there.
    /// - Returns: The file once all of it is there.
    private func send(_ content: Data, from start: Int, to address: URL) async throws -> Item? {
        let end = min(start + Self.part, content.count)
        var request = URLRequest(url: address)
        (request.httpMethod, request.timeoutInterval) = ("PUT", 120)
        request.setValue("bytes \(start)-\(end - 1)/\(content.count)", forHTTPHeaderField: "Content-Range")
        let (data, answer) = try await Self.reach { [request] in try await Self.session.upload(for: request, from: content[start..<end]) }
        switch answer.statusCode {
        case 200, 201: return try JSONDecoder().decode(Item.self, from: data)
        case 202: return nil
        case 429, 503: throw busy(answer)
        case 507: throw Problem.full
        case let code: throw Problem.refused(code)
        }
    }

    private func next(at address: URL, in content: Data) async throws -> Int {
        struct State: Decodable { let nextExpectedRanges: [String] }
        let (data, answer) = try await Self.reach { try await Self.session.data(from: address) }
        if [429, 503].contains(answer.statusCode) { throw busy(answer) }
        guard answer.statusCode == 200 else { throw Problem.refused(answer.statusCode) }
        let ranges = try JSONDecoder().decode(State.self, from: data).nextExpectedRanges
        guard let start = ranges.first?.split(separator: "-").first.flatMap({ Int($0) }), content.indices.contains(start) else { throw Problem.changing }
        return start
    }

    /// Without a tag the next look at OneDrive would take it for a file that changed.
    private func withTag(_ item: Item) async throws -> Item {
        guard item.cTag == nil else { return item }
        let (data, _) = try await ask(Self.root + "/items/\(Self.path(item.id))?$select=id,name,size,cTag,eTag") { try await Self.session.data(for: $0) }
        return try JSONDecoder().decode(Item.self, from: data)
    }

    private var copy: URL?
    func use(_ folder: URL?) { copy = folder }

    private static func random() -> String {
        var made = SystemRandomNumberGenerator()
        return plain(Data((0..<32).map { _ in UInt8.random(in: 0...255, using: &made) }))
    }

    private static func plain(_ data: Data) -> String { data.base64EncodedString().replacing("+", with: "-").replacing("/", with: "_").replacing("=", with: "") }

    /// Microsoft's page in a window of the system's browser.
    @MainActor private final class Page: NSObject, ASWebAuthenticationPresentationContextProviding {
        private var session: ASWebAuthenticationSession?
        private var done: CheckedContinuation<URL, any Error>?

        nonisolated override init() {}

        private func end(_ result: Result<URL, any Error>) {
            done?.resume(with: result)
            (done, session) = (nil, nil)
        }

        func open(_ address: URL, scheme: String) async throws -> URL {
            end(.failure(Problem.cancelled))
            return try await withCheckedThrowingContinuation { done in
                self.done = done
                let made = ASWebAuthenticationSession(url: address, callback: .customScheme(scheme)) { @Sendable back, error in
                    let isCancelled = (error as? ASWebAuthenticationSessionError)?.code == .canceledLogin
                    Task { @MainActor in self.end(back.map { .success($0) } ?? .failure(isCancelled ? Problem.cancelled : Problem.login("no page"))) }
                }
                made.presentationContextProvider = self
                session = made
                if !made.start() { end(.failure(Problem.login("no page"))) }
            }
        }

        func presentationAnchor(for session: ASWebAuthenticationSession) -> ASPresentationAnchor {
            #if os(macOS)
            NSApp.keyWindow ?? NSApp.windows.first ?? ASPresentationAnchor()
            #else
            let scenes = UIApplication.shared.connectedScenes.compactMap { $0 as? UIWindowScene }
            return scenes.flatMap(\.windows).first(where: \.isKeyWindow) ?? ASPresentationAnchor(windowScene: scenes[0])
            #endif
        }
    }
}

private extension CharacterSet {
    static let unreserved = CharacterSet(charactersIn: "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789-._~!")
}
