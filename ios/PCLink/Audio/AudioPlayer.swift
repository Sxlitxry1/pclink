import AVFoundation
import os

/// Plays the jitter buffer through AVAudioEngine. The render callback pulls and decodes one
/// 10 ms frame at a time, so the phone's output clock drives playback.
final class AudioPlayer: @unchecked Sendable {
    private let jitter: JitterBuffer
    private let engine = AVAudioEngine()
    private let renderer: Renderer
    private var source: AVAudioSourceNode!
    private var shouldRun = false
    private var observers: [NSObjectProtocol] = []

    /// Raised on the main queue when the engine fails to start.
    var onError: ((String) -> Void)?

    init(jitter: JitterBuffer) throws {
        self.jitter = jitter
        renderer = Renderer(jitter: jitter, decoder: try OpusPacketDecoder())
        let format = AVAudioFormat(standardFormatWithSampleRate: Double(AudioPacket.sampleRate),
                                   channels: AVAudioChannelCount(AudioPacket.channels))!
        let renderer = renderer
        source = AVAudioSourceNode(format: format) { _, _, frameCount, bufferList in
            renderer.render(frames: Int(frameCount), into: UnsafeMutableAudioBufferListPointer(bufferList))
            return noErr
        }
        engine.attach(source)
        engine.connect(source, to: engine.mainMixerNode, format: format)
        observeSystemEvents()
    }

    deinit {
        for observer in observers { NotificationCenter.default.removeObserver(observer) }
    }

    /// Linear gain 0...1, applied in the render callback. Independent of the iPhone's system volume.
    func setGain(_ gain: Float) {
        renderer.gain.withLock { $0 = gain }
    }

    func start() {
        shouldRun = true
        startEngine()
    }

    func stop() {
        shouldRun = false
        engine.stop()
        try? AVAudioSession.sharedInstance().setActive(false, options: .notifyOthersOnDeactivation)
    }

    /// Output path latency the phone adds after the jitter buffer, in milliseconds.
    var outputLatencyMs: Double {
        let session = AVAudioSession.sharedInstance()
        return (session.outputLatency + session.ioBufferDuration) * 1000
    }

    private func startEngine() {
        guard shouldRun, !engine.isRunning else { return }
        do {
            let session = AVAudioSession.sharedInstance()
            try session.setCategory(.playback, mode: .default)
            try session.setPreferredSampleRate(Double(AudioPacket.sampleRate))
            try session.setPreferredIOBufferDuration(0.005)
            try session.setActive(true)
            try engine.start()
        } catch {
            let message = "Audio could not start: \(error.localizedDescription)"
            DispatchQueue.main.async { self.onError?(message) }
        }
    }

    private func observeSystemEvents() {
        let center = NotificationCenter.default
        // Phone calls, Siri, alarms: the system stops the engine; restart when it is over.
        observers.append(center.addObserver(forName: AVAudioSession.interruptionNotification, object: nil, queue: .main) { [weak self] note in
            guard let raw = note.userInfo?[AVAudioSessionInterruptionTypeKey] as? UInt,
                  AVAudioSession.InterruptionType(rawValue: raw) == .ended else { return }
            self?.jitter.reset()
            self?.startEngine()
        })
        // Headphones plugged or unplugged, or another output route: the engine reconfigures and stops.
        observers.append(center.addObserver(forName: .AVAudioEngineConfigurationChange, object: engine, queue: .main) { [weak self] _ in
            self?.startEngine()
        })
        observers.append(center.addObserver(forName: AVAudioSession.mediaServicesWereResetNotification, object: nil, queue: .main) { [weak self] _ in
            self?.engine.stop()
            self?.startEngine()
        })
    }
}

/// Render-thread state. Holds one decoded 10 ms frame and hands it out in whatever sizes
/// the hardware asks for.
private final class Renderer: @unchecked Sendable {
    let gain = OSAllocatedUnfairLock<Float>(initialState: 1)
    private let jitter: JitterBuffer
    private let decoder: OpusPacketDecoder
    private let pcm: UnsafeMutablePointer<Float>
    private var position = AudioPacket.frameSamples // frames already played from pcm

    init(jitter: JitterBuffer, decoder: OpusPacketDecoder) {
        self.jitter = jitter
        self.decoder = decoder
        pcm = .allocate(capacity: AudioPacket.frameSamples * AudioPacket.channels)
        pcm.initialize(repeating: 0, count: AudioPacket.frameSamples * AudioPacket.channels)
    }

    deinit {
        pcm.deallocate()
    }

    func render(frames: Int, into buffers: UnsafeMutableAudioBufferListPointer) {
        guard buffers.count >= 2,
              let left = buffers[0].mData?.assumingMemoryBound(to: Float.self),
              let right = buffers[1].mData?.assumingMemoryBound(to: Float.self) else { return }
        let gain = self.gain.withLock { $0 }

        var written = 0
        while written < frames {
            if position == AudioPacket.frameSamples {
                refill()
                position = 0
            }
            let count = min(frames - written, AudioPacket.frameSamples - position)
            for i in 0..<count {
                let sample = (position + i) * 2
                left[written + i] = pcm[sample] * gain
                right[written + i] = pcm[sample + 1] * gain
            }
            written += count
            position += count
        }
    }

    private func refill() {
        let frame = AudioPacket.frameSamples
        let decoded: Int
        switch jitter.pull() {
        case .packet(let packet):
            let n = decoder.decode(packet, into: pcm, frames: frame)
            decoded = n > 0 ? n : decoder.conceal(into: pcm, frames: frame)
        case .conceal:
            decoded = decoder.conceal(into: pcm, frames: frame)
        case .silence:
            decoded = 0
        }
        let valid = max(0, min(decoded, frame)) * AudioPacket.channels
        if valid < frame * AudioPacket.channels {
            (pcm + valid).update(repeating: 0, count: frame * AudioPacket.channels - valid)
        }
    }
}
