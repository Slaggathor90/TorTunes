import SwiftUI
import AppKit

struct TagField: Decodable, Sendable { let value: String?; let multiple: Bool }
struct TagInfo: Decodable, Sendable {
    let count: Int
    let fields: [String: TagField]
    let hasCover: Bool
    let albumKey: String?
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
    var folderCover = false
    var currentCover: NSImage?
    private var ids: [Int] = []
    private let host: HostConnection

    init(host: HostConnection) { self.host = host }

    func open(ids: [Int]) async { if await load(ids: ids) { showing = true } }

    /// Reads the songs' tags without opening the sheet (Edit Album Tags keeps one of these per album).
    @discardableResult func load(ids: [Int]) async -> Bool {
        guard !ids.isEmpty, let info = try? await host.call("tags.get", ["ids": ids], as: TagInfo.self) else { return false }
        self.ids = ids
        self.info = info
        loaded = info.fields.mapValues { $0.value ?? "" }
        text = loaded
        coverPath = nil; removeCover = false
        currentCover = nil
        folderCover = (try? await host.call("settings.get", as: SettingsInfo.self))?.folderCover ?? false
        return true
    }

    var songIds: [Int] { ids }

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
        if let coverPath { params["coverPath"] = coverPath; params["folderCover"] = folderCover }
        showing = false
        _ = try? await host.call("tags.apply", params, as: SavedResult.self)
    }

    func undo() async { _ = try? await host.call("tags.undo", as: SavedResult.self) }
}

/// The tag editor, laid out like the Windows one: the art on the left, the fields on the right (title, artist | album artist,
/// album, genre + year, track of, disc of, composer, comment).
struct TagEditorSheet: View {
    @Environment(LibraryModel.self) private var library

    var body: some View {
        @Bindable var model = library.tagEditor
        VStack(alignment: .leading, spacing: 16) {
            TagEditorForm(model: model)
            HStack {
                Text("Changes are written into your music files. Undo is offered right after saving.").font(.caption).foregroundStyle(.secondary)
                Spacer()
                Button("Cancel", role: .cancel) { model.showing = false }.keyboardShortcut(.cancelAction)
                Button("Save") { Task { await model.save() } }.keyboardShortcut(.defaultAction).disabled(!model.hasChanges || model.invalidField != nil)
            }
        }
        .padding(24)
        .frame(width: 780)
    }
}

/// The art on the left and the fields on the right: the tag editor's body, also used per album by Edit Album Tags.
struct TagEditorForm: View {
    @Environment(LibraryModel.self) private var library
    let model: TagEditorModel
    @State private var dropping = false

    var body: some View {
        VStack(alignment: .leading, spacing: 8) {
            HStack(alignment: .top, spacing: 24) {
                art(model).frame(width: 200)
                fields(model)
            }
            if let bad = model.invalidField { Text("\(bad) must be a number.").font(.caption).foregroundStyle(.red) }
        }
        .task(id: model.info?.albumKey) {
            if let key = model.info?.albumKey { model.currentCover = await library.cover(forAlbumKey: key, size: 400) }
        }
    }

    private func art(_ model: TagEditorModel) -> some View {
        VStack(spacing: 8) {
            ZStack {
                RoundedRectangle(cornerRadius: 4).fill(.quaternary)
                if let path = model.coverPath, let image = NSImage(contentsOfFile: path) { Image(nsImage: image).resizable().scaledToFill() }
                else if !model.removeCover, let image = model.currentCover { Image(nsImage: image).resizable().scaledToFill() }
                else {
                    VStack(spacing: 6) {
                        Image(systemName: "photo").font(.largeTitle).foregroundStyle(.tertiary)
                        Text("Drop an image here").font(.caption).foregroundStyle(.tertiary)
                    }
                }
            }
            .frame(width: 200, height: 200).clipShape(RoundedRectangle(cornerRadius: 4))
            .overlay(RoundedRectangle(cornerRadius: 4).stroke(Color.amberFill, lineWidth: dropping ? 2 : 0))
            .dropDestination(for: URL.self, action: { urls, _ in
                guard let url = urls.first, NSImage(contentsOf: url) != nil else { return false }
                model.coverPath = url.path; model.removeCover = false; return true
            }, isTargeted: { dropping = $0 })
            HStack {
                Button("Choose…") { model.chooseCover() }
                Button("Remove") { model.removeCover = true; model.coverPath = nil }.disabled(model.info?.hasCover != true && model.coverPath == nil)
            }
            Text(model.coverPath.map { URL(fileURLWithPath: $0).lastPathComponent } ?? (model.removeCover ? "Art will be removed" : (model.info?.hasCover == true ? "" : "No art")))
                .font(.caption).foregroundStyle(.secondary).lineLimit(2)
            Toggle("Also save cover.jpg in the album folder", isOn: Binding(get: { model.folderCover }, set: { model.folderCover = $0 })).font(.caption).disabled(model.coverPath == nil)
            Spacer(minLength: 0)
        }
    }

    private func fields(_ model: TagEditorModel) -> some View {
        VStack(alignment: .leading, spacing: 10) {
            if let path = model.info?.paths.first, model.info?.count == 1 {
                Text(path).font(.caption).foregroundStyle(.secondary).lineLimit(1).truncationMode(.middle)
            } else if let count = model.info?.count, count > 1 {
                Text("\(count) songs. Fields that differ show “Multiple values” and are left alone unless you type in them.").font(.caption).foregroundStyle(.secondary)
            }
            field(model, "title", "Title")
            HStack(spacing: 12) { field(model, "artist", "Artist"); field(model, "albumArtist", "Album Artist") }
            field(model, "album", "Album")
            HStack(spacing: 12) { field(model, "genre", "Genre"); field(model, "year", "Year").frame(width: 90) }
            HStack(alignment: .bottom, spacing: 8) {
                field(model, "trackNo", "Track"); Text("of").padding(.bottom, 6); field(model, "trackTotal", " ")
                Spacer().frame(width: 24)
                field(model, "discNo", "Disc"); Text("of").padding(.bottom, 6); field(model, "discTotal", " ")
            }
            field(model, "composer", "Composer")
            field(model, "comment", "Comment", lines: 3)
        }
    }

    private func field(_ model: TagEditorModel, _ key: String, _ label: String, lines: Int = 1) -> some View {
        VStack(alignment: .leading, spacing: 3) {
            Text(label).font(.caption).foregroundStyle(.secondary)
            TextField("", text: Binding(get: { model.text[key] ?? "" }, set: { model.text[key] = $0 }),
                      prompt: Text(model.isMultiple(key) ? "Multiple values" : ""), axis: .vertical)
                .lineLimit(lines...lines).textFieldStyle(.roundedBorder)
        }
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
                if notice.canUndo { Button("Undo") { library.undoNotice() } }
                if notice.kind != "busy" { Button { library.notice = nil } label: { Image(systemName: "xmark") }.buttonStyle(.plain) }
            }
            .padding(10)
            .background(.regularMaterial, in: RoundedRectangle(cornerRadius: 10))
            .padding(.bottom, 80) // above the player bar
            .transition(.opacity)
        }
    }
}
