import SwiftUI
import AppKit

struct SettingsInfo: Decodable, Sendable {
    struct Root: Decodable, Identifiable, Sendable { let id: Int; let path: String }
    struct Home: Decodable, Sendable { let enabled: Bool; let status: String }
    struct Ffmpeg: Decodable, Sendable { let found: String?; let canGet: Bool; let version: String?; let text: String }
    struct Part: Decodable, Identifiable, Sendable { let name: String; let licence: String; let url: String; let note: String; var id: String { name } }
    struct About: Decodable, Sendable { let version: String; let summary: String; let components: [Part]; let services: [Part] }
    var roots: [Root]
    var removed: Int
    var home: Home
    var resizeCover: Bool
    var coverMaxPx: Int
    var coverQuality: Int
    var folderCover: Bool
    var acoustIdKey: String
    var syncPreview: Bool
    var ffmpeg: Ffmpeg
    let dataFolder: String
    let logsFolder: String
    let about: About
}

private struct HomeAnswer: Decodable, Sendable { let status: String }

@MainActor @Observable
final class SettingsModel {
    var info: SettingsInfo?
    var homeStatus = ""
    var busy = ""
    var problem: String?

    func load(_ host: HostConnection) async { info = try? await host.call("settings.get", as: SettingsInfo.self); homeStatus = info?.home.status ?? "" }

    func save(_ host: HostConnection, _ params: [String: any Sendable]) { Task { _ = try? await host.call("settings.set", params, as: Ignored.self) } }

    func run(_ host: HostConnection, _ method: String, _ params: [String: any Sendable] = [:], busy text: String = "") async {
        busy = text
        do { _ = try await host.call(method, params, as: Ignored.self) } catch { problem = error.localizedDescription }
        busy = ""
        await load(host)
    }
}

/// Settings, in the order of the Windows page: library folders, library disk, cover art, online lookup, sync, tools, about.
struct SettingsView: View {
    @Environment(LibraryModel.self) private var library
    @State private var model = SettingsModel()
    @State private var removing: SettingsInfo.Root?
    @State private var customizing = false

    var body: some View {
        ScrollView {
            VStack(alignment: .leading, spacing: 28) {
                Text("Settings").font(.system(size: 40, weight: .bold)).tracking(-0.8)
                if let info = model.info { content(info) } else { ProgressView() }
            }
            .padding(24).frame(maxWidth: 720, alignment: .leading).frame(maxWidth: .infinity, alignment: .leading)
        }
        .task { await model.load(library.host) }
        .sheet(isPresented: $customizing) { SidebarLayoutSheet() }
        .alert("Remove library folder?", isPresented: Binding(get: { removing != nil }, set: { if !$0 { removing = nil } }), presenting: removing) { root in
            Button("Remove", role: .destructive) { Task { await model.run(library.host, "library.removeRoot", ["id": root.id]) } }
            Button("Cancel", role: .cancel) {}
        } message: { _ in Text("Its songs disappear from TorTunes. The files on disk are not touched.") }
        .alert("Something went wrong", isPresented: Binding(get: { model.problem != nil }, set: { if !$0 { model.problem = nil } })) {
            Button("OK") { model.problem = nil }
        } message: { Text(model.problem ?? "") }
    }

    @ViewBuilder private func content(_ info: SettingsInfo) -> some View {
        let host = library.host
        section("Library") {
            if let current = library.currentLibrary {
                Text(current.name).font(.headline)
                Text(current.file).font(.callout).foregroundStyle(.secondary).textSelection(.enabled)
            }
            HStack {
                Button("Open Library…") { Task { await library.openLibraryPanel() } }
                Button("New Library…") { Task { await library.newLibraryPanel() } }
            }
            Text("Your music files are the masters. TorTunes looks for new files when the library opens and when you press Rescan.").font(.callout).foregroundStyle(.secondary)
            if info.roots.isEmpty { Text("No folders yet.").foregroundStyle(.secondary) }
            ForEach(info.roots) { root in
                HStack {
                    Image(systemName: "folder"); Text(root.path).lineLimit(1).truncationMode(.middle)
                    Spacer()
                }
            }
            HStack {
                Button("Rescan") { Task { await model.run(host, "library.rescan") } }
                Button("Full Rescan") { Task { await model.run(host, "library.rescan", ["force": true]) } }
            }
            if info.removed > 0 {
                HStack {
                    Text(info.removed == 1 ? "1 song was deleted from the library with its file kept on disk." : "\(info.removed) songs were deleted from the library with their files kept on disk.").foregroundStyle(.secondary)
                    Button("Restore") { Task { await model.run(host, "library.restoreRemoved") } }
                }
            }
        }
        section("Saved with the library") {
            Text("Your playlists, hearts and history are saved in a .tortunes folder next to your library file, so another computer that opens the library sees the same. Your music files are never touched.").font(.callout).foregroundStyle(.secondary)
            if !model.homeStatus.isEmpty { Text(model.homeStatus).font(.callout).foregroundStyle(.secondary) }
        }
        section("Sidebar") {
            Text("Choose which Library pages the sidebar shows, and their order.").font(.callout).foregroundStyle(.secondary)
            Button("Customize sidebar…") { customizing = true }
        }
        section("Cover art in the tag editor") {
            Toggle("Resize images when embedding", isOn: bind(info.resizeCover, "resizeCover") { $0.resizeCover = $1 })
            Stepper("Max size: \(info.coverMaxPx) px", value: bind(info.coverMaxPx, "coverMaxPx") { $0.coverMaxPx = $1 }, in: 200...4000, step: 100).disabled(!info.resizeCover)
            Stepper("JPEG quality: \(info.coverQuality)", value: bind(info.coverQuality, "coverQuality") { $0.coverQuality = $1 }, in: 50...100, step: 5).disabled(!info.resizeCover)
            Toggle("Also save cover.jpg in the album folder", isOn: bind(info.folderCover, "folderCover") { $0.folderCover = $1 })
        }
        section("Online lookup") {
            Text("Identifying songs by sound uses the free AcoustID service. Paste your own application key from acoustid.org.").font(.callout).foregroundStyle(.secondary)
            TextField("AcoustID application key", text: bind(info.acoustIdKey, "acoustIdKey") { $0.acoustIdKey = $1 }).textFieldStyle(.roundedBorder)
        }
        section("Sync") {
            Toggle("Show a preview of the changes before syncing", isOn: bind(info.syncPreview, "syncPreview") { $0.syncPreview = $1 })
        }
        section("Tools") {
            Text((info.ffmpeg.found != nil ? "✓ " : "✗ ") + info.ffmpeg.text).textSelection(.enabled)
            if info.ffmpeg.canGet {
                HStack {
                    Button(info.ffmpeg.found == nil ? "Get ffmpeg" : "Update ffmpeg") { Task { await model.run(host, "ffmpeg.get", busy: "Downloading ffmpeg…") } }.disabled(!model.busy.isEmpty)
                    if !model.busy.isEmpty { ProgressView().controlSize(.small); Text(model.busy).foregroundStyle(.secondary) }
                }
            }
        }
        section("Data") {
            HStack {
                Button("Open data folder") { NSWorkspace.shared.open(URL(fileURLWithPath: info.dataFolder)) }
                Button("Open sync logs") {
                    try? FileManager.default.createDirectory(atPath: info.logsFolder, withIntermediateDirectories: true)
                    NSWorkspace.shared.open(URL(fileURLWithPath: info.logsFolder))
                }
            }
        }
        section("About and licences") {
            Text(info.about.version).fontWeight(.semibold)
            Text(info.about.summary)
            parts("Built with", info.about.components)
            parts("Online services (only when you ask for a lookup)", info.about.services)
        }
    }

    private func section<C: View>(_ title: String, @ViewBuilder _ body: () -> C) -> some View {
        VStack(alignment: .leading, spacing: 10) { Text(title).font(.title3.bold()); body() }
    }

    private func parts(_ title: String, _ items: [SettingsInfo.Part]) -> some View {
        VStack(alignment: .leading, spacing: 4) {
            Text(title).fontWeight(.semibold).padding(.top, 6)
            ForEach(items) { c in
                VStack(alignment: .leading, spacing: 0) {
                    HStack(spacing: 8) { if let url = URL(string: c.url) { Link(c.name, destination: url) } else { Text(c.name) }; Text(c.licence).foregroundStyle(.secondary) }
                    if !c.note.isEmpty { Text(c.note).font(.caption).foregroundStyle(.secondary) }
                }
            }
        }
    }

    /// A control bound to one saved choice: shows the stored value, updates it at once and tells the helper.
    private func bind<V: Sendable>(_ value: V, _ key: String, _ set: @escaping (inout SettingsInfo, V) -> Void) -> Binding<V> {
        Binding(get: { value }, set: { new in
            if model.info != nil { set(&model.info!, new) }
            model.save(library.host, [key: new])
        })
    }

    private func addFolder() {
        let panel = NSOpenPanel()
        panel.canChooseDirectories = true; panel.canChooseFiles = false; panel.prompt = "Add"
        guard panel.runModal() == .OK, let url = panel.url else { return }
        Task { await library.addFolder(url); await model.load(library.host) }
    }
}

/// Customize sidebar: switches to turn Library pages on and off, drag to reorder (as in the Windows dialog).
struct SidebarLayoutSheet: View {
    @Environment(LibraryModel.self) private var library
    @Environment(\.dismiss) private var dismiss
    @State private var rows: [SidebarItem] = []
    @State private var warning = false

    var body: some View {
        VStack(alignment: .leading, spacing: 12) {
            Text("Customize sidebar").font(.title3.bold())
            Text("Turn pages on or off, and drag them to change the order.").foregroundStyle(.secondary)
            List {
                ForEach($rows) { $row in
                    HStack {
                        Image(systemName: ContentView.symbol(for: row.tag)).frame(width: 24)
                        Text(row.title)
                        Spacer()
                        Toggle("", isOn: $row.on).labelsHidden().toggleStyle(.switch)
                    }
                }
                .onMove { rows.move(fromOffsets: $0, toOffset: $1) }
            }
            .frame(height: 300)
            if warning { Text("Keep at least one page on.").foregroundStyle(.red) }
            HStack {
                Button("Reset to default") { Task { _ = try? await library.host.call("sidebar.set", ["reset": true], as: Ignored.self); rows = await load(); warning = false } }
                Spacer()
                Button("Cancel", role: .cancel) { dismiss() }.keyboardShortcut(.cancelAction)
                Button("Save") { save() }.keyboardShortcut(.defaultAction)
            }
        }
        .padding(20).frame(width: 440)
        .task { rows = await load() }
    }

    private func load() async -> [SidebarItem] { (try? await library.host.call("sidebar.get", as: [SidebarItem].self)) ?? [] }

    private func save() {
        guard rows.contains(where: \.on) else { warning = true; return }
        let payload: [[String: any Sendable]] = rows.map { ["tag": $0.tag, "on": $0.on] }
        Task {
            _ = try? await library.host.call("sidebar.set", ["rows": payload], as: Ignored.self)
            await library.reloadSidebar()
            dismiss()
        }
    }
}
