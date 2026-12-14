import SwiftUI

/// Where to receive audio, from the control session's welcome message.
struct AudioEndpoint: Equatable {
    var host: String
    var port: UInt16
    var sessionKey: Data
    var bitrate: Int
}

/// Audio streaming state for the UI. The engine keeps running while audio is enabled, even
/// when the link is down (it plays silence), so iOS keeps the app alive in the background.
@MainActor
final class AudioModel: ObservableObject {
    @Published var enabled = true { didSet { apply() } }
    @Published var muted = false { didSet { applyGain() } }
    @Published var volume: Double = 1 { didSet { applyGain() } }
    @Published private(set) var stats = JitterBuffer.Stats()
    @Published private(set) var lossPercent: Double = 0
    @Published private(set) var outputLatencyMs: Double = 0
    @Published private(set) var bitrate: Int?
    @Published private(set) var error: String?

    private let jitter = JitterBuffer()
    private var player: AudioPlayer?
    private var receiver: AudioReceiver?
    private var endpoint: AudioEndpoint?
    private var statsTimer: Timer?
    private var lastCounts = (received: 0, lost: 0)

    init() {
        do {
            player = try AudioPlayer(jitter: jitter)
            player?.onError = { [weak self] message in self?.error = message }
        } catch {
            self.error = error.localizedDescription
        }
        statsTimer = Timer.scheduledTimer(withTimeInterval: 1, repeats: true) { [weak self] _ in
            Task { @MainActor in self?.refreshStats() }
        }
    }

    /// A control session started: stream from this endpoint.
    func attach(_ endpoint: AudioEndpoint) {
        guard endpoint != self.endpoint else { return }
        stopReceiver()
        self.endpoint = endpoint
        bitrate = endpoint.bitrate
        apply()
    }

    /// The control session ended. The engine keeps running (silence) unless audio is disabled.
    func detach() {
        endpoint = nil
        stopReceiver()
    }

    private func apply() {
        if enabled {
            player?.start()
            if receiver == nil, let endpoint {
                jitter.reset()
                let receiver = AudioReceiver(host: endpoint.host, port: endpoint.port,
                                             sessionKey: endpoint.sessionKey, jitter: jitter)
                receiver.start()
                self.receiver = receiver
            }
        } else {
            stopReceiver()
            player?.stop()
        }
        applyGain()
    }

    private func stopReceiver() {
        receiver?.stop()
        receiver = nil
        jitter.reset()
    }

    private func applyGain() {
        player?.setGain(muted ? 0 : Float(volume))
    }

    private func refreshStats() {
        let current = jitter.stats
        if current.received < lastCounts.received { lastCounts = (0, 0) } // counters restart after a reset
        let received = current.received - lastCounts.received
        let lost = current.lost - lastCounts.lost
        lastCounts = (current.received, current.lost)
        lossPercent = received + lost > 0 ? Double(lost) * 100 / Double(received + lost) : 0
        stats = current
        outputLatencyMs = player?.outputLatencyMs ?? 0
    }
}
