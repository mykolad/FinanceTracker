import SwiftUI

/// The app's icon, as the first thing to see. Drawn from the same numbers as AppIcon.icon, as an app can't show that one itself.
struct AppMark: View {
    private let size: CGFloat = 88

    var body: some View {
        ZStack(alignment: .topLeading) {
            Color(red: 0, green: 0.37255, blue: 0.72157)
            ForEach([(x: 236.8, height: 294.0), (x: 460.8, height: 518.0), (x: 684.8, height: 390.0)], id: \.x) { bar in
                Capsule().fill(.white).frame(width: 102.4 * scale, height: bar.height * scale).offset(x: bar.x * scale, y: (790 - bar.height) * scale)
            }
        }
        .frame(width: size, height: size).clipShape(.rect(cornerRadius: 20, style: .continuous)).accessibilityHidden(true)
    }

    private var scale: CGFloat { size / 1024 }
}

/// An iPad asks for the face by itself, once each time this comes to the front, as people expect there: they have just opened the app. After that, and after "Lock now", it waits for the button.
/// A Mac asks for nothing before a button is pressed, as nobody would know which app it is that asks.
struct LockedPage: View {
    @Environment(Ledger.self) private var ledger
    @State private var problem = ""
    @State private var isTyping = false
    @State private var passphrase = ""
    @State private var isBusy = false
    @FocusState private var isOnPassphrase: Bool
    @Environment(\.scenePhase) private var scenePhase
    /// "face", "passphrase", or "owner" where the data isn't encrypted and the device's own lock is asked.
    let way: String

    private var face: String { Keys.face ?? "Face ID" }
    private var hasPassphrase: Bool { way != "owner" }
    private var isAskingPassphrase: Bool { way == "passphrase" || isTyping }

    var body: some View {
        VStack(spacing: 16) {
            AppMark()
            Text("Offworld Budget").font(.largeTitle.bold())
            if !problem.isEmpty { Text(problem).foregroundStyle(.secondary).multilineTextAlignment(.center) }
            VStack(spacing: 16) {
                if isAskingPassphrase {
                    SecureField("Passphrase", text: $passphrase).textFieldStyle(.plain).focused($isOnPassphrase).onSubmit(open)
                        .padding(.horizontal, 16).frame(height: 50).background(Color.card, in: .capsule)
                    main("Open", action: open).disabled(passphrase.isEmpty || isBusy)
                    if way == "face", !Keys.isFaceBlocked { Button("Use \(face)") { (isTyping, problem, passphrase) = (false, "", "") } }
                } else {
                    main(way == "owner" ? "Open" : "Open with \(face)") { Task { await ask() } }.disabled(isBusy)
                    if hasPassphrase { Button("Use passphrase") { (isTyping, problem) = (true, "") } }
                }
            }
            .buttonStyle(.borderless).frame(maxWidth: 340).padding(.top, 8)
        }
        .padding(24).frame(maxWidth: .infinity, maxHeight: .infinity).background(Color.page, ignoresSafeAreaEdges: .all)
        .onChange(of: isAskingPassphrase, initial: true) { isOnPassphrase = isAskingPassphrase }
        #if !os(macOS)
        // Not in a task of the view: the question itself takes the app out of the front, which would end it.
        .onChange(of: scenePhase == .active && ledger.mayAskForFace, initial: true) { _, isTime in
            guard isTime else { return }
            ledger.mayAskForFace = false
            if !isAskingPassphrase, !isBusy, Keys.face != nil, !Keys.isFaceBlocked { Task { await ask() } }
        }
        #endif
    }

    private func main(_ title: String, action: @escaping () -> Void) -> some View {
        Button(action: action) { Text(title).fontWeight(.semibold).frame(maxWidth: .infinity, minHeight: 34) }.buttonStyle(.borderedProminent).buttonBorderShape(.capsule).controlSize(.large).tint(.mainButton).keyboardShortcut(.defaultAction)
    }

    private func open() {
        guard !passphrase.isEmpty, !isBusy else { return }
        Task {
            isBusy = true
            if await ledger.open(passphrase: passphrase) == false { (problem, passphrase, isOnPassphrase) = ("That isn’t the passphrase.", "", true) }
            isBusy = false
        }
    }

    private func ask() async {
        isBusy = true
        defer { isBusy = false }
        switch way == "owner" ? await Keys.isOwner() : await Keys.askForFace() {
        case .cancelled: problem = ""
        case .failed(let why):
            problem = why
            if hasPassphrase, Keys.isFaceBlocked { isTyping = true }
        case .secret(let secret):
            if await ledger.open(secret: way == "owner" ? nil : secret, isOwner: way == "owner") == false { (problem, isTyping) = ("\(face) doesn’t open this data any more. Use the passphrase.", true) }
        }
    }
}

#if !os(macOS)
/// Over everything, sheets too, while the app isn't in front, so that nothing of the data shows among the open apps.
@MainActor
enum Cover {
    private static var windows: [UIWindow] = []

    static func show() {
        guard windows.isEmpty else { return }
        windows = UIApplication.shared.connectedScenes.compactMap { $0 as? UIWindowScene }.map { scene in
            let window = UIWindow(windowScene: scene)
            window.windowLevel = .alert + 1
            window.rootViewController = UIHostingController(rootView: AppMark().frame(maxWidth: .infinity, maxHeight: .infinity).background(Color.page, ignoresSafeAreaEdges: .all))
            window.isHidden = false
            return window
        }
    }

    static func hide() {
        for window in windows { window.isHidden = true }
        windows = []
    }
}
#endif
