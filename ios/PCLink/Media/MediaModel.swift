import SwiftUI

/// The PC's current media session, from media.state.
struct MediaState: Decodable, Equatable {
    var available: Bool
    var app: String
    var title: String
    var artist: String
    var playing: Bool
    var positionMs: Int64
    var durationMs: Int64
    var canPlayPause: Bool
    var canNext: Bool
    var canPrev: Bool
    var canSeek: Bool
}

/// Media transport for the UI. Position is extrapolated locally between the PC's updates.
@MainActor
final class MediaModel: ObservableObject {
    @Published private(set) var state: MediaState?
    private var receivedAt = Date()

    /// Set by ConnectionModel; sends a command on the live control session.
    var send: (([String: Any]) -> Void)?

    func update(_ state: MediaState) {
        self.state = state
        receivedAt = Date()
    }

    func clear() {
        state = nil
    }

    /// Current position in milliseconds, advancing with the clock while playing.
    func positionMs(at date: Date) -> Double {
        guard let state else { return 0 }
        var position = Double(state.positionMs)
        if state.playing { position += date.timeIntervalSince(receivedAt) * 1000 }
        return min(max(position, 0), Double(state.durationMs))
    }

    func playPause() {
        send?(["t": "media", "action": "playpause"])
    }

    func next() {
        send?(["t": "media", "action": "next"])
    }

    func previous() {
        send?(["t": "media", "action": "prev"])
    }

    /// Relative seek from the current position, e.g. -10_000 for back 10 seconds.
    func skip(byMs delta: Double) {
        seek(toMs: positionMs(at: Date()) + delta)
    }

    func seek(toMs target: Double) {
        guard var state, state.canSeek else { return }
        let clamped = Int64(min(max(target, 0), Double(state.durationMs)))
        send?(["t": "media.seek", "positionMs": clamped])
        // Show the new position right away; the PC's next update confirms it.
        state.positionMs = clamped
        update(state)
    }
}
