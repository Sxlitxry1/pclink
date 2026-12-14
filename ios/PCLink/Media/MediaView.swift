import SwiftUI

struct MediaView: View {
    @EnvironmentObject private var media: MediaModel
    @State private var scrubMs: Double?

    var body: some View {
        NavigationStack {
            Group {
                if let state = media.state, state.available {
                    content(state)
                } else {
                    ContentUnavailableView("Nothing playing", systemImage: "music.note",
                                           description: Text("Play something on the PC."))
                }
            }
            .navigationTitle("Media")
        }
    }

    private func content(_ state: MediaState) -> some View {
        VStack(spacing: 32) {
            VStack(alignment: .leading, spacing: 4) {
                Text(state.title.isEmpty ? "Unknown title" : state.title)
                    .font(.title3.weight(.semibold))
                    .lineLimit(2)
                if !state.artist.isEmpty {
                    Text(state.artist).foregroundStyle(.secondary).lineLimit(1)
                }
                Text(state.app).font(.caption).foregroundStyle(.tertiary).lineLimit(1)
            }
            .frame(maxWidth: .infinity, alignment: .leading)

            TimelineView(.periodic(from: .now, by: 0.25)) { context in
                timeline(state, now: context.date)
            }

            HStack {
                transportButton("backward.end.fill", enabled: state.canPrev) { media.previous() }
                Spacer()
                transportButton("gobackward.10", enabled: state.canSeek) { media.skip(byMs: -10_000) }
                Spacer()
                transportButton(state.playing ? "pause.fill" : "play.fill", size: 44, enabled: state.canPlayPause) {
                    media.playPause()
                }
                Spacer()
                transportButton("goforward.10", enabled: state.canSeek) { media.skip(byMs: 10_000) }
                Spacer()
                transportButton("forward.end.fill", enabled: state.canNext) { media.next() }
            }

            VStack(alignment: .leading, spacing: 8) {
                Text("FINE ADJUST").font(.caption.weight(.medium)).foregroundStyle(.secondary)
                HStack(spacing: 8) {
                    ForEach([-5, -1, 1, 5], id: \.self) { seconds in
                        Button {
                            media.skip(byMs: Double(seconds) * 1000)
                        } label: {
                            Text(seconds > 0 ? "+\(seconds) s" : "\u{2212}\(-seconds) s")
                                .monospacedDigit()
                                .frame(maxWidth: .infinity)
                        }
                        .buttonStyle(.bordered)
                        .buttonBorderShape(.roundedRectangle(radius: 4))
                    }
                }
                .disabled(!state.canSeek)
            }

            if !state.canSeek {
                Text("This app does not allow seeking from outside.")
                    .font(.footnote).foregroundStyle(.secondary)
            }
            Spacer()
        }
        .padding(20)
    }

    private func timeline(_ state: MediaState, now: Date) -> some View {
        let duration = max(Double(state.durationMs), 1)
        let position = scrubMs ?? media.positionMs(at: now)
        return VStack(spacing: 6) {
            Slider(value: Binding(get: { position }, set: { scrubMs = $0 }), in: 0...duration) { editing in
                if !editing, let target = scrubMs {
                    media.seek(toMs: target)
                    scrubMs = nil
                }
            }
            .disabled(!state.canSeek)
            HStack {
                Text(Self.format(position))
                Spacer()
                Text("\u{2212}" + Self.format(duration - position))
            }
            .font(.caption.monospacedDigit())
            .foregroundStyle(.secondary)
        }
    }

    private func transportButton(_ symbol: String, size: CGFloat = 26, enabled: Bool,
                                 action: @escaping () -> Void) -> some View {
        Button(action: action) {
            Image(systemName: symbol).font(.system(size: size))
        }
        .buttonStyle(.borderless)
        .disabled(!enabled)
    }

    private static func format(_ ms: Double) -> String {
        let total = Int(max(ms, 0) / 1000)
        let (h, m, s) = (total / 3600, total / 60 % 60, total % 60)
        return h > 0 ? String(format: "%d:%02d:%02d", h, m, s) : String(format: "%d:%02d", m, s)
    }
}
