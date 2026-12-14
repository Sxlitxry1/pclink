import Foundation

/// UDP audio wire format (docs/ARCHITECTURE.md 4.2). Integers are big-endian.
enum AudioPacket {
    static let sampleRate = 48_000
    static let channels = 2
    static let frameSamples = 480 // 10 ms per channel
    static let frameMs = 10

    static let magic: UInt8 = 0x50
    static let typeSubscribe: UInt8 = 0x01
    static let typeAudio: UInt8 = 0x02
    static let headerLength = 12

    static func subscribe(sessionKey: Data) -> Data {
        var packet = Data([magic, typeSubscribe, 0, 0])
        packet.append(sessionKey)
        return packet
    }

    /// Returns the sequence number and Opus payload, or nil if the packet is not an audio packet.
    static func parse(_ data: Data) -> (sequence: UInt32, opus: Data)? {
        guard data.count > headerLength else { return nil }
        let bytes = [UInt8](data.prefix(headerLength))
        guard bytes[0] == magic, bytes[1] == typeAudio else { return nil }
        let sequence = UInt32(bytes[4]) << 24 | UInt32(bytes[5]) << 16 | UInt32(bytes[6]) << 8 | UInt32(bytes[7])
        return (sequence, data.subdata(in: data.startIndex + headerLength ..< data.endIndex))
    }
}
