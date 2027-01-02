import Foundation
import Synchronization
#if !os(macOS)
import UIKit
#endif

/// The folder that OneDrive or another service looks after. It only hears of a change, or brings a file, when the system is asked in this way.
enum SharedFolder {
    private static let watch = Mutex<Watch?>(nil)
    private static let asked = Mutex<Set<URL>>([])
    private static let queue = OperationQueue()

    /// The C# code writes and removes files there, and this is how.
    static func coordinate() {
        ob_coordinate { path, isDelete, work, state in
            guard let path, let work else { return false }
            return SharedFolder.change(URL(filePath: String(cString: path)), isDelete: isDelete) { work(state) }
        }
    }

    private static func change(_ file: URL, isDelete: Bool, _ work: () -> Void) -> Bool {
        nonisolated(unsafe) let coordinator = NSFileCoordinator(filePresenter: watch.withLock { $0 })
        // Another app can hold on to it. The changes are kept, and the next sync tries again.
        let late = DispatchWorkItem { coordinator.cancel() }
        DispatchQueue.global().asyncAfter(deadline: .now() + 20, execute: late)
        defer { late.cancel() }
        var isDone = false
        coordinator.coordinate(writingItemAt: file, options: isDelete ? .forDeleting : .forReplacing, error: nil) { _ in work(); isDone = true }
        return isDone
    }

    /// Has the service look for what is new, and bring the files that it only shows. Those come later, and the next look finds them.
    @concurrent static func fetch(_ folder: URL) async {
        await list([folder])
        let keys: [URLResourceKey] = [.isDirectoryKey, .ubiquitousItemDownloadingStatusKey]
        func inside(_ folder: URL) -> [URL] { (try? FileManager.default.contentsOfDirectory(at: folder, includingPropertiesForKeys: keys)) ?? [] }
        let first = inside(folder)
        let devices = first.filter { $0.lastPathComponent.hasPrefix("device-") && (try? $0.resourceValues(forKeys: [.isDirectoryKey]))?.isDirectory == true }
        await list(devices + first.filter { $0.lastPathComponent == "snapshots" })
        for file in first + devices.flatMap(inside) {
            guard let status = try? file.resourceValues(forKeys: [.ubiquitousItemDownloadingStatusKey]).ubiquitousItemDownloadingStatus, status != .current else { continue }
            try? FileManager.default.startDownloadingUbiquitousItem(at: file)
            read(file) {}
        }
    }

    /// Brings a single file, for somebody who waits for it. Without a network it may not come.
    @concurrent static func bring(_ file: URL) async {
        try? FileManager.default.startDownloadingUbiquitousItem(at: file)
        await withCheckedContinuation { (done: CheckedContinuation<Void, Never>) in
            let left = Countdown(1, done)
            read(file) { left.count() }
            DispatchQueue.global().asyncAfter(deadline: .now() + 60) { left.end() }
        }
    }

    /// Waits for the lists of these folders, but not for long: without a network they may not come.
    private static func list(_ folders: [URL]) async {
        guard !folders.isEmpty else { return }
        await withCheckedContinuation { (done: CheckedContinuation<Void, Never>) in
            let left = Countdown(folders.count, done)
            for folder in folders { read(folder) { left.count() } }
            DispatchQueue.global().asyncAfter(deadline: .now() + 5) { left.end() }
        }
    }

    // One at a time for each, as without a network they would pile up.
    private static func read(_ item: URL, then: @escaping @Sendable () -> Void) {
        guard asked.withLock({ $0.insert(item).inserted }) else { return then() }
        NSFileCoordinator(filePresenter: watch.withLock { $0 }).coordinate(with: [.readingIntent(with: item, options: .withoutChanges)], queue: queue) { _ in
            asked.withLock { _ = $0.remove(item) }
            then()
        }
    }

    /// While somebody looks at the app, the service is told so, and says when something arrives. Nil ends it, which has to be before the app sleeps.
    static func look(at folder: URL?, changed: @escaping @Sendable () -> Void = {}) {
        watch.withLock { now in
            guard now?.presentedItemURL != folder else { return }
            if let now { NSFileCoordinator.removeFilePresenter(now) }
            now = folder.map { Watch($0, changed) }
            if let now { NSFileCoordinator.addFilePresenter(now) }
        }
    }

    private final class Watch: NSObject, NSFilePresenter, @unchecked Sendable {
        let presentedItemURL: URL?
        let presentedItemOperationQueue = OperationQueue()
        private let changed: @Sendable () -> Void

        init(_ folder: URL, _ changed: @escaping @Sendable () -> Void) { (presentedItemURL, self.changed) = (folder, changed) }

        func presentedItemDidChange() { changed() }
        func presentedSubitemDidAppear(at url: URL) { changed() }
        func presentedSubitemDidChange(at url: URL) { changed() }
    }

    /// Goes on when all have answered or the time is over, whichever is first.
    private final class Countdown: Sendable {
        private let state: Mutex<(left: Int, done: CheckedContinuation<Void, Never>?)>

        init(_ left: Int, _ done: CheckedContinuation<Void, Never>) { state = Mutex((left, done)) }

        func count() { if state.withLock({ $0.left -= 1; return $0.left == 0 }) { end() } }
        func end() { state.withLock { let done = $0.done; $0.done = nil; return done }?.resume() }
    }

    /// Lets something end that began before the app left the screen. Otherwise the iPad would stop it in the middle.
    @MainActor static func finish(_ work: () async -> Void) async {
        #if os(macOS)
        await work()
        #else
        var id = UIBackgroundTaskIdentifier.invalid
        func end() { if id != .invalid { UIApplication.shared.endBackgroundTask(id); id = .invalid } }
        id = UIApplication.shared.beginBackgroundTask { end() }
        await work()
        end()
        #endif
    }
}
