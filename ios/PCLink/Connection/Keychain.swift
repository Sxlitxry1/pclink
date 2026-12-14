import Foundation
import Security

/// What the phone keeps after pairing. The token is a secret: stored only in the Keychain.
struct Credentials: Codable, Equatable {
    var host: String
    var deviceId: String
    var token: String
    var pcName: String
}

enum Keychain {
    private static let service = "PCLink"
    private static let account = "pairing"

    private static var query: [String: Any] {
        [kSecClass as String: kSecClassGenericPassword,
         kSecAttrService as String: service,
         kSecAttrAccount as String: account]
    }

    static func load() -> Credentials? {
        var q = query
        q[kSecReturnData as String] = true
        q[kSecMatchLimit as String] = kSecMatchLimitOne
        var item: CFTypeRef?
        guard SecItemCopyMatching(q as CFDictionary, &item) == errSecSuccess, let data = item as? Data else { return nil }
        return try? JSONDecoder().decode(Credentials.self, from: data)
    }

    static func save(_ credentials: Credentials) throws {
        delete()
        var q = query
        q[kSecValueData as String] = try JSONEncoder().encode(credentials)
        q[kSecAttrAccessible as String] = kSecAttrAccessibleAfterFirstUnlockThisDeviceOnly
        let status = SecItemAdd(q as CFDictionary, nil)
        guard status == errSecSuccess else { throw ControlError.keychain(status) }
    }

    static func delete() {
        SecItemDelete(query as CFDictionary)
    }
}
