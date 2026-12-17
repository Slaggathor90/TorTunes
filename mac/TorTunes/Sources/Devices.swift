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
    let rules: [RuleDto]
    let ruleChoices: RuleChoices
}

/// One conversion rule, as the helper sends and receives it (ConversionRule in the engine).
struct RuleDto: Codable, Identifiable, Sendable, Equatable {
    var id = UUID()
    var formats: [String], when: String
    var maxBitDepth: Int, maxSampleRate: Int, maxBitrate: Int
    var action: String, format: String
    var outBitDepth: Int, outSampleRate: Int, outBitrate: Int, coverMaxPx: Int
    enum CodingKeys: String, CodingKey { case formats, when, maxBitDepth, maxSampleRate, maxBitrate, action, format, outBitDepth, outSampleRate, outBitrate, coverMaxPx }

    static let losslessNames = ["Flac", "Alac", "Wav", "Aiff"]
    static let lossyNames = ["Mp3", "Aac", "Vorbis", "Opus"]

    /// A new rule at the top of the list: any lossless song becomes AAC 256 kbps.
    static var fresh: RuleDto {
        RuleDto(formats: losslessNames, when: "Any", maxBitDepth: 16, maxSampleRate: 44100, maxBitrate: 256, action: "Convert", format: "Aac",
                outBitDepth: 16, outSampleRate: 44100, outBitrate: 256, coverMaxPx: -1)
    }
    /// The rule is about lossy songs, so its limit is a bit rate.
    var sourceIsLossy: Bool { !formats.isEmpty && formats.allSatisfy { Self.lossyNames.contains($0) } }
    var outIsLossy: Bool { format == "Mp3" || format == "Aac" }
    var dict: [String: any Sendable] {
        ["formats": formats, "when": when, "maxBitDepth": maxBitDepth, "maxSampleRate": maxSampleRate, "maxBitrate": maxBitrate, "action": action, "format": format,
         "outBitDepth": outBitDepth, "outSampleRate": outSampleRate, "outBitrate": outBitrate, "coverMaxPx": coverMaxPx]
    }

    // Words (the same as ConversionRule.FormatsText / QualityText in the engine).
    static func name(_ c: String) -> String { c == "Vorbis" ? "Ogg" : c == "Opus" ? "Opus" : c.uppercased() }
    var formatsText: String {
        let set = Set(formats)
        if set.isEmpty { return "no format" }
        if set == Set(Self.losslessNames) { return "Any lossless" }
        if set == Set(Self.lossyNames) { return "Any lossy" }
        let names = (Self.losslessNames + Self.lossyNames).filter(set.contains).map(Self.name)
        return names.count == 1 ? names[0] : names.dropLast().joined(separator: ", ") + " or " + names[names.count - 1]
    }
}
struct RuleChoice: Decodable, Sendable { let value: String, text: String }
struct RuleCover: Decodable, Sendable { let value: Int, text: String }
struct RuleChoices: Decodable, Sendable {
    let lossless: [RuleChoice], lossy: [RuleChoice], whens: [RuleChoice], outFormats: [RuleChoice]
    let bitDepths: [Int], sampleRates: [Int], bitrates: [Int], covers: [RuleCover]
}
struct TreeRow: Decodable, Identifiable, Sendable {
    let index: Int, kind: String, key: String, name: String, detail: String, depth: Int
    let expanded: Bool, hasChildren: Bool, state: String, size: String
    var id: String { "\(index)|\(kind)|\(key)" }
}
struct TreeReply: Decodable, Sendable { let rows: [TreeRow]; let summary: String }
struct StorageInfo: Decodable, Sendable { let total: Int, free: Int, other: Int, kept: Int, toAdd: Int, toRemove: Int, projectedFree: Int, fits: Bool, edits: Int?, editBytes: Int? }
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
            if let n = info.edits, n > 0, let eb = info.editBytes, eb > 0 { Text("Music \(bytes(info.kept)) · \(n) \(n == 1 ? "edit" : "edits") (\(bytes(eb)))").font(.caption).foregroundStyle(.secondary) }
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
    @State private var rules: [RuleDto] = []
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
                    Text("File settings").font(.subheadline.weight(.semibold))
                    Text("What happens to each song on its way to the player. Read top to bottom: the first rule that fits a song is used. A song no rule fits is copied as it is. Nothing is ever upsampled.")
                        .font(.caption).foregroundStyle(.secondary)
                    RulesSection(rules: $rules, choices: info.ruleChoices)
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
        .frame(minWidth: 760, idealWidth: 860, minHeight: 600, idealHeight: 760)
        .onAppear {
            name = info.name; subfolder = info.subfolder; rules = info.rules
            resize = info.coverMode == "resize"; px = info.coverMaxPx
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
        var p: [String: any Sendable] = ["id": info.id, "name": name, "subfolder": subfolder, "rules": rules.map(\.dict),
                                         "coverMode": resize ? "resize" : "keep", "coverMaxPx": px, "pattern": pattern,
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

// MARK: conversion rules (Windows: RulesEditor)

/// A setting in a rule: plain underlined text that opens a panel of buttons you switch on and off.
struct ParamLink<Content: View>: View {
    let label: String
    @ViewBuilder var content: () -> Content
    @State private var open = false
    var body: some View {
        Button { open = true } label: { Text(label).underline() }
            .buttonStyle(.plain)
            .popover(isPresented: $open, arrowEdge: .bottom) { VStack(alignment: .leading, spacing: 10) { content() }.padding(14) }
    }
}

/// A button that is on or off.
struct ChipToggle: View {
    let label: String
    let on: Bool
    let action: () -> Void
    var body: some View {
        Button(action: action) {
            Text(label).padding(.horizontal, 10).padding(.vertical, 5).frame(minWidth: 54)
                .background(RoundedRectangle(cornerRadius: 6).fill(on ? Color.amberFill : Color.secondary.opacity(0.2)))
                .foregroundStyle(on ? Color.onAmber : Color.primary)
        }.buttonStyle(.plain)
    }
}

/// The preset's conversion rules. Input on the left, output on the right, arrows in one column. Read top to bottom; the first rule that fits a song is used.
struct RulesSection: View {
    @Binding var rules: [RuleDto]
    let choices: RuleChoices

    var body: some View {
        VStack(alignment: .leading, spacing: 8) {
            ForEach($rules) { $r in
                HStack(alignment: .top, spacing: 0) {
                    input($r).frame(maxWidth: .infinity, alignment: .leading)
                    Text("→").foregroundStyle(.secondary).frame(width: 64)
                    output($r).frame(maxWidth: .infinity, alignment: .leading)
                    HStack(spacing: 2) {
                        Button { move(r.id, -1) } label: { Image(systemName: "chevron.up") }.help("Move this rule up")
                        Button { move(r.id, 1) } label: { Image(systemName: "chevron.down") }.help("Move this rule down")
                        Button { rules.removeAll { $0.id == r.id } } label: { Image(systemName: "xmark") }.help("Remove this rule")
                    }.buttonStyle(.borderless)
                }
                .padding(.vertical, 8).padding(.leading, 14).padding(.trailing, 6)
                .background(RoundedRectangle(cornerRadius: 8).fill(Color.secondary.opacity(0.12)))
            }
            Button { rules.insert(.fresh, at: 0) } label: { Text("+ Add a rule").underline() }.buttonStyle(.plain)
                .help("Adds a rule at the top. The first rule that fits a song is the one used.")
        }
    }

    // MARK: input: which songs

    private func input(_ r: Binding<RuleDto>) -> some View {
        HStack(spacing: 10) {
            ParamLink(label: r.wrappedValue.formatsText) {
                group("Lossless", choices.lossless, r)
                group("Lossy", choices.lossy, r)
                Text("Switch formats on and off. This rule applies to the ones that are on.").font(.caption).foregroundStyle(.secondary).frame(maxWidth: 320, alignment: .leading)
            }
            ParamLink(label: text(choices.whens, r.wrappedValue.when)) {
                Text("Songs that are").font(.caption).foregroundStyle(.secondary)
                HStack { ForEach(choices.whens, id: \.value) { c in ChipToggle(label: c.text, on: r.wrappedValue.when == c.value) { r.wrappedValue.when = c.value } } }
            }
            // The limit stays visible with "any" (dimmed, since it isn't used); choosing a value there makes the rule "up to" it.
            Group {
                if r.wrappedValue.sourceIsLossy {
                    ParamLink(label: "\(r.wrappedValue.maxBitrate) kbps") { bitrates("Up to / above this bit rate", limitBinding(r, \.maxBitrate)) }
                } else {
                    ParamLink(label: quality(r.wrappedValue.maxBitDepth, r.wrappedValue.maxSampleRate)) { qualityPanel(limitBinding(r, \.maxBitDepth), limitBinding(r, \.maxSampleRate)) }
                }
            }
            .opacity(r.wrappedValue.when == "Any" ? 0.45 : 1)
            .help(r.wrappedValue.when == "Any" ? "Not used while the rule says \"any\". Pick a value to make it \"up to\" that." : "")
        }
    }

    /// Setting a limit on a rule that says "any" makes it "up to" that limit.
    private func limitBinding(_ r: Binding<RuleDto>, _ key: WritableKeyPath<RuleDto, Int>) -> Binding<Int> {
        Binding(get: { r.wrappedValue[keyPath: key] }, set: { r.wrappedValue[keyPath: key] = $0; if r.wrappedValue.when == "Any" { r.wrappedValue.when = "UpTo" } })
    }

    private func group(_ title: String, _ list: [RuleChoice], _ r: Binding<RuleDto>) -> some View {
        VStack(alignment: .leading, spacing: 4) {
            Text(title).font(.caption).foregroundStyle(.secondary)
            HStack {
                ForEach(list, id: \.value) { c in
                    ChipToggle(label: c.text, on: r.wrappedValue.formats.contains(c.value)) {
                        var set = r.wrappedValue.formats
                        if let i = set.firstIndex(of: c.value) { set.remove(at: i) } else {
                            set.append(c.value)
                            // A rule is about lossless songs or lossy songs, not both: switch the other group off.
                            let other = RuleDto.losslessNames.contains(c.value) ? RuleDto.lossyNames : RuleDto.losslessNames
                            set.removeAll { other.contains($0) }
                        }
                        r.wrappedValue.formats = set
                    }
                }
            }
        }
    }

    // MARK: output: what happens to them

    private func output(_ r: Binding<RuleDto>) -> some View {
        VStack(alignment: .leading, spacing: 4) {
            HStack(spacing: 10) {
                ParamLink(label: r.wrappedValue.action == "Copy" ? "Copy as it is" : "Convert to") {
                    HStack {
                        ChipToggle(label: "Copy as it is", on: r.wrappedValue.action == "Copy") { r.wrappedValue.action = "Copy" }
                        ChipToggle(label: "Convert to", on: r.wrappedValue.action == "Convert") { r.wrappedValue.action = "Convert" }
                    }
                }
                if r.wrappedValue.action == "Convert" {
                    ParamLink(label: text(choices.outFormats, r.wrappedValue.format)) {
                        Text("Convert to").font(.caption).foregroundStyle(.secondary)
                        HStack { ForEach(choices.outFormats, id: \.value) { c in ChipToggle(label: c.text, on: r.wrappedValue.format == c.value) { r.wrappedValue.format = c.value } } }
                        Text("FLAC and ALAC are lossless. MP3 and AAC are smaller, but lossy.").font(.caption).foregroundStyle(.secondary).frame(maxWidth: 320, alignment: .leading)
                    }
                    if r.wrappedValue.outIsLossy {
                        ParamLink(label: "\(r.wrappedValue.outBitrate) kbps") { bitrates("Bit rate", r.outBitrate) }
                    } else {
                        ParamLink(label: quality(r.wrappedValue.outBitDepth, r.wrappedValue.outSampleRate)) { qualityPanel(r.outBitDepth, r.outSampleRate) }
                    }
                }
            }
            if r.wrappedValue.action == "Convert" && r.wrappedValue.outIsLossy {
                HStack(spacing: 8) {
                    Text("Only for \(text(choices.outFormats, r.wrappedValue.format)):").font(.caption).foregroundStyle(.secondary)
                    ParamLink(label: "Cover art: " + (choices.covers.first { $0.value == r.wrappedValue.coverMaxPx }?.text ?? "like the preset")) {
                        Text("Cover art in these copies").font(.caption).foregroundStyle(.secondary)
                        HStack { ForEach(choices.covers, id: \.value) { c in ChipToggle(label: c.text, on: r.wrappedValue.coverMaxPx == c.value) { r.wrappedValue.coverMaxPx = c.value } } }
                    }
                }
            }
        }
    }

    // MARK: panels

    private func bitrates(_ title: String, _ value: Binding<Int>) -> some View {
        VStack(alignment: .leading, spacing: 4) {
            Text(title).font(.caption).foregroundStyle(.secondary)
            HStack { ForEach(choices.bitrates, id: \.self) { k in ChipToggle(label: "\(k) kbps", on: value.wrappedValue == k) { value.wrappedValue = k } } }
        }
    }

    private func qualityPanel(_ bits: Binding<Int>, _ rate: Binding<Int>) -> some View {
        VStack(alignment: .leading, spacing: 8) {
            Text("Bit depth").font(.caption).foregroundStyle(.secondary)
            HStack { ForEach(choices.bitDepths, id: \.self) { b in ChipToggle(label: "\(b)-bit", on: bits.wrappedValue == b) { bits.wrappedValue = b } } }
            Text("Sample rate").font(.caption).foregroundStyle(.secondary)
            HStack { ForEach(choices.sampleRates, id: \.self) { s in ChipToggle(label: String(format: "%g kHz", Double(s) / 1000), on: rate.wrappedValue == s) { rate.wrappedValue = s } } }
        }
    }

    private func text(_ list: [RuleChoice], _ value: String) -> String { list.first { $0.value == value }?.text ?? value }
    private func quality(_ bits: Int, _ rate: Int) -> String { "\(bits)-bit / \(String(format: "%g", Double(rate) / 1000)) kHz" }

    private func move(_ id: UUID, _ by: Int) {
        guard let i = rules.firstIndex(where: { $0.id == id }), rules.indices.contains(i + by) else { return }
        rules.swapAt(i, i + by)
    }
}
