import SwiftUI

struct RootView: View {
    @EnvironmentObject private var connection: ConnectionModel

    var body: some View {
        if let credentials = connection.credentials {
            HomeView(credentials: credentials)
        } else {
            PairingView()
        }
    }
}
