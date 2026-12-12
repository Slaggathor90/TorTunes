import SwiftUI

/// Import to Library: Source, Tags, Options. Wording follows the Windows dialog.
struct ImportSheet: View {
    @Environment(LibraryModel.self) private var library
    private var model: ImportModel { library.importer }

    var body: some View {
        @Bindable var model = library.importer
        VStack(alignment: .leading, spacing: 12) {
            Text("Import to Library").font(.title2.bold())
            Text(subtitle).foregroundStyle(.secondary)
            Group {
                switch model.step {
                case .source: SourceStep()
                case .tags: TagsStep()
                case .options: OptionsStep()
                }
            }
            .frame(maxWidth: .infinity, maxHeight: .infinity, alignment: .topLeading)
            HStack {
                Button("Cancel", role: .cancel) { model.cancel() }.keyboardShortcut(.cancelAction)
                Spacer()
                if model.step != .source { Button("Back") { model.back() } }
                if model.step == .options {
                    Button("Import") { model.start() }.keyboardShortcut(.defaultAction).disabled(!model.canImport)
                } else {
                    Button("Next") { model.next() }.keyboardShortcut(.defaultAction).disabled(!model.canGoNext)
                }
            }
        }
        .padding(20)
        .frame(width: 640, height: 520)
        .alert("Import", isPresented: Binding(get: { model.problem != nil }, set: { if !$0 { model.problem = nil } })) {
            Button("OK") { model.problem = nil }
        } message: { Text(model.problem ?? "") }
    }

    private var subtitle: String {
        switch model.step {
        case .source: "Step 1 of 3 · Choose the folders or files to bring in. The originals are never changed."
        case .tags: "Step 2 of 3 · Tidy the tags if you like. Changes go into the copies only."
        case .options: "Step 3 of 3 · Choose where the songs go and how they are stored."
        }
    }
}

private struct SourceStep: View {
    @Environment(LibraryModel.self) private var library
    @State private var dropTargeted = false
    private var model: ImportModel { library.importer }

    var body: some View {
        VStack(alignment: .leading, spacing: 12) {
            HStack {
                Button("Choose Folders…", systemImage: "folder") { model.chooseFolders() }
                Button("Choose Files…", systemImage: "music.note") { model.chooseFiles() }
            }
            ZStack {
                RoundedRectangle(cornerRadius: 10).strokeBorder(dropTargeted ? Color.accentColor : .secondary.opacity(0.4), style: StrokeStyle(lineWidth: 1.5, dash: [6]))
                if model.picked.isEmpty {
                    Text("Or drop folders and music files here").foregroundStyle(.secondary)
                } else {
                    List(model.picked, id: \.self) { url in Label(url.path, systemImage: url.hasDirectoryPath ? "folder" : "music.note").lineLimit(1).truncationMode(.middle) }
                        .scrollContentBackground(.hidden)
                }
            }
            .frame(maxHeight: .infinity)
            .dropDestination(for: URL.self) { urls, _ in model.add(urls); return true } isTargeted: { dropTargeted = $0 }
            HStack(spacing: 8) {
                if model.scanning { ProgressView().controlSize(.small) }
                Text(model.scanText).foregroundStyle(.secondary)
            }
        }
    }
}

private struct TagsStep: View {
    @Environment(LibraryModel.self) private var library
    @State private var lookingUp: LookupRequest?

    var body: some View {
        @Bindable var model = library.importer
        VStack(alignment: .leading, spacing: 8) {
            Text("\(model.includedCount) of \(model.scanned?.songs ?? 0) songs will be imported. Leave a field empty to keep what the files say.")
                .foregroundStyle(.secondary)
            List(model.scanned?.albums ?? []) { album in
                AlbumRow(album: album) { lookUp(album) }
            }
        }
        .sheet(item: $lookingUp) { LookupSheet(request: $0) }
    }
}

extension TagsStep {
    /// Looks the album's ticked songs up. The sheet sits on this step (not on the window) because Import is itself a sheet.
    fileprivate func lookUp(_ album: ImportAlbum) {
        let model = library.importer
        let refs = album.songs.map(\.ref).filter { !model.excluded.contains($0) }
        guard !refs.isEmpty else { return }
        var request = LookupRequest(ids: refs)
        request.inImport = true
        request.collect = { token, _, _ in model.useLookup(token: token) }
        lookingUp = request
    }
}

private struct AlbumRow: View {
    @Environment(LibraryModel.self) private var library
    let album: ImportAlbum
    let lookUp: () -> Void
    @State private var open = false

    var body: some View {
        @Bindable var model = library.importer
        let edit = Binding(get: { model.edits[album.key] ?? AlbumEditText() }, set: { model.edits[album.key] = $0 })
        DisclosureGroup(isExpanded: $open) {
            Grid(alignment: .leading, horizontalSpacing: 8, verticalSpacing: 6) {
                GridRow { Text("Artist"); TextField(album.artist, text: edit.artist) }
                GridRow { Text("Album"); TextField(album.title, text: edit.album) }
                GridRow { Text("Year"); TextField(album.year > 0 ? String(album.year) : "", text: edit.year).frame(width: 80) }
                GridRow { Text("Genre"); TextField(album.genre, text: edit.genre) }
            }
            .textFieldStyle(.roundedBorder)
            Button("Look Up Online…", action: lookUp).help("Find this album on MusicBrainz. Its tags go into the copies, never the originals.")
            ForEach(album.songs) { song in
                let shown = model.found[song.ref]
                let trackNo = shown?.trackNo ?? song.trackNo
                Toggle(isOn: Binding(get: { !model.excluded.contains(song.ref) }, set: { _ in model.toggle(song: song) })) {
                    Text("\(trackNo > 0 ? String(format: "%02d ", trackNo) : "")\(shown?.title ?? song.title)").foregroundStyle(.secondary)
                    Text(song.format).font(.caption).foregroundStyle(.tertiary)
                }
            }
        } label: {
            Toggle(isOn: Binding(get: { model.isIncluded(album) }, set: { model.setAlbum(album, included: $0) })) {
                VStack(alignment: .leading) {
                    Text(album.title).font(.headline)
                    Text("\(album.artist) · \(album.songs.count) \(album.songs.count == 1 ? "song" : "songs")").font(.caption).foregroundStyle(.secondary)
                }
            }
        }
    }
}

private struct OptionsStep: View {
    @Environment(LibraryModel.self) private var library

    var body: some View {
        @Bindable var model = library.importer
        Form {
            Picker("Library folder", selection: $model.libraryRoot) {
                ForEach(model.folders, id: \.path) { Text($0.path).tag($0.path) }
            }
            .onChange(of: model.libraryRoot) { model.replan() }
            Button("Add Another Library Folder…") { model.chooseLibraryFolder() }

            Picker("Songs are", selection: $model.convert) {
                Text("Copied as they are").tag(false)
                Text("Lossless converted to FLAC").tag(true)
            }
            .pickerStyle(.radioGroup)
            .onChange(of: model.convert) { model.replan() }
            if model.convert {
                Picker("Quality", selection: $model.quality) {
                    Text("Original (up to 24-bit)").tag("original")
                    Text("At most 24-bit / 96 kHz").tag("max24x96")
                    Text("At most 16-bit / 44.1 kHz").tag("max16x44")
                }
                .onChange(of: model.quality) { model.replan() }
                Text("Lossy files (MP3, AAC…) are always copied as they are, and nothing is ever upsampled.").font(.caption).foregroundStyle(.secondary)
            }
            Toggle("Move the originals to the Trash afterwards", isOn: $model.recycleOriginals)

            if let plan = model.plan {
                Section("What will happen") {
                    Text("\(plan.songs) \(plan.songs == 1 ? "song" : "songs") · about \(ImportModel.bytes(plan.bytes))" + (plan.converted > 0 ? " · \(plan.converted) converted" : ""))
                    if let example = plan.example { Text("e.g. \(example)").foregroundStyle(.secondary) }
                    if plan.alreadyInLibrary > 0 { Text("\(plan.alreadyInLibrary) already in your library, skipped").foregroundStyle(.secondary) }
                    if plan.duplicates > 0 { Text("\(plan.duplicates) duplicates within this import, skipped").foregroundStyle(.secondary) }
                    if let problem = plan.ffmpegProblem { Text(problem).foregroundStyle(.red) }
                    if !plan.hashing.finished {
                        HStack { ProgressView().controlSize(.small); Text("Checking for songs you already have… \(plan.hashing.done) of \(plan.hashing.total)") }
                    }
                }
            }
        }
        .formStyle(.grouped)
    }
}

/// Shown at the bottom of the sidebar while an import runs, and after it with the result.
struct ImportCard: View {
    @Environment(LibraryModel.self) private var library

    var body: some View {
        let model = library.importer
        if model.running {
            VStack(alignment: .leading, spacing: 6) {
                Text("Importing").font(.headline)
                ProgressView(value: Double(model.runDone), total: Double(max(model.runTotal, 1)))
                Text(model.runStatus.isEmpty ? "\(model.runDone) of \(model.runTotal)" : model.runStatus).font(.caption).lineLimit(1).truncationMode(.middle)
                Button("Stop") { model.stop() }.controlSize(.small)
            }
            .padding(10).background(.quaternary, in: RoundedRectangle(cornerRadius: 8)).padding(8)
        } else if let result = model.finished {
            VStack(alignment: .leading, spacing: 6) {
                Text(result.title).font(.headline)
                Text(result.message).font(.caption)
                if !result.failures.isEmpty { Text(result.failures.prefix(3).joined(separator: "\n")).font(.caption2).foregroundStyle(.red) }
                Button("OK") { model.dismissResult() }.controlSize(.small)
            }
            .padding(10).background(.quaternary, in: RoundedRectangle(cornerRadius: 8)).padding(8)
        }
    }
}
