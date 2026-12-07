import SwiftUI

@main
struct TorTunesApp: App {
    @State private var library = LibraryModel()

    var body: some Scene {
        WindowGroup {
            ContentView()
                .environment(library)
                .task {
                    await library.start()
                    if CommandLine.arguments.contains("--check") { await library.check() } // mac/check-app.sh
                    if let i = CommandLine.arguments.firstIndex(of: "--snapshot"), i + 1 < CommandLine.arguments.count {
                        await library.snapshots(into: CommandLine.arguments[i + 1]) // mac/snapshot.sh
                        NSApp.terminate(nil)
                    }
                }
        }
        .commands { CommandGroup(replacing: .newItem) {} } // one library window: no "New Window" (a second window would share the same engine anyway)
    }
}
