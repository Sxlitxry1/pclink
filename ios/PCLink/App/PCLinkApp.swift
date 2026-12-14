import SwiftUI

@main
struct PCLinkApp: App {
    @StateObject private var connection = ConnectionModel()

    var body: some Scene {
        WindowGroup {
            RootView()
                .environmentObject(connection)
                .environmentObject(connection.audio)
                .preferredColorScheme(.dark)
        }
    }
}
