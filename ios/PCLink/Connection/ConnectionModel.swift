import SwiftUI
import UIKit

/// Pairing, the authenticated session, reconnection, and round-trip time.
@MainActor
final class ConnectionModel: ObservableObject {
    enum Status: Equatable {
        case disconnected
        case connecting
        case connected
        case failed(String)
    }

    private static let maxBackoff: Double = 10

    @Published private(set) var credentials: Credentials? = Keychain.load()
    @Published private(set) var status: Status = .disconnected
    @Published private(set) var rttMs: Double?

    let audio = AudioModel()

    private var loop: Task<Void, Never>?
    private var socket: ControlSocket?
    private var backoff: Double = 1

    func pair(host: String, code: String) async throws {
        let socket = try ControlSocket(host: host)
        defer { socket.close() }
        try await socket.send(["t": "pair", "code": code, "deviceName": UIDevice.current.name])
        let reply = try await socket.receive(timeout: 10)
        guard reply.t == "paired", let deviceId = reply.deviceId, let token = reply.token else {
            throw ControlError.unexpected(reply.t)
        }
        let paired = Credentials(
            host: host.trimmingCharacters(in: .whitespaces),
            deviceId: deviceId,
            token: token,
            pcName: reply.pcName ?? host)
        try Keychain.save(paired)
        credentials = paired
        connect()
    }

    func connect() {
        guard loop == nil, let credentials else { return }
        backoff = 1
        loop = Task { await run(credentials) }
    }

    func disconnect() {
        loop?.cancel()
        loop = nil
        socket?.close()
        socket = nil
        status = .disconnected
        rttMs = nil
    }

    func forget() {
        disconnect()
        Keychain.delete()
        credentials = nil
    }

    /// Reconnects with exponential backoff until cancelled or the PC rejects this phone.
    private func run(_ credentials: Credentials) async {
        while !Task.isCancelled {
            status = .connecting
            do {
                try await session(credentials)
            } catch {
                if Task.isCancelled { return }
                status = .failed(error.localizedDescription)
                if (error as? ControlError)?.isAuthFailure == true {
                    loop = nil
                    return
                }
            }
            rttMs = nil
            try? await Task.sleep(for: .seconds(backoff))
            backoff = min(backoff * 2, Self.maxBackoff)
        }
    }

    private func session(_ credentials: Credentials) async throws {
        let socket = try ControlSocket(host: credentials.host)
        self.socket = socket
        defer { socket.close() }

        try await socket.send(["t": "hello", "v": 1, "deviceId": credentials.deviceId, "token": credentials.token])
        let welcome = try await socket.receive(timeout: 5)
        guard welcome.t == "welcome",
              let key = welcome.sessionKey.flatMap({ Data(base64Encoded: $0) }),
              let udpPort = welcome.udpPort,
              let host = try ControlSocket.url(host: credentials.host).host else {
            throw ControlError.unexpected(welcome.t)
        }
        status = .connected
        backoff = 1
        audio.attach(AudioEndpoint(host: host, port: udpPort, sessionKey: key, bitrate: welcome.audio?.bitrate ?? 0))
        defer { audio.detach() }

        let clock = ContinuousClock()
        var id: Int64 = 0
        while !Task.isCancelled {
            id += 1
            let sent = clock.now
            try await socket.send(["t": "ping", "id": id, "ts": Int64(Date().timeIntervalSince1970 * 1000)])
            let pong = try await socket.receive(timeout: 5)
            guard pong.t == "pong", pong.id == id else { throw ControlError.unexpected(pong.t) }
            let elapsed = (clock.now - sent).components
            rttMs = Double(elapsed.seconds) * 1000 + Double(elapsed.attoseconds) / 1e15
            try await Task.sleep(for: .seconds(1))
        }
    }
}
