import SwiftUI

struct HomeView: View {
    @EnvironmentObject private var connection: ConnectionModel
    @EnvironmentObject private var audio: AudioModel
    @State private var confirmForget = false
    @State private var confirmCloseAndLock = false
    let credentials: Credentials

    var body: some View {
        NavigationStack {
            List {
                Section("Connection") {
                    LabeledContent("PC", value: credentials.pcName)
                    LabeledContent("Address", value: credentials.host)
                    LabeledContent("Status") {
                        HStack(spacing: 8) {
                            Circle().fill(statusColor).frame(width: 8, height: 8)
                            Text(statusText)
                        }
                    }
                    LabeledContent("Round trip") {
                        Text(connection.rttMs.map { String(format: "%.0f ms", $0) } ?? "\u{2014}")
                            .monospacedDigit()
                    }
                    if case .failed(let message) = connection.status {
                        Text(message).font(.footnote).foregroundStyle(.secondary)
                    }
                    Button(isActive ? "Disconnect" : "Connect") {
                        isActive ? connection.disconnect() : connection.connect()
                    }
                }
                Section("Audio") {
                    Toggle("Stream PC audio", isOn: $audio.enabled)
                    HStack(spacing: 12) {
                        Button {
                            audio.muted.toggle()
                        } label: {
                            Image(systemName: audio.muted ? "speaker.slash.fill" : "speaker.wave.2.fill")
                                .frame(width: 28)
                        }
                        .buttonStyle(.borderless)
                        Slider(value: $audio.volume, in: 0...1)
                    }
                    .disabled(!audio.enabled)
                    LabeledContent("Latency") { stat(latencyText) }
                    LabeledContent("Buffer") { stat(bufferText) }
                    LabeledContent("Packet loss") { stat(audio.stats.playing ? String(format: "%.1f %%", audio.lossPercent) : "\u{2014}") }
                    LabeledContent("Bitrate") { stat(audio.bitrate.map { "\($0 / 1000) kbps" } ?? "\u{2014}") }
                    if let error = audio.error {
                        Text(error).font(.footnote).foregroundStyle(.red)
                    }
                }
                Section("PC") {
                    Button("Close browser and lock PC", role: .destructive) { confirmCloseAndLock = true }
                        .disabled(connection.status != .connected)
                    if let notice = connection.notice {
                        Text(notice).font(.footnote).foregroundStyle(.secondary)
                    }
                }
                Section {
                    Button("Forget this PC", role: .destructive) { confirmForget = true }
                }
            }
            .listStyle(.plain)
            .navigationTitle("PCLink")
            .confirmationDialog("Close all browser windows and lock \(credentials.pcName)? Unsaved form data in the browser is lost.",
                                isPresented: $confirmCloseAndLock, titleVisibility: .visible) {
                Button("Close and lock", role: .destructive) { connection.closeBrowserAndLock() }
            }
            .confirmationDialog("Forget \(credentials.pcName)? You will need to pair again.",
                                isPresented: $confirmForget, titleVisibility: .visible) {
                Button("Forget", role: .destructive) { connection.forget() }
            }
        }
        .onAppear { connection.connect() }
    }

    private func stat(_ text: String) -> some View {
        Text(text).monospacedDigit().foregroundStyle(.secondary)
    }

    /// Network one-way (RTT/2) + jitter buffer + Opus frame and lookahead + phone output path.
    private var latencyText: String {
        guard audio.stats.playing, let rtt = connection.rttMs else { return "\u{2014}" }
        let ms = rtt / 2 + Double(audio.stats.depthMs) + 12.5 + audio.outputLatencyMs
        return String(format: "~%.0f ms", ms)
    }

    private var bufferText: String {
        guard audio.stats.playing else { return audio.enabled ? "Waiting\u{2026}" : "Off" }
        return "\(audio.stats.depthMs) ms (target \(audio.stats.targetMs))"
    }

    private var isActive: Bool {
        switch connection.status {
        case .connecting, .connected: return true
        case .disconnected, .failed: return false
        }
    }

    private var statusText: String {
        switch connection.status {
        case .disconnected: return "Disconnected"
        case .connecting: return "Connecting\u{2026}"
        case .connected: return "Connected"
        case .failed: return "Not connected"
        }
    }

    private var statusColor: Color {
        switch connection.status {
        case .connected: return .green
        case .connecting, .failed: return .orange
        case .disconnected: return .gray
        }
    }
}
