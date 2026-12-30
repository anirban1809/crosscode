import Foundation
import Security

/// Keeps the user's OpenRouter key in the Keychain, where macOS stores passwords.
public final class OpenRouterKey: @unchecked Sendable {
    public static let shared = OpenRouterKey(service: "app.crosscode.Crosscode.openrouter")

    /// The Keychain finds an entry by the name of its service and account.
    private let service: String
    private let account = "api-key"
    private let lock = NSLock()
    /// macOS can ask the user before it hands out the key, so ask it only once.
    private var hasReadKeychain = false
    private var knownKey: String?

    init(service: String) {
        self.service = service
    }

    /// Nil when the user has not added a key. This can wait for the user, so don't call it
    /// while the window is being drawn.
    public func read() throws -> String? {
        return try lock.withLock {
            if hasReadKeychain {
                return knownKey
            }
            var query = entry
            query[kSecReturnData as String] = true
            var answer: CFTypeRef?
            let status = SecItemCopyMatching(query as CFDictionary, &answer)
            if status != errSecItemNotFound {
                try check(status, action: "read")
            }
            if let data = answer as? Data {
                knownKey = String(decoding: data, as: UTF8.self)
            }
            hasReadKeychain = true
            return knownKey
        }
    }

    /// Replaces the key that was there before.
    public func save(_ key: String) throws {
        try lock.withLock {
            try deleteEntry()
            var newEntry = entry
            newEntry[kSecValueData as String] = Data(key.utf8)
            try check(SecItemAdd(newEntry as CFDictionary, nil), action: "save")
            knownKey = key
            hasReadKeychain = true
        }
    }

    public func remove() throws {
        try lock.withLock {
            try deleteEntry()
            knownKey = nil
            hasReadKeychain = true
        }
    }

    private var entry: [String: Any] {
        return [
            kSecClass as String: kSecClassGenericPassword,
            kSecAttrService as String: service,
            kSecAttrAccount as String: account
        ]
    }

    private func deleteEntry() throws {
        let status = SecItemDelete(entry as CFDictionary)
        if status != errSecItemNotFound {
            try check(status, action: "remove")
        }
    }

    private func check(_ status: OSStatus, action: String) throws {
        if status == errSecSuccess {
            return
        }
        let reason = SecCopyErrorMessageString(status, nil) as String? ?? "Error \(status)."
        throw CrosscodeError("Crosscode could not \(action) your OpenRouter key in the Keychain. \(reason)")
    }
}
