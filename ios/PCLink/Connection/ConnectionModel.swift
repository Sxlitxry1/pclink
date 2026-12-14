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
    /// Result of the last PC command, shown under the controls.
    @Published private(set) var notice: String?

    let audio = AudioModel()
    let media = MediaModel()

    private var loop: Task<Void, Never>?
    private var socket: ControlSocket?
    private var backoff: Double = 1
    private let clock = ContinuousClock()
    private var pingsInFlight: [Int64: ContinuousClock.Instant] = [:]

    init() {
        media.send = { [weak self] message in self?.send(message) }
    }

    func closeBrowserAndLock() {
        notice = nil
        send(["t": "browser.closeAndLock"])
    }

    /// Sends a command on the live session; dropped when disconnected.
    func send(_ message: [String: Any]) {
        guard let socket, status == .connected else { return }
        Task { try? await socket.send(message) }
    }

    func pair(host: String, code: String) async throws {
        let socket = try ControlSocket(host: host)
        defer { socket.close() }
        try await socket.send(["t": "pair", "code": code, "deviceName": UIDevice.current.name])
        let reply = try await socket.receive(timeout: 10).header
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
        let welcome = try await socket.receive(timeout: 5).header
        guard welcome.t == "welcome",
              let key = welcome.sessionKey.flatMap({ Data(base64Encoded: $0) }),
              let udpPort = welcome.udpPort,
              let host = try ControlSocket.url(host: credentials.host).host else {
            throw ControlError.unexpected(welcome.t)
        }
        status = .connected
        backoff = 1
        audio.attach(AudioEndpoint(host: host, port: udpPort, sessionKey: key, bitrate: welcome.audio?.bitrate ?? 0))
        defer {
            audio.detach()
            media.clear()
        }

        // The PC also sends messages unprompted (media.state), so sending pings and
        // receiving run side by side. Either failing ends the session.
        try await withThrowingTaskGroup(of: Void.self) { group in
            group.addTask { try await self.sendPings(socket) }
            group.addTask { try await self.receiveMessages(socket) }
            do {
                _ = try await group.next()
            } catch {
                socket.close() // unblocks the other loop's pending receive
                throw error
            }
        }
    }

    private func sendPings(_ socket: ControlSocket) async throws {
        var id: Int64 = 0
        pingsInFlight = [:]
        while true {
            id += 1
            pingsInFlight = pingsInFlight.filter { $0.key > id - 10 }
            pingsInFlight[id] = clock.now
            try await socket.send(["t": "ping", "id": id, "ts": Int64(Date().timeIntervalSince1970 * 1000)])
            try await Task.sleep(for: .seconds(1))
        }
    }

    /// Times out after 5 s of silence; the PC sends a pong every second.
    private func receiveMessages(_ socket: ControlSocket) async throws {
        while true {
            let incoming = try await socket.receive(timeout: 5)
            switch incoming.header.t {
            case "pong":
                if let id = incoming.header.id, let sent = pingsInFlight.removeValue(forKey: id) {
                    let elapsed = (clock.now - sent).components
                    rttMs = Double(elapsed.seconds) * 1000 + Double(elapsed.attoseconds) / 1e15
                }
            case "browser.closed":
                let windows = incoming.header.windows ?? 0
                notice = windows == 0
                    ? "No browser was open. PC locked."
                    : "Closed \(windows) browser window\(windows == 1 ? "" : "s"). PC locked."
            case "media.state":
                media.update(try JSONDecoder().decode(MediaState.self, from: incoming.data))
            default:
                break // newer PC versions may send types this app does not know yet
            }
        }
    }
}
