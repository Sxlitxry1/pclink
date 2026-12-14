import SwiftUI

struct HomeView: View {
    @EnvironmentObject private var connection: ConnectionModel
    @State private var confirmForget = false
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
                Section {
                    Button("Forget this PC", role: .destructive) { confirmForget = true }
                }
            }
            .listStyle(.plain)
            .navigationTitle("PCLink")
            .confirmationDialog("Forget \(credentials.pcName)? You will need to pair again.",
                                isPresented: $confirmForget, titleVisibility: .visible) {
                Button("Forget", role: .destructive) { connection.forget() }
            }
        }
        .onAppear { connection.connect() }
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
