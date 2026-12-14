import SwiftUI

@main
struct PCLinkApp: App {
    @StateObject private var connection = ConnectionModel()

    var body: some Scene {
        WindowGroup {
            RootView()
                .environmentObject(connection)
                .preferredColorScheme(.dark)
        }
    }
}
