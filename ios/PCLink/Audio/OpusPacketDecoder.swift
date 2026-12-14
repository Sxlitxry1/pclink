import Copus
import Foundation

/// libopus decoder for 48 kHz stereo. Not thread-safe: used only on the render thread.
final class OpusPacketDecoder {
    private let decoder: OpaquePointer

    init() throws {
        var error: Int32 = 0
        guard let decoder = opus_decoder_create(Int32(AudioPacket.sampleRate), Int32(AudioPacket.channels), &error),
              error == 0 else {
            throw ControlError.unexpected("opus decoder \(error)")
        }
        self.decoder = decoder
    }

    deinit {
        opus_decoder_destroy(decoder)
    }

    /// Decodes into interleaved stereo. Returns samples per channel, or a negative libopus error.
    func decode(_ packet: Data, into output: UnsafeMutablePointer<Float>, frames: Int) -> Int {
        let result = packet.withUnsafeBytes { raw in
            opus_decode_float(decoder, raw.bindMemory(to: UInt8.self).baseAddress, Int32(packet.count),
                              output, Int32(frames), 0)
        }
        return Int(result)
    }

    /// Packet loss concealment: synthesizes a plausible frame from the decoder's history.
    func conceal(into output: UnsafeMutablePointer<Float>, frames: Int) -> Int {
        Int(opus_decode_float(decoder, nil, 0, output, Int32(frames), 0))
    }
}
