import Foundation

enum ControlError: LocalizedError {
    case invalidHost
    case timeout
    case server(String)
    case unexpected(String)
    case keychain(OSStatus)

    /// The PC rejected this phone's identity; retrying will not help.
    var isAuthFailure: Bool {
        if case .server(let code) = self { return code == "unauthorized" }
        return false
    }

    var errorDescription: String? {
        switch self {
        case .invalidHost: return "Enter the PC's Tailscale address."
        case .timeout: return "The PC did not respond."
        case .server("pairing_failed"): return "Wrong or expired code."
        case .server("unauthorized"): return "This PC no longer accepts this phone. Pair again."
        case .server(let code): return "PC error: \(code)"
        case .unexpected(let type): return "Unexpected reply: \(type)"
        case .keychain(let status): return "Keychain error \(status)"
        }
    }
}

/// One message from the PC. Fields are optional because each message type uses a subset.
struct ServerMessage: Decodable, Sendable {
    let t: String
    let code: String?
    let deviceId: String?
    let token: String?
    let pcName: String?
    let id: Int64?
    let sessionKey: String?
    let udpPort: UInt16?
    let audio: AudioConfig?
    let windows: Int?

    struct AudioConfig: Decodable, Sendable {
        let bitrate: Int
    }
}

/// A received message: its common fields, plus the raw JSON for type-specific decoding.
struct Incoming: Sendable {
    let header: ServerMessage
    let data: Data
}

/// The control WebSocket (docs/ARCHITECTURE.md 4.1). URLSessionWebSocketTask is thread-safe.
final class ControlSocket: @unchecked Sendable {
    static let defaultPort = 47800

    private let task: URLSessionWebSocketTask

    init(host: String) throws {
        task = URLSession.shared.webSocketTask(with: try Self.url(host: host))
        task.maximumMessageSize = 4096
        task.resume()
    }

    static func url(host: String) throws -> URL {
        let trimmed = host.trimmingCharacters(in: .whitespaces)
        let hostPort = trimmed.contains(":") ? trimmed : "\(trimmed):\(defaultPort)"
        guard !trimmed.isEmpty, let url = URL(string: "ws://\(hostPort)/v1/control"), url.host != nil else {
            throw ControlError.invalidHost
        }
        return url
    }

    func send(_ message: [String: Any]) async throws {
        let data = try JSONSerialization.data(withJSONObject: message)
        try await task.send(.string(String(decoding: data, as: UTF8.self)))
    }

    /// Waits for the next message. On timeout the socket is closed, since a receive cannot be cancelled.
    func receive(timeout seconds: Double) async throws -> Incoming {
        try await withThrowingTaskGroup(of: Incoming.self) { group in
            group.addTask { try await self.receiveOne() }
            group.addTask {
                try await Task.sleep(for: .seconds(seconds))
                self.close()
                throw ControlError.timeout
            }
            defer { group.cancelAll() }
            guard let message = try await group.next() else { throw ControlError.timeout }
            return message
        }
    }

    func close() {
        task.cancel(with: .normalClosure, reason: nil)
    }

    private func receiveOne() async throws -> Incoming {
        let data: Data
        switch try await task.receive() {
        case .string(let text): data = Data(text.utf8)
        case .data(let bytes): data = bytes
        @unknown default: throw ControlError.unexpected("frame")
        }
        let message = try JSONDecoder().decode(ServerMessage.self, from: data)
        if message.t == "error" { throw ControlError.server(message.code ?? "error") }
        return Incoming(header: message, data: data)
    }
}
