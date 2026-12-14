import Foundation
import os

/// Reorders packets and decides, every 10 ms, what to play: a packet, a concealed (lost)
/// frame, or silence while (re)buffering. The target depth adapts: it grows after underruns
/// and late packets, and shrinks slowly while the network is stable.
/// Thread-safe: packets arrive on the network queue, pulls come from the audio render thread.
final class JitterBuffer: @unchecked Sendable {
    enum Playout {
        case packet(Data)
        case conceal
        case silence
    }

    struct Stats {
        var playing = false
        var depthMs = 0
        var targetMs = 0
        var received = 0
        var lost = 0
        var late = 0
        var underruns = 0
    }

    struct Limits {
        var minFrames = 2      // 20 ms
        var startFrames = 4    // 40 ms
        var maxFrames = 30     // 300 ms
    }

    private struct State {
        var packets: [UInt32: Data] = [:]
        var next: UInt32 = 0
        var highest: UInt32 = 0
        var hasPackets = false
        var playing = false
        var targetFrames: Int
        var missesInRow = 0
        var overTargetPulls = 0
        var stablePulls = 0
        var stats = Stats()
    }

    private let limits: Limits
    private let lock: OSAllocatedUnfairLock<State>

    init(limits: Limits = Limits()) {
        self.limits = limits
        lock = OSAllocatedUnfairLock(initialState: State(targetFrames: limits.startFrames))
    }

    var stats: Stats {
        lock.withLock { state in
            var stats = state.stats
            stats.playing = state.playing
            stats.depthMs = state.playing ? max(0, Self.distance(state.next, state.highest) + 1) * AudioPacket.frameMs : 0
            stats.targetMs = state.targetFrames * AudioPacket.frameMs
            return stats
        }
    }

    func reset() {
        let start = limits.startFrames
        lock.withLock { $0 = State(targetFrames: start) }
    }

    func insert(sequence: UInt32, payload: Data) {
        let maxFrames = limits.maxFrames
        lock.withLock { state in
            state.stats.received += 1
            if state.playing && Self.distance(state.next, sequence) < 0 {
                // Arrived after its play time: the buffer is too shallow for this network.
                state.stats.late += 1
                state.targetFrames = min(state.targetFrames + 1, maxFrames)
                state.stablePulls = 0
                return
            }
            if !state.hasPackets || Self.distance(state.highest, sequence) > 0 {
                state.highest = sequence
                state.hasPackets = true
            }
            state.packets[sequence] = payload
            // Bound memory if playback stalls (e.g. audio engine interrupted).
            if state.packets.count > maxFrames * 4 { Self.restart(&state) }
        }
    }

    /// Called once per 10 ms frame from the render thread.
    func pull() -> Playout {
        let limits = limits
        return lock.withLock { state in
            if !state.playing {
                guard state.hasPackets, state.packets.count >= state.targetFrames else { return .silence }
                state.playing = true
                state.next = state.highest &- UInt32(state.targetFrames - 1)
                state.packets = state.packets.filter { Self.distance(state.next, $0.key) >= 0 }
            }

            var depth = Self.distance(state.next, state.highest) + 1

            // Drain excess depth (bursts, clock drift, or a lowered target), one frame at a time.
            state.overTargetPulls = depth > state.targetFrames + 1 ? state.overTargetPulls + 1 : 0
            if depth > state.targetFrames + 10 || state.overTargetPulls >= 100 {
                state.packets.removeValue(forKey: state.next)
                state.next &+= 1
                state.overTargetPulls = 0
                depth -= 1
            }

            state.stablePulls += 1
            if state.stablePulls >= 1000, state.targetFrames > limits.minFrames {
                state.targetFrames -= 1 // 10 s without trouble
                state.stablePulls = 0
            }

            if let packet = state.packets.removeValue(forKey: state.next) {
                state.next &+= 1
                state.missesInRow = 0
                return .packet(packet)
            }

            state.next &+= 1
            if depth > 1 {
                // Later packets exist, so this one is lost, not late.
                state.stats.lost += 1
                state.missesInRow = 0
                return .conceal
            }

            // Buffer empty: conceal briefly, then rebuffer with a deeper target.
            state.missesInRow += 1
            if state.missesInRow > 3 {
                state.stats.underruns += 1
                state.targetFrames = min(state.targetFrames + 2, limits.maxFrames)
                Self.restart(&state)
                return .silence
            }
            return .conceal
        }
    }

    private static func restart(_ state: inout State) {
        state.playing = false
        state.packets.removeAll(keepingCapacity: true)
        state.hasPackets = false
        state.missesInRow = 0
        state.overTargetPulls = 0
        state.stablePulls = 0
    }

    /// Signed distance from a to b, correct across UInt32 wraparound.
    private static func distance(_ a: UInt32, _ b: UInt32) -> Int {
        Int(Int32(bitPattern: b &- a))
    }
}
