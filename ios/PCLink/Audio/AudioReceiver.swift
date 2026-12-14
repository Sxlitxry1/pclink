import Foundation
import Network

/// Subscribes to the PC's audio stream over UDP and feeds packets to the jitter buffer.
/// The subscribe is repeated every second; it doubles as a keepalive.
final class AudioReceiver: @unchecked Sendable {
    private let connection: NWConnection
    private let queue = DispatchQueue(label: "pclink.audio.udp", qos: .userInteractive)
    private let subscribe: Data
    private let jitter: JitterBuffer
    private var timer: DispatchSourceTimer?
    private var stopped = false // touched only on queue

    init(host: String, port: UInt16, sessionKey: Data, jitter: JitterBuffer) {
        let parameters = NWParameters.udp
        parameters.serviceClass = .interactiveVoice
        connection = NWConnection(host: NWEndpoint.Host(host), port: NWEndpoint.Port(rawValue: port)!, using: parameters)
        subscribe = AudioPacket.subscribe(sessionKey: sessionKey)
        self.jitter = jitter
    }

    func start() {
        connection.start(queue: queue)
        receive()
        let timer = DispatchSource.makeTimerSource(queue: queue)
        timer.schedule(deadline: .now(), repeating: 1.0)
        timer.setEventHandler { [weak self] in
            guard let self else { return }
            self.connection.send(content: self.subscribe, completion: .idempotent)
        }
        timer.resume()
        self.timer = timer
    }

    func stop() {
        queue.async {
            self.stopped = true
            self.timer?.cancel()
            self.timer = nil
            self.connection.cancel()
        }
    }

    private func receive() {
        connection.receiveMessage { [weak self] data, _, _, error in
            guard let self else { return }
            if let data, let packet = AudioPacket.parse(data) {
                self.jitter.insert(sequence: packet.sequence, payload: packet.opus)
            }
            if self.stopped { return }
            if error == nil {
                self.receive()
            } else {
                // e.g. ICMP port unreachable while the PC restarts: keep listening.
                self.queue.asyncAfter(deadline: .now() + 0.5) { if !self.stopped { self.receive() } }
            }
        }
    }
}
