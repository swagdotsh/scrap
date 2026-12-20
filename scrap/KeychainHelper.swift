import Foundation
import Security

enum KeychainHelper {
    enum LoadResult: Equatable {
        case found(String)
        case missing
        case unavailable
    }

    // Readable after the first unlock since boot, so background launches (app refresh,
    // now playing) can still read the session while the phone is locked.
    private static let accessibility = kSecAttrAccessibleAfterFirstUnlock

    private static func baseQuery(_ key: String) -> [String: Any] {
        [kSecClass as String: kSecClassGenericPassword,
         kSecAttrAccount as String: key]
    }

    static func save(key: String, value: String) throws {
        let data = Data(value.utf8)
        let query = baseQuery(key)
        let update = SecItemUpdate(query as CFDictionary,
                                   [kSecValueData as String: data,
                                    kSecAttrAccessible as String: accessibility] as CFDictionary)
        var status = update
        if update == errSecItemNotFound {
            var attributes = query
            attributes[kSecValueData as String] = data
            attributes[kSecAttrAccessible as String] = accessibility
            status = SecItemAdd(attributes as CFDictionary, nil)
        }
        guard status == errSecSuccess else {
            throw NSError(domain: NSOSStatusErrorDomain, code: Int(status), userInfo: [NSLocalizedDescriptionKey: "Could not save credentials to Keychain (\(status))."])
        }
    }

    static func delete(key: String) throws {
        let status = SecItemDelete(baseQuery(key) as CFDictionary)
        guard status == errSecSuccess || status == errSecItemNotFound else {
            throw NSError(domain: NSOSStatusErrorDomain, code: Int(status))
        }
    }

    static func load(key: String) -> String? {
        if case .found(let value) = read(key: key) { return value }
        return nil
    }

    /// Tells a missing item apart from one the Keychain can't hand over right now
    /// (device locked since boot, or an item saved with the old when-unlocked protection).
    static func read(key: String) -> LoadResult {
        var query = baseQuery(key)
        query[kSecReturnData as String] = true
        query[kSecReturnAttributes as String] = true
        query[kSecMatchLimit as String] = kSecMatchLimitOne
        var result: AnyObject?
        let status = SecItemCopyMatching(query as CFDictionary, &result)
        switch status {
        case errSecSuccess:
            guard let item = result as? [String: Any], let data = item[kSecValueData as String] as? Data,
                  let value = String(data: data, encoding: .utf8) else { return .missing }
            if (item[kSecAttrAccessible as String] as? String) != (accessibility as String) {
                try? save(key: key, value: value)
            }
            return .found(value)
        case errSecItemNotFound:
            return .missing
        default:
            return .unavailable
        }
    }
}
