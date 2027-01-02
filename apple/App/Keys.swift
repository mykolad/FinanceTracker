import LocalAuthentication
import Security

/// What the device keeps for this app alone, and hands out only on it. Neither is in a backup or in iCloud.
enum Keys {
    enum Answer: Sendable {
        case secret(String)
        /// The user turned away. Nothing has to be said about it.
        case cancelled
        case failed(String)
    }

    private static let service = "Offworld Budget"

    /// For what is only to be read on this device, such as the key of the shared folder. Nil when the device keeps nothing.
    static func device() -> String? {
        if let known = read(query("device")) { return known }
        guard let made = random() else { return nil }
        var item = query("device")
        item[kSecAttrAccessible as String] = kSecAttrAccessibleAfterFirstUnlockThisDeviceOnly
        item[kSecValueData as String] = Data(made.utf8)
        return SecItemAdd(item as CFDictionary, nil) == errSecSuccess ? made : nil
    }

    /// What lets the app into the user's own folder in a cloud. Nil forgets it.
    @discardableResult static func keep(_ text: String?, as name: String) -> Bool {
        guard let text else { return SecItemDelete(query(name) as CFDictionary) == errSecSuccess }
        let value = [kSecValueData as String: Data(text.utf8)]
        if SecItemUpdate(query(name) as CFDictionary, value as CFDictionary) == errSecSuccess { return true }
        var item = query(name)
        item[kSecAttrAccessible as String] = kSecAttrAccessibleAfterFirstUnlockThisDeviceOnly
        return SecItemAdd(item.merging(value) { $1 } as CFDictionary, nil) == errSecSuccess
    }

    static func kept(_ name: String) -> String? { read(query(name)) }

    /// "Face ID" or "Touch ID", or nil on a device that has neither or where it isn't set up.
    static var face: String? {
        let context = LAContext()
        guard context.canEvaluatePolicy(.deviceOwnerAuthenticationWithBiometrics, error: nil) else { return nil }
        return name(context.biometryType)
    }

    /// After too many tries the device wants its code first.
    static var isFaceBlocked: Bool {
        var error: NSError?
        return !LAContext().canEvaluatePolicy(.deviceOwnerAuthenticationWithBiometrics, error: &error) && error?.code == LAError.biometryLockout.rawValue
    }

    private static func name(_ type: LABiometryType) -> String? {
        switch type {
        case .faceID: "Face ID"
        case .touchID: "Touch ID"
        case .opticID: "Optic ID"
        default: nil
        }
    }

    /// A new secret that only the user's own face or finger opens. Another face set up later doesn't.
    static func makeFace() -> String? {
        guard let made = random(), let access = SecAccessControlCreateWithFlags(nil, kSecAttrAccessibleWhenUnlockedThisDeviceOnly, .biometryCurrentSet, nil) else { return nil }
        SecItemDelete(query("face") as CFDictionary)
        var item = query("face")
        item[kSecAttrAccessControl as String] = access
        item[kSecValueData as String] = Data(made.utf8)
        return SecItemAdd(item as CFDictionary, nil) == errSecSuccess ? made : nil
    }

    /// The device shows its own question.
    @concurrent static func askForFace() async -> Answer {
        let context = LAContext()
        context.localizedReason = "Open your budget"
        // The app has a button for the passphrase.
        context.localizedFallbackTitle = ""
        let name = face ?? "Face ID"
        var item = query("face")
        item[kSecUseAuthenticationContext as String] = context
        item[kSecReturnData as String] = true
        var found: CFTypeRef?
        switch SecItemCopyMatching(item as CFDictionary, &found) {
        case errSecSuccess: return (found as? Data).map { .secret(String(decoding: $0, as: UTF8.self)) } ?? .failed("\(name) didn’t work.")
        case errSecUserCanceled: return .cancelled
        case errSecItemNotFound: return .failed("\(name) was set up anew. Use the passphrase.")
        default: return .failed("\(name) didn’t recognise you.")
        }
    }

    /// For data that isn't encrypted: whether the device recognised its owner, by face, finger or code.
    @concurrent static func isOwner() async -> Answer {
        let context = LAContext()
        var error: NSError?
        guard context.canEvaluatePolicy(.deviceOwnerAuthentication, error: &error) else {
            // Without a code the device is open to everybody, and nothing could ever open the app again.
            return error?.code == LAError.passcodeNotSet.rawValue ? .secret("") : .failed("The device can’t ask right now. Try again.")
        }
        do {
            return try await context.evaluatePolicy(.deviceOwnerAuthentication, localizedReason: "Open your budget") ? .secret("") : .failed("You weren’t recognised.")
        } catch {
            return (error as? LAError)?.code == .userCancel ? .cancelled : .failed("You weren’t recognised.")
        }
    }

    private static func query(_ account: String) -> [String: Any] {
        var query: [String: Any] = [kSecClass as String: kSecClassGenericPassword, kSecAttrService as String: service, kSecAttrAccount as String: account]
        #if os(macOS)
        // The one that knows Touch ID, for an app that is signed for it. The other one keeps the device's key as well.
        if account == "face" { query[kSecUseDataProtectionKeychain as String] = true }
        #endif
        #if TRIAL
        query[kSecAttrService as String] = service + (SelfCheck.word(after: "--data") ?? "")
        #endif
        return query
    }

    private static func read(_ query: [String: Any]) -> String? {
        var query = query, found: CFTypeRef?
        query[kSecReturnData as String] = true
        return SecItemCopyMatching(query as CFDictionary, &found) == errSecSuccess ? (found as? Data).map { String(decoding: $0, as: UTF8.self) } : nil
    }

    private static func random() -> String? {
        var bytes = [UInt8](repeating: 0, count: 32)
        return SecRandomCopyBytes(kSecRandomDefault, bytes.count, &bytes) == errSecSuccess ? Data(bytes).base64EncodedString() : nil
    }
}
