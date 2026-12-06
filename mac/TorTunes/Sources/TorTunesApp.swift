import SwiftUI

@main
struct TorTunesApp: App {
    @State private var library = LibraryModel()

    var body: some Scene {
        WindowGroup {
            AlbumsView()
                .environment(library)
                .frame(minWidth: 640, minHeight: 480)
                .task {
                    await library.start()
                    if CommandLine.arguments.contains("--check") { await library.check() } // mac/check-app.sh
                }
        }
        .commands { CommandGroup(replacing: .newItem) {} } // one library window: no "New Window" (a second window would share the same engine anyway)
    }
}
