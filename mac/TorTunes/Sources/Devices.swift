import SwiftUI

struct DeviceRow: Decodable, Identifiable, Sendable, Hashable {
    let id: String
    let name: String
    let connected: Bool
    let chosen: Bool
    let `where`: String
    let syncing: Bool
    var tag: String { "device:" + id }
}

struct CreatedDevice: Decodable, Sendable { let id: String }

struct PlanSummary: Decodable, Sendable {
    let connected: Bool
    let changes: Bool?
    let fits: Bool?
    let add: Int?, replace: Int?, updateTags: Int?, move: Int?, repair: Int?, delete: Int?, unchanged: Int?
    let totalBytes: Int?, freeBytes: Int?, otherBytes: Int?, keptBytes: Int?, toAddBytes: Int?, toRemoveBytes: Int?, projectedFree: Int?
}

struct VolumeRow: Decodable, Identifiable, Sendable, Hashable {
    let id: String
    let label: String
    let path: String
    let removable: Bool
    let totalBytes: Int
    let freeBytes: Int
    let format: String
}

extension LibraryModel {
    func loadDevices() async {
        devices = (try? await host.call("devices.list", as: [DeviceRow].self)) ?? []
        presetSongs = ((try? await host.call("devices.membership", as: [String: [Int]].self)) ?? [:]).mapValues(Set.init)
    }
    /// "Add sync preset…": pick a folder or a disk to sync to. Nothing is written there until a sync is started (and sync is not built yet).
    func addDevice() {
        let panel = NSOpenPanel()
        panel.canChooseDirectories = true; panel.canChooseFiles = false; panel.canCreateDirectories = true
        panel.message = "Choose the card or folder this preset syncs to"
        guard panel.runModal() == .OK, let url = panel.url else { return }
        Task {
            do {
                let made = try await host.call("devices.create", ["name": url.lastPathComponent, "folder": url.path, "all": true], as: CreatedDevice.self)
                await loadDevices(); page = "device:" + made.id
            } catch { problem = error.localizedDescription }
        }
    }
    var currentDevice: DeviceRow? { devices.first { $0.tag == page } }
}

// MARK: device page data

struct DeviceInfo: Decodable, Sendable {
    let id: String, name: String
    let connected: Bool, chosen: Bool, isVolume: Bool
    let destination: String, `where`: String, subfolder: String
    let maxBitDepth: Int, maxSampleRate: Int
    let passThrough: [String]
    let coverMode: String, coverMaxPx: Int, pattern: String
    let exportPlaylists: Bool, writePlayerFiles: Bool, selectionEmpty: Bool
    let syncing: Bool, busy: Bool
    let message: String
    let allowedBitDepths: [Int], allowedSampleRates: [Int]
}
struct TreeRow: Decodable, Identifiable, Sendable {
    let index: Int, kind: String, key: String, name: String, detail: String, depth: Int
    let expanded: Bool, hasChildren: Bool, state: String, size: String
    var id: String { "\(index)|\(kind)|\(key)" }
}
struct TreeReply: Decodable, Sendable { let rows: [TreeRow]; let summary: String }
struct StorageInfo: Decodable, Sendable { let total: Int, free: Int, other: Int, kept: Int, toAdd: Int, toRemove: Int, projectedFree: Int, fits: Bool }
struct ContentItem: Decodable, Identifiable, Sendable {
    let status: String, badge: String, title: String, subtitle: String, size: String, note: String
    let trackId: Int?
    var id: String { subtitle + "|" + title + "|" + badge }
}
struct ContentsReply: Decodable, Sendable { let connected: Bool; let summary: String; let next: String; let nextDetail: String; let storage: StorageInfo?; let rows: [ContentItem] }
struct SyncProgress: Decodable, Sendable {
    struct Row: Decodable, Identifiable, Sendable { let path: String, activity: String, state: String; let error: String?; var id: String { path } }
    let presetId: String, title: String, status: String, timeLeft: String
    let done: Int, total: Int
    let running: Bool, stopRequested: Bool
    let logPath: String?, summary: String?
    let rows: [Row]
}
struct SyncPreview: Decodable, Identifiable, Sendable {
    struct Section: Decodable, Identifiable, Sendable { let title: String, count: Int, lines: [String]; var id: String { title } }
    let presetId: String, title: String, summary: String
    let sections: [Section]
    var id: String { presetId + title }
}
struct LogRun: Decodable, Identifiable, Sendable { let path: String, at: String, summary: String, errors: Int, cancelled: Bool; var id: String { path } }

extension LibraryModel {
    /// Events from the helper that the device page listens to: the sync's progress, its preview question, and "something changed".
    func handleSyncEvent(_ event: HostEvent) -> Bool {
        switch event.name {
        case "sync.progress":
            guard let data = try? JSONSerialization.data(withJSONObject: event.data), let p = try? JSONDecoder().decode(SyncProgress.self, from: data) else { return true }
            syncProgress = p
            if !p.running { deviceVersion += 1 }
            return true
        case "sync.preview":
            if let data = try? JSONSerialization.data(withJSONObject: event.data) { syncPreview = try? JSONDecoder().decode(SyncPreview.self, from: data) }
            return true
        case "device.refresh":
            deviceVersion += 1; return true
        default: return false
        }
    }

    func startSync(_ id: String) {
        Task {
            struct Started: Decodable, Sendable { let kind: String; let message: String }
            if let r = try? await host.call("device.sync", ["id": id], as: Started.self), r.kind != "Started", !r.message.isEmpty, r.kind != "Cancelled" {
                notice = Notice(kind: r.kind == "UpToDate" ? "info" : "error", message: r.message, canUndo: false)
            }
        }
    }
    func answerPreview(_ yes: Bool, skipAgain: Bool) {
        syncPreview = nil
        Task { _ = try? await host.call("sync.answer", ["yes": yes, "skipAgain": skipAgain], as: Ignored.self) }
    }
    func stopSync() { Task { _ = try? await host.call("sync.stop", as: Ignored.self) } }
    func dismissSync() { syncProgress = nil; Task { _ = try? await host.call("sync.dismiss", as: Ignored.self) } }
}

// MARK: the page

/// A sync preset as a device (Windows: DevicePage): what is on it, what to put on it, and the Sync button.
struct DeviceView: View {
    @Environment(LibraryModel.self) private var library
    let device: DeviceRow
    @State private var info: DeviceInfo?
    @State private var tree: TreeReply?
    @State private var filter = ""
    @State private var contents: ContentsReply?
    @State private var statusFilter = "Everything"
    @State private var showSettings = false
    @State private var logs: [LogRun] = []
    @State private var logText: (title: String, text: String, path: String)?
    @State private var loading = false

    private var progress: SyncProgress? { library.syncProgress?.presetId == device.id ? library.syncProgress : nil }

    var body: some View {
        VStack(alignment: .leading, spacing: 12) {
            header
            if let next = contents?.next, !next.isEmpty { Text(next).font(.headline).help(contents?.nextDetail ?? "") }
            if let s = contents?.storage { StorageBar(info: s).frame(maxWidth: 560) }
            HSplitView {
                selection.frame(minWidth: 280, idealWidth: 380, maxWidth: 520)
                if let progress { ProgressPanel(progress: progress) } else { contentsList.frame(minWidth: 340) }
            }
        }
        .padding(24).frame(maxWidth: .infinity, maxHeight: .infinity, alignment: .topLeading)
        .task(id: "\(device.id)|\(device.connected)|\(library.deviceVersion)") { await loadAll() }
        .sheet(isPresented: $showSettings) { if let info { PresetSettingsSheet(info: info) { Task { await loadAll() } } } }
        .sheet(item: Binding(get: { logText.map { LogView(title: $0.title, text: $0.text, path: $0.path) } }, set: { if $0 == nil { logText = nil } })) { LogSheet(log: $0) }
    }

    private var header: some View {
        HStack(alignment: .center, spacing: 12) {
            Image(systemName: "sdcard").font(.title).foregroundStyle(device.connected ? Color.amberFill : .secondary)
            VStack(alignment: .leading, spacing: 2) {
                HStack(spacing: 10) {
                    Text(device.name).font(.system(size: 34, weight: .bold)).tracking(-0.7).lineLimit(1)
                    Text(device.connected ? "Connected" : device.chosen ? "Not connected" : "No destination")
                        .font(.caption).padding(.horizontal, 8).padding(.vertical, 3)
                        .background(Capsule().fill(device.connected ? Color.green.opacity(0.22) : Color.secondary.opacity(0.18)))
                }
                if let info { Text("\(info.where)  ·  FLAC, max \(info.maxBitDepth)-bit / \(String(format: "%g", Double(info.maxSampleRate) / 1000)) kHz" + (info.coverMode == "resize" ? "  ·  covers ≤ \(info.coverMaxPx) px" : "")).font(.callout).foregroundStyle(.secondary).lineLimit(1) }
            }
            Spacer()
            Menu("Logs", systemImage: "doc.text") {
                if logs.isEmpty { Text("No syncs yet") }
                ForEach(logs) { r in
                    Button("\(r.at) — \(r.summary)") { Task { await openLog(r.path) } }
                }
            }
            .menuStyle(.button).fixedSize().onAppear { Task { await loadLogs() } }
            Button("Settings", systemImage: "gearshape") { showSettings = true }.disabled(info == nil)
            Button { library.startSync(device.id) } label: {
                Label("Sync", systemImage: "arrow.triangle.2.circlepath").padding(.horizontal, 10).padding(.vertical, 2)
            }
            .buttonStyle(.plain).foregroundStyle(Color.onAmber).background(Capsule().fill(Color.amberFill.opacity(canSync ? 1 : 0.35)))
            .disabled(!canSync)
            // Why it is greyed out; nothing when it can be used. (A disabled button still shows its help text on a Mac.)
            .help(canSync ? "" : (info?.message ?? ""))
        }
    }

    private var canSync: Bool { (info?.connected ?? device.connected) && !(info?.busy ?? false) && progress?.running != true }

    // MARK: left: what goes on the device

    private var selection: some View {
        VStack(alignment: .leading, spacing: 8) {
            HStack { Text("Library").font(.headline); Spacer(); Text(tree?.summary ?? "").font(.caption).foregroundStyle(.secondary) }
            TextField("Find artist, album or song", text: $filter).textFieldStyle(.roundedBorder)
                .onChange(of: filter) { _, _ in Task { await loadTree() } }
            List {
                ForEach(tree?.rows ?? []) { row in
                    HStack(spacing: 6) {
                        Image(systemName: row.hasChildren ? (row.expanded ? "chevron.down" : "chevron.right") : "").font(.caption2).frame(width: 12).foregroundStyle(.secondary)
                        Button { Task { await toggle(row.index) } } label: {
                            Image(systemName: row.state == "Checked" ? "checkmark.square.fill" : row.state == "Partial" ? "minus.square.fill" : "square")
                                .foregroundStyle(row.state == "Unchecked" ? Color.secondary : Color.amberFill)
                        }.buttonStyle(.plain)
                        Text(row.name).lineLimit(1).fontWeight(row.depth == 0 ? .semibold : .regular)
                        Spacer(minLength: 6)
                        Text(row.detail).font(.caption).foregroundStyle(.secondary).lineLimit(1)
                    }
                    .padding(.leading, CGFloat(row.depth) * 16)
                    .contentShape(Rectangle())
                    .onTapGesture { if row.hasChildren { Task { await expand(row.index) } } }
                }
            }
            .listStyle(.plain)
        }
        .padding(.trailing, 8)
    }

    // MARK: right: what is on the device

    private var contentsList: some View {
        let rows = (contents?.rows ?? []).filter {
            switch statusFilter {
            case "New": $0.status == "Pending"
            case "Edits": $0.status == "OutOfDate"
            case "Removals": $0.status == "WillBeRemoved"
            case "Converted": $0.status == "Converted"
            default: true
            }
        }
        return VStack(alignment: .leading, spacing: 8) {
            HStack {
                Text("On the device").font(.headline)
                Text(contents?.summary ?? "").font(.caption).foregroundStyle(.secondary)
                if loading { ProgressView().controlSize(.small) }
                Spacer()
                Picker("", selection: $statusFilter) { ForEach(["Everything", "New", "Edits", "Removals", "Converted"], id: \.self) { Text($0) } }.labelsHidden().fixedSize()
            }
            if rows.isEmpty {
                Text((contents?.rows.isEmpty ?? true) ? (info?.selectionEmpty == true ? "Tick artists, albums, songs or playlists on the left to choose what goes on this device." : "Nothing here yet.") : "Nothing matches this filter.")
                    .foregroundStyle(.secondary).frame(maxWidth: .infinity, maxHeight: .infinity)
            } else {
                List(rows) { r in
                    HStack(spacing: 10) {
                        VStack(alignment: .leading, spacing: 1) {
                            Text(r.title).lineLimit(1)
                            Text(r.subtitle).font(.caption).foregroundStyle(.secondary).lineLimit(1)
                        }
                        Spacer(minLength: 8)
                        Text(r.badge).font(.caption).padding(.horizontal, 7).padding(.vertical, 2).background(Capsule().fill(badgeColor(r.status).opacity(0.25)))
                        Text(r.size).font(.caption).monospacedDigit().foregroundStyle(.secondary).frame(width: 64, alignment: .trailing)
                    }
                    .help(r.note)
                }
                .listStyle(.plain)
            }
        }
        .padding(.leading, 8)
    }

    private func badgeColor(_ status: String) -> Color {
        switch status {
        case "Synced": .blue
        case "Converted": .purple
        case "Pending": .green
        case "OutOfDate": .orange
        default: .red
        }
    }

    // MARK: loading

    private func loadAll() async {
        info = try? await library.host.call("device.get", ["id": device.id], as: DeviceInfo.self)
        await loadTree()
        await loadContents()
    }
    private func loadTree() async { tree = try? await library.host.call("device.tree", ["id": device.id, "filter": filter], as: TreeReply.self) }
    private func loadContents() async {
        loading = true; defer { loading = false }
        contents = try? await library.host.call("device.contents", ["id": device.id], as: ContentsReply.self)
    }
    private func toggle(_ index: Int) async {
        tree = try? await library.host.call("device.tree.toggle", ["id": device.id, "index": index, "filter": filter], as: TreeReply.self)
        info = try? await library.host.call("device.get", ["id": device.id], as: DeviceInfo.self)
        await loadContents()
    }
    private func expand(_ index: Int) async { tree = try? await library.host.call("device.tree.expand", ["id": device.id, "index": index, "filter": filter], as: TreeReply.self) }
    private func loadLogs() async { logs = (try? await library.host.call("device.logs", ["id": device.id], as: [LogRun].self)) ?? [] }
    private func openLog(_ path: String) async {
        struct T: Decodable, Sendable { let text: String }
        let text = (try? await library.host.call("device.log", ["path": path], as: T.self))?.text ?? "Couldn't open the log."
        logText = (URL(fileURLWithPath: path).lastPathComponent, text, path)
    }
}

private struct LogView: Identifiable { let id = UUID(); let title: String; let text: String; let path: String }
private struct LogSheet: View {
    @Environment(\.dismiss) private var dismiss
    let log: LogView
    var body: some View {
        VStack(alignment: .leading, spacing: 10) {
            Text(log.title).font(.headline)
            ScrollView([.vertical, .horizontal]) { Text(log.text).font(.system(size: 11, design: .monospaced)).textSelection(.enabled).frame(maxWidth: .infinity, alignment: .topLeading) }
                .padding(8).background(RoundedRectangle(cornerRadius: 6).fill(.quaternary.opacity(0.4)))
            HStack { Button("Show in Finder") { NSWorkspace.shared.activateFileViewerSelecting([URL(fileURLWithPath: log.path)]) }; Spacer(); Button("Close") { dismiss() }.keyboardShortcut(.defaultAction) }
        }
        .padding(20).frame(width: 820, height: 520)
    }
}

/// The storage bar of SPEC §7.2: other files, music already synced, to be added, free after the sync.
private struct StorageBar: View {
    let info: StorageInfo
    var body: some View {
        let total = max(1, info.total)
        let parts: [(Color, Int)] = [(.gray.opacity(0.55), info.other), (Color.amberFill.opacity(0.6), info.kept), (Color.amberFill, info.toAdd)]
        VStack(alignment: .leading, spacing: 4) {
            GeometryReader { geo in
                HStack(spacing: 0) {
                    ForEach(0..<parts.count, id: \.self) { i in Rectangle().fill(parts[i].0).frame(width: geo.size.width * CGFloat(parts[i].1) / CGFloat(total)) }
                    Spacer(minLength: 0)
                }
                .background(RoundedRectangle(cornerRadius: 4).fill(.quaternary)).clipShape(RoundedRectangle(cornerRadius: 4))
            }
            .frame(height: 10)
            Text("\(bytes(info.free)) free now" + (info.toAdd > 0 || info.toRemove > 0 ? ", \(bytes(info.projectedFree)) after the sync" : "") + (info.fits ? "" : " · the songs don't fit on this device"))
                .font(.caption).foregroundStyle(info.fits ? Color.secondary : Color.red)
        }
    }
    private func bytes(_ n: Int) -> String { ByteCountFormatter.string(fromByteCount: Int64(n), countStyle: .file) }
}

// MARK: sync progress

private struct ProgressPanel: View {
    @Environment(LibraryModel.self) private var library
    let progress: SyncProgress
    var body: some View {
        VStack(alignment: .leading, spacing: 10) {
            Text(progress.title).font(.headline)
            ProgressView(value: Double(progress.done), total: Double(max(1, progress.total))).tint(Color.amberFill)
            HStack { Text(progress.status).lineLimit(1).font(.callout); Spacer(); Text(progress.timeLeft).font(.caption).foregroundStyle(.secondary) }
            if !progress.running, let summary = progress.summary { Text(summary).font(.callout).foregroundStyle(.secondary) }
            List(progress.rows) { r in
                HStack(spacing: 8) {
                    Image(systemName: r.error != nil || r.state == "Failed" ? "exclamationmark.triangle.fill" : r.state == "Done" ? "checkmark.circle" : "arrow.right.circle")
                        .foregroundStyle(r.error != nil || r.state == "Failed" ? .red : r.state == "Done" ? Color.green : Color.amberFill)
                    VStack(alignment: .leading, spacing: 1) {
                        Text(r.path).lineLimit(1).font(.callout)
                        Text(r.error ?? r.activity).font(.caption).foregroundStyle(r.error != nil ? .red : .secondary).lineLimit(1)
                    }
                }
            }
            .listStyle(.plain)
            HStack {
                Spacer()
                if progress.running { Button("Stop") { library.stopSync() }.disabled(progress.stopRequested) }
                else { Button("Done") { library.dismissSync() }.keyboardShortcut(.defaultAction) }
            }
        }
        .padding(.leading, 8)
    }
}

/// "Sync "name"?": what the sync will do, before it does it (SPEC §7.4).
struct SyncPreviewSheet: View {
    @Environment(LibraryModel.self) private var library
    let preview: SyncPreview
    @State private var skipAgain = false
    var body: some View {
        VStack(alignment: .leading, spacing: 12) {
            Text(preview.title).font(.title3.bold())
            Text(preview.summary).foregroundStyle(.secondary)
            ScrollView {
                VStack(alignment: .leading, spacing: 6) {
                    ForEach(preview.sections) { s in
                        DisclosureGroup("\(s.title) (\(s.count))") {
                            VStack(alignment: .leading, spacing: 2) {
                                ForEach(Array(s.lines.enumerated()), id: \.offset) { _, l in Text(l).font(.caption).lineLimit(1).truncationMode(.middle) }
                                if s.count > s.lines.count { Text("…and \(s.count - s.lines.count) more").font(.caption).foregroundStyle(.secondary) }
                            }.frame(maxWidth: .infinity, alignment: .leading).padding(.top, 4)
                        }
                    }
                }
            }
            Toggle("Don't show this preview again (change in Settings)", isOn: $skipAgain).toggleStyle(.checkbox)
            HStack {
                Spacer()
                Button("Cancel", role: .cancel) { library.answerPreview(false, skipAgain: false) }.keyboardShortcut(.cancelAction)
                Button("Sync") { library.answerPreview(true, skipAgain: skipAgain) }.keyboardShortcut(.defaultAction)
            }
        }
        .padding(20).frame(width: 640, height: 520)
    }
}

// MARK: preset settings

struct PresetSettingsSheet: View {
    @Environment(LibraryModel.self) private var library
    @Environment(\.dismiss) private var dismiss
    let info: DeviceInfo
    let saved: () -> Void
    @State private var name = ""
    @State private var folder: String?
    @State private var subfolder = ""
    @State private var bits = 24
    @State private var rate = 96000
    @State private var pass: Set<String> = []
    @State private var resize = false
    @State private var px = 500
    @State private var pattern = ""
    @State private var playlists = true
    @State private var playerFiles = true
    @State private var confirmDelete = false

    var body: some View {
        VStack(alignment: .leading, spacing: 0) {
            Text("Preset settings").font(.title3.bold()).padding([.horizontal, .top], 20).padding(.bottom, 8)
            ScrollView {
                VStack(alignment: .leading, spacing: 14) {
                    field("Name") { TextField("e.g. JM21 SD card", text: $name).textFieldStyle(.roundedBorder) }
                    field("Destination") {
                        HStack {
                            Text(folder ?? (info.chosen ? info.destination : "Not chosen yet")).lineLimit(2)
                            Spacer()
                            Button("Choose…") { choose() }
                        }
                        Text(info.isVolume && folder == nil ? "This is a removable card. The preset recognises it by its identifier, so it keeps working if the Mac mounts it under a different name." : "Pick the SD card (through a card reader) or any folder.")
                            .font(.caption).foregroundStyle(.secondary)
                    }
                    field("Folder on the device") { TextField("Music", text: $subfolder).textFieldStyle(.roundedBorder) }
                    Divider()
                    Text("Conversion (to FLAC, only when the source is higher quality)").font(.subheadline.weight(.semibold))
                    HStack(spacing: 16) {
                        Picker("Max bit depth", selection: $bits) { ForEach(info.allowedBitDepths, id: \.self) { Text("\($0)-bit").tag($0) } }.fixedSize()
                        Picker("Max sample rate", selection: $rate) { ForEach(info.allowedSampleRates, id: \.self) { Text(String(format: "%g kHz", Double($0) / 1000)).tag($0) } }.fixedSize()
                    }
                    Text("Copy these lossless formats untouched when within the limits:").font(.callout)
                    HStack(spacing: 14) {
                        ForEach(["Flac", "Alac", "Wav", "Aiff"], id: \.self) { c in
                            Toggle(c.uppercased(), isOn: Binding(get: { pass.contains(c) }, set: { if $0 { pass.insert(c) } else { pass.remove(c) } })).toggleStyle(.checkbox)
                        }
                    }
                    Text("MP3, AAC, Ogg and Opus are always copied as they are, never re-encoded. Nothing is ever upsampled.").font(.caption).foregroundStyle(.secondary)
                    HStack(spacing: 16) {
                        Picker("Cover art in copies", selection: $resize) { Text("Keep as-is").tag(false); Text("Resize").tag(true) }.fixedSize()
                        Stepper("Max size \(px) px", value: $px, in: 100...3000, step: 50).disabled(!resize)
                    }
                    field("File naming") {
                        TextField("", text: $pattern).textFieldStyle(.roundedBorder).font(.system(.body, design: .monospaced))
                        Text("Tokens: {AlbumArtist} {Artist} {Album} {Year} {Title} {Genre} {Track:00} {Disc} {Disc-} {ext}. Characters memory cards don't allow are replaced.").font(.caption).foregroundStyle(.secondary)
                    }
                    Toggle("Copy selected playlists to the device as .m3u8", isOn: $playlists).toggleStyle(.checkbox)
                    Toggle("Write TorTunes player files", isOn: $playerFiles).toggleStyle(.checkbox)
                        .help("Library, covers, waveforms and favorites for TorTunes on your device, in the hidden .tortunes folder")
                    Button("Delete this preset", role: .destructive) { confirmDelete = true }.buttonStyle(.link)
                }
                .padding(20)
            }
            HStack {
                Spacer()
                Button("Cancel", role: .cancel) { dismiss() }.keyboardShortcut(.cancelAction)
                Button("Save") { Task { await save() } }.keyboardShortcut(.defaultAction).disabled(name.trimmingCharacters(in: .whitespaces).isEmpty)
            }
            .padding(20)
        }
        .frame(width: 600, height: 640)
        .onAppear {
            name = info.name; subfolder = info.subfolder; bits = info.maxBitDepth; rate = info.maxSampleRate
            pass = Set(info.passThrough); resize = info.coverMode == "resize"; px = info.coverMaxPx
            pattern = info.pattern; playlists = info.exportPlaylists; playerFiles = info.writePlayerFiles
        }
        .alert("Delete \"\(info.name)\"?", isPresented: $confirmDelete) {
            Button("Delete", role: .destructive) { Task { await delete() } }
            Button("Cancel", role: .cancel) {}
        } message: { Text("The preset and its sync history are removed from TorTunes. Files already on the device stay where they are.") }
    }

    private func field(_ label: String, @ViewBuilder _ content: () -> some View) -> some View {
        VStack(alignment: .leading, spacing: 4) { Text(label).font(.subheadline.weight(.semibold)); content() }
    }

    private func choose() {
        let panel = NSOpenPanel()
        panel.canChooseDirectories = true; panel.canChooseFiles = false; panel.canCreateDirectories = true
        panel.message = "Choose the card or folder this preset syncs to"
        if panel.runModal() == .OK, let url = panel.url { folder = url.path }
    }

    private func save() async {
        var p: [String: any Sendable] = ["id": info.id, "name": name, "subfolder": subfolder, "maxBitDepth": bits, "maxSampleRate": rate,
                                         "passThrough": Array(pass), "coverMode": resize ? "resize" : "keep", "coverMaxPx": px, "pattern": pattern,
                                         "exportPlaylists": playlists, "writePlayerFiles": playerFiles]
        if let folder { p["folder"] = folder }
        _ = try? await library.host.call("device.update", p, as: Ignored.self)
        await library.loadDevices(); saved(); dismiss()
    }

    private func delete() async {
        _ = try? await library.host.call("devices.delete", ["id": info.id], as: Ignored.self)
        await library.loadDevices(); library.page = "albums"; dismiss()
    }
}
