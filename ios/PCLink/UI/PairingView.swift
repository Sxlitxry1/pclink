import SwiftUI

struct PairingView: View {
    @EnvironmentObject private var connection: ConnectionModel
    @State private var host = ""
    @State private var code = ""
    @State private var error: String?
    @State private var busy = false

    var body: some View {
        VStack(alignment: .leading, spacing: 20) {
            Text("Pair with your PC")
                .font(.title2.weight(.semibold))
            Text("On the PC, open the PCLink tray menu and choose \u{201C}Pair new device\u{2026}\u{201D}. Enter the PC's Tailscale address and the code it shows.")
                .font(.subheadline)
                .foregroundStyle(.secondary)

            Field(label: "PC ADDRESS") {
                TextField("100.x.y.z or pc-name", text: $host)
                    .keyboardType(.URL)
                    .textInputAutocapitalization(.never)
                    .autocorrectionDisabled()
            }
            Field(label: "CODE") {
                TextField("000000", text: $code)
                    .keyboardType(.numberPad)
                    .font(.system(.title2, design: .monospaced))
                    .onChange(of: code) { _, new in
                        code = String(new.filter(\.isNumber).prefix(6))
                    }
            }

            if let error {
                Text(error).font(.footnote).foregroundStyle(.red)
            }

            Button {
                Task { await pair() }
            } label: {
                Text(busy ? "Pairing\u{2026}" : "Pair").frame(maxWidth: .infinity)
            }
            .buttonStyle(.borderedProminent)
            .buttonBorderShape(.roundedRectangle(radius: 4))
            .controlSize(.large)
            .disabled(busy || host.isEmpty || code.count != 6)

            Spacer()
        }
        .padding(20)
    }

    private func pair() async {
        busy = true
        error = nil
        defer { busy = false }
        do {
            try await connection.pair(host: host, code: code)
        } catch {
            self.error = error.localizedDescription
        }
    }
}

private struct Field<Content: View>: View {
    let label: String
    @ViewBuilder let content: Content

    var body: some View {
        VStack(alignment: .leading, spacing: 6) {
            Text(label).font(.caption.weight(.medium)).foregroundStyle(.secondary)
            content
                .padding(12)
                .background(Color(white: 0.12), in: RoundedRectangle(cornerRadius: 4))
        }
    }
}
