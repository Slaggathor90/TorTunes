import SwiftUI

@main
struct TorTunesApp: App {
    @State private var library = LibraryModel()

    var body: some Scene {
        WindowGroup {
            ContentView()
                .environment(library)
                .onOpenURL { url in Task { await library.openLibraryFile(url.path) } } // double-clicked library file
                .task {
                    await library.start()
                    if CommandLine.arguments.contains("--check") { await library.check() } // mac/check-app.sh
                    if let i = CommandLine.arguments.firstIndex(of: "--snapshot"), i + 1 < CommandLine.arguments.count {
                        await library.snapshots(into: CommandLine.arguments[i + 1]) // mac/snapshot.sh
                        NSApp.terminate(nil)
                    }
                }
        }
        .commands {
            CommandGroup(replacing: .newItem) { // one library window: no "New Window"; the File menu opens libraries instead
                Button("New Library…") { Task { await library.newLibraryPanel() } }.keyboardShortcut("n", modifiers: [.command, .shift])
                Button("Open Library…") { Task { await library.openLibraryPanel() } }.keyboardShortcut("o", modifiers: .command)
            }
            CommandMenu("Playback") {
                Button(library.player.playing ? "Pause" : "Play") { library.playPause() }.keyboardShortcut(.space, modifiers: [])
                Button("Next") { library.next() }.keyboardShortcut(.rightArrow, modifiers: .command)
                Button("Previous") { library.previous() }.keyboardShortcut(.leftArrow, modifiers: .command)
                Divider()
                Button("Shuffle") { library.toggleShuffle() }.keyboardShortcut("s", modifiers: [.command, .option])
                Button("Repeat") { library.cycleRepeat() }.keyboardShortcut("r", modifiers: [.command, .option])
                Divider()
                Button("Volume Up") { library.setVolume(min(1, library.player.volume + 0.1)) }.keyboardShortcut(.upArrow, modifiers: .command)
                Button("Volume Down") { library.setVolume(max(0, library.player.volume - 0.1)) }.keyboardShortcut(.downArrow, modifiers: .command)
                Divider()
                Button("Show What Is Playing") { library.showNowPlaying.toggle() }.keyboardShortcut("l", modifiers: .command).disabled(library.player.track == nil)
            }
        } // one library window: no "New Window" (a second window would share the same engine anyway)
    }
}
