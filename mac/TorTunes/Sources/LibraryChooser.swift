import SwiftUI
import AppKit
import UniformTypeIdentifiers

/// What the helper says about the open library (`library.current`, BRIDGE.md).
struct LibraryState: Decodable, Sendable {
    struct Missing: Decodable, Sendable { let id: String; let name: String; let file: String }
    let state: String      // "open", "choose" (nothing remembered) or "notfound" (the remembered library can't be found)
    let name: String
    let file: String
    let message: String
    let missing: Missing?
}

struct LibraryAnswer: Decodable, Sendable { let ok: Bool; let error: String; let name: String }

/// The two panels for picking a music folder and a library file.
@MainActor
enum LibraryPanels {
    static func musicFolder() -> String? {
        let panel = NSOpenPanel()
        panel.canChooseDirectories = true; panel.canChooseFiles = false; panel.allowsMultipleSelection = false
        panel.message = "Where's your music folder?"; panel.prompt = "Use This Folder"
        return panel.runModal() == .OK ? panel.url?.path : nil
    }

    static func libraryFile() -> String? {
        let panel = NSOpenPanel()
        panel.canChooseFiles = true; panel.canChooseDirectories = false; panel.allowsMultipleSelection = false
        panel.allowedContentTypes = [UTType(filenameExtension: "tortuneslibrary") ?? .data]
        panel.message = "Choose a TorTunes library file"; panel.prompt = "Open Library"
        return panel.runModal() == .OK ? panel.url?.path : nil
    }
}

/// The first screen when TorTunes has no library to open: New library, or Open library. Also asks for help when the
/// remembered library can't be found (disk not connected, or moved): while it waits, it looks only at that one file.
struct LibraryChooserView: View {
    @Environment(LibraryModel.self) private var library
    let state: LibraryState
    @State private var message = ""

    var body: some View {
        VStack(spacing: 16) {
            Text("TorTunes").font(.largeTitle.weight(.semibold))
            if let missing = state.missing {
                Text("TorTunes can't find your library “\(missing.name)” at\n\(missing.file)\n\nIs the disk or network drive connected? If it moved (for example to a backup disk), point TorTunes to the library file. Your songs, playlists and hearts come with it.")
                    .multilineTextAlignment(.center).foregroundStyle(.secondary)
            } else {
                Text(state.message.isEmpty ? "Welcome. Your music stays where it is; TorTunes only adds a small library file to your music folder." : state.message)
                    .multilineTextAlignment(.center).foregroundStyle(.secondary)
            }
            if !message.isEmpty { Text(message).foregroundStyle(.red).multilineTextAlignment(.center) }
            VStack(spacing: 8) {
                if state.missing != nil {
                    Button("Try Again") { Task { await retry(manual: true) } }.keyboardShortcut(.defaultAction)
                    Button("Locate Library File…") { Task { await library.openLibraryPanel(report: { message = $0 }) } }
                    Button("New Library…") { Task { await library.newLibraryPanel(report: { message = $0 }) } }
                } else {
                    Button("New Library…") { Task { await library.newLibraryPanel(report: { message = $0 }) } }.keyboardShortcut(.defaultAction)
                    Button("Open Library…") { Task { await library.openLibraryPanel(report: { message = $0 }) } }
                }
            }
            .controlSize(.large)
        }
        .padding(40)
        .frame(maxWidth: 480)
        .frame(maxWidth: .infinity, maxHeight: .infinity)
        .background(Color(nsColor: .windowBackgroundColor))
        // Waiting for a missing library: look only at that one remembered file every few seconds.
        .task(id: state.missing?.file) {
            guard let file = state.missing?.file else { return }
            while !Task.isCancelled {
                try? await Task.sleep(for: .seconds(3))
                if FileManager.default.fileExists(atPath: file) { await retry(manual: false); return }
            }
        }
    }

    private func retry(manual: Bool) async {
        if let error = await library.switchLibrary("library.retry", [:]) { message = manual ? "Still not found. " + error : "" }
    }
}
