import SwiftUI
import AppKit

struct TagField: Decodable, Sendable { let value: String?; let multiple: Bool }
struct TagInfo: Decodable, Sendable {
    let count: Int
    let fields: [String: TagField]
    let hasCover: Bool
    let paths: [String]
}
struct SavedResult: Decodable, Sendable { let saved: Bool?; let canUndo: Bool? }

/// A message from the engine's shared operations (saved, could not save, undo).
struct Notice: Equatable { let kind: String; let message: String; let canUndo: Bool }

/// Edits the tags of the chosen songs. A field that differs shows "Multiple values" and is written only if typed into (SPEC §6).
@MainActor @Observable
final class TagEditorModel {
    static let fieldNames: [(key: String, label: String, number: Bool)] = [
        ("title", "Title", false), ("artist", "Artist", false), ("albumArtist", "Album Artist", false), ("album", "Album", false),
        ("year", "Year", true), ("genre", "Genre", false), ("trackNo", "Track", true), ("trackTotal", "of", true),
        ("discNo", "Disc", true), ("discTotal", "of", true), ("composer", "Composer", false), ("comment", "Comment", false),
    ]

    var showing = false
    private(set) var info: TagInfo?
    var text: [String: String] = [:]
    private var loaded: [String: String] = [:]
    var coverPath: String?
    var removeCover = false
    private var ids: [Int] = []
    private let host: HostConnection

    init(host: HostConnection) { self.host = host }

    func open(ids: [Int]) async {
        guard !ids.isEmpty, let info = try? await host.call("tags.get", ["ids": ids], as: TagInfo.self) else { return }
        self.ids = ids
        self.info = info
        loaded = info.fields.mapValues { $0.value ?? "" }
        text = loaded
        coverPath = nil; removeCover = false
        showing = true
    }

    func isMultiple(_ key: String) -> Bool { info?.fields[key]?.multiple == true && text[key] == "" }

    /// Only what was changed, so "Multiple values" fields that were left alone stay as they are.
    var changes: [String: any Sendable] {
        var c: [String: any Sendable] = [:]
        for (key, value) in text where value != loaded[key] { c[key] = value }
        if removeCover { c["removeCover"] = true }
        return c
    }

    var hasChanges: Bool { !changes.isEmpty || coverPath != nil }

    /// The first number field that holds something that is not a whole number (Windows checks this before saving too).
    var invalidField: String? {
        Self.fieldNames.first { $0.number && !(text[$0.key] ?? "").isEmpty && Int(text[$0.key] ?? "") == nil }?.label
    }

    func chooseCover() {
        let panel = NSOpenPanel()
        panel.allowedContentTypes = [.image]
        panel.allowsMultipleSelection = false
        if panel.runModal() == .OK, let url = panel.url { coverPath = url.path; removeCover = false }
    }

    /// Saves into the files. Progress and the result come back as notices.
    func save() async {
        var params: [String: any Sendable] = ["ids": ids, "changes": changes]
        if let coverPath { params["coverPath"] = coverPath }
        showing = false
        _ = try? await host.call("tags.apply", params, as: SavedResult.self)
    }

    func undo() async { _ = try? await host.call("tags.undo", as: SavedResult.self) }
}

struct TagEditorSheet: View {
    @Environment(LibraryModel.self) private var library

    var body: some View {
        @Bindable var model = library.tagEditor
        VStack(alignment: .leading, spacing: 12) {
            Text(model.info.map { $0.count == 1 ? "Song Info" : "\($0.count) Songs" } ?? "").font(.title2.bold())
            if let path = model.info?.paths.first, model.info?.count == 1 {
                Text(path).font(.caption).foregroundStyle(.secondary).lineLimit(1).truncationMode(.middle)
            }
            Form {
                ForEach(TagEditorModel.fieldNames, id: \.key) { f in
                    TextField(f.label, text: Binding(get: { model.text[f.key] ?? "" }, set: { model.text[f.key] = $0 }),
                              prompt: Text(model.isMultiple(f.key) ? "Multiple values" : ""))
                }
                LabeledContent("Cover") {
                    HStack {
                        Text(model.coverPath.map { URL(fileURLWithPath: $0).lastPathComponent } ?? (model.removeCover ? "Will be removed" : (model.info?.hasCover == true ? "Has art" : "None")))
                            .foregroundStyle(.secondary)
                        Button("Choose…") { model.chooseCover() }
                        Button("Remove") { model.removeCover = true; model.coverPath = nil }.disabled(model.info?.hasCover != true)
                    }
                }
            }
            .formStyle(.grouped)
            if let bad = model.invalidField { Text("\(bad) must be a number.").font(.caption).foregroundStyle(.red) }
            Text("Changes are written into your music files. Undo is offered right after saving.").font(.caption).foregroundStyle(.secondary)
            HStack {
                Button("Cancel", role: .cancel) { model.showing = false }.keyboardShortcut(.cancelAction)
                Spacer()
                Button("Save") { Task { await model.save() } }.keyboardShortcut(.defaultAction).disabled(!model.hasChanges || model.invalidField != nil)
            }
        }
        .padding(20)
        .frame(width: 480, height: 620)
    }
}

/// Shows the latest notice at the bottom of the window; "Saved" ones offer Undo.
struct NoticeBar: View {
    @Environment(LibraryModel.self) private var library

    var body: some View {
        if let notice = library.notice {
            HStack(spacing: 10) {
                if notice.kind == "busy" { ProgressView().controlSize(.small) }
                Image(systemName: notice.kind == "error" ? "exclamationmark.triangle.fill" : "checkmark.circle").foregroundStyle(notice.kind == "error" ? .red : .secondary).opacity(notice.kind == "busy" ? 0 : 1).frame(width: notice.kind == "busy" ? 0 : nil)
                Text(notice.message).lineLimit(2)
                if notice.canUndo { Button("Undo") { Task { await library.tagEditor.undo() } } }
                if notice.kind != "busy" { Button { library.notice = nil } label: { Image(systemName: "xmark") }.buttonStyle(.plain) }
            }
            .padding(10)
            .background(.regularMaterial, in: RoundedRectangle(cornerRadius: 10))
            .padding(.bottom, 80) // above the player bar
            .transition(.opacity)
        }
    }
}
