import SwiftUI

struct RootView: View {
    @EnvironmentObject private var connection: ConnectionModel

    var body: some View {
        if let credentials = connection.credentials {
            TabView {
                HomeView(credentials: credentials)
                    .tabItem { Label("PC", systemImage: "desktopcomputer") }
                MediaView()
                    .tabItem { Label("Media", systemImage: "playpause") }
            }
        } else {
            PairingView()
        }
    }
}
