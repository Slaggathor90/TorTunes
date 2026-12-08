import AppKit
import SwiftUI

extension LibraryModel {
    /// For `mac/snapshot.sh`: draws the app's own window into PNG files (no screen-recording permission needed, the app only
    /// reads its own views), so the look can be checked without a display session. Pages first, then with a song playing.
    /// The sidebar is drawn by the window server inside the real window, so it is drawn on its own here.
    /// A sheet is a window of its own, so it is drawn on its own too.
    func sheetShot<V: View>(_ name: String, _ view: V, width: CGFloat, height: CGFloat, wait: Int = 900) async {
        let host = NSHostingView(rootView: view.tint(Color.amberFill).environment(self).frame(width: width, height: height).background(Color(nsColor: .windowBackgroundColor)))
        host.appearance = NSApp.windows.first?.effectiveAppearance
        host.frame = NSRect(x: 0, y: 0, width: width, height: height)
        let window = NSWindow(contentRect: host.frame, styleMask: [.borderless], backing: .buffered, defer: false)
        window.contentView = host
        host.layoutSubtreeIfNeeded()
        try? await Task.sleep(for: .milliseconds(wait))
        guard let rep = host.bitmapImageRepForCachingDisplay(in: host.bounds) else { return }
        host.cacheDisplay(in: host.bounds, to: rep)
        if let png = rep.representation(using: .png, properties: [:]) { try? png.write(to: URL(fileURLWithPath: "\(snapshotFolder)/\(name).png")); print("snapshot \(name)") }
    }

    func sidebarShot() async {
        let host = NSHostingView(rootView: SidebarList(renaming: .constant(nil), renameText: .constant(""), deleting: .constant(nil)).tint(Color.amberFill).environment(self).frame(width: 240, height: 700).background(Color(nsColor: .windowBackgroundColor)))
        host.appearance = NSApp.windows.first?.effectiveAppearance
        host.frame = NSRect(x: 0, y: 0, width: 240, height: 700)
        let window = NSWindow(contentRect: host.frame, styleMask: [.borderless], backing: .buffered, defer: false)
        window.contentView = host
        host.layoutSubtreeIfNeeded()
        try? await Task.sleep(for: .milliseconds(600))
        guard let rep = host.bitmapImageRepForCachingDisplay(in: host.bounds) else { return }
        host.cacheDisplay(in: host.bounds, to: rep)
        if let png = rep.representation(using: .png, properties: [:]) { try? png.write(to: URL(fileURLWithPath: "\(snapshotFolder)/0-sidebar.png")); print("snapshot sidebar") }
    }

    func snapshots(into folder: String) async {
        snapshotFolder = folder
        try? FileManager.default.createDirectory(atPath: folder, withIntermediateDirectories: true)
        func shot(_ name: String) async {
            try? await Task.sleep(for: .milliseconds(1200)) // data and covers arrive, animations settle
            guard let view = NSApp.windows.first(where: { $0.contentView != nil && $0.isVisible })?.contentView,
                  let rep = view.bitmapImageRepForCachingDisplay(in: view.bounds) else { print("snapshot \(name): no window"); return }
            // The window's own background and sidebar material are drawn by the window server, not by the views: lay the system's
            // window colour underneath so light-on-dark text can be read.
            let scale = rep.pixelsWide > 0 ? CGFloat(rep.pixelsWide) / view.bounds.width : 1
            rep.size = view.bounds.size
            NSGraphicsContext.saveGraphicsState()
            if let ctx = NSGraphicsContext(bitmapImageRep: rep) {
                NSGraphicsContext.current = ctx
                view.effectiveAppearance.performAsCurrentDrawingAppearance { NSColor.windowBackgroundColor.setFill(); view.bounds.fill() }
                _ = scale
                view.displayIgnoringOpacity(view.bounds, in: ctx)
            }
            NSGraphicsContext.restoreGraphicsState()
            if let png = rep.representation(using: .png, properties: [:]) { try? png.write(to: URL(fileURLWithPath: "\(folder)/\(name).png")); print("snapshot \(name) \(Int(view.bounds.width))x\(Int(view.bounds.height))") }
        }
        NSApp.windows.first?.setContentSize(NSSize(width: 1400, height: 900))
        await shot("1-albums")
        openAlbumKey = albums.first?.key; await shot("1b-albums-card-open")
        playAlbum(key: albums.first?.key ?? "", index: 1); try? await Task.sleep(for: .milliseconds(600)); await shot("1c-album-card-playing")
        showNowPlaying = true; try? await Task.sleep(for: .milliseconds(1200)); await shot("1c2-now-playing"); showNowPlaying = false
        openAlbumKey = nil
        await sidebarShot()
        setAlbumsView("list"); await shot("1d-albums-list")
        setAlbumsView("gallery"); openAlbumKey = albums.last?.key; await shot("1e-albums-gallery")
        setAlbumsView("grid"); openAlbumKey = nil; tileSize = 260; await shot("1f-albums-big-tiles")
        tileSize = 180; flipSort("albums"); await shot("1g-albums-z-a"); flipSort("albums")
        setAlbumFavorite(albums[0].key, true); openAlbumKey = albums[0].key; await shot("1h-album-heart"); setAlbumFavorite(albums[0].key, false); openAlbumKey = nil
        page = "songs"; await shot("2-songs")
        page = "artists"; await shot("3-artists")
        page = "genres"; await shot("4-genres")
        setVolume(0)
        playSongs(from: 0)
        try? await Task.sleep(for: .milliseconds(500))
        page = "songs"; await shot("5-songs-playing")
        page = "albums"; await shot("6-albums-playing")
        page = "recent"; await shot("7-recent")
        if let first = playlists.first { page = first.tag; try? await Task.sleep(for: .milliseconds(600)); await shot("7b-playlist") }
        page = "settings"; try? await Task.sleep(for: .milliseconds(800)); await shot("11-settings")
        if let a = albums.first { setAlbumFavorite(a.key, true); setArtistFavorite(a.artist, true) }
        if let id = songs[0]?.id { setFavorite([id], true) }
        page = "favorites"
        for v in ["songs", "albums", "artists"] { setFavoritesView(v); await shot("8-favorites-\(v)") }
        page = "artists"; selectedGroup = albums.first?.artist; await shot("3b-artist-header"); selectedGroup = nil
        importer.begin(); await sheetShot("9-import-sheet", ImportSheet(), width: 620, height: 600); importer.showing = false
        // A throwaway "card": a temp folder, so the device page, its settings and the sync preview can be looked at.
        let card = NSTemporaryDirectory() + "tortunes-snapshot-card"
        try? FileManager.default.createDirectory(atPath: card, withIntermediateDirectories: true)
        if let made = try? await host.call("devices.create", ["name": "Test card", "folder": card, "all": true], as: CreatedDevice.self) {
            await loadDevices(); page = "device:" + made.id; try? await Task.sleep(for: .milliseconds(1500)); await shot("12-device")
            if let info = try? await host.call("device.get", ["id": made.id], as: DeviceInfo.self) { await sheetShot("12b-device-settings", PresetSettingsSheet(info: info) {}, width: 600, height: 640) }
            let preview = SyncPreview(presetId: "x", title: "Sync \"Test card\"?", summary: "Net storage change: +76,6 KB. Free afterwards: about 13,6 GB.",
                                      sections: [.init(title: "Add", count: 2, lines: ["Music/Aurora/Snow/01 - Song 1.flac", "Music/Aurora/Snow/02 - Song 2.flac"])])
            await sheetShot("12c-sync-preview", SyncPreviewSheet(preview: preview), width: 640, height: 520)
            _ = try? await host.call("devices.delete", ["id": made.id], as: Ignored.self); await loadDevices()
        }
        if let id = songs[0]?.id { await sheetShot("10b-cover-search", CoverSearchSheet(request: CoverSearchRequest(ids: [id])), width: 720, height: 520) }
        let snow = (0..<4).compactMap { songs[$0]?.id }
        if !snow.isEmpty { await sheetShot("10c-lookup", LookupSheet(request: LookupRequest(ids: snow)), width: 1100, height: 800, wait: 9000) }
        if !snow.isEmpty { await albumTags.open(ids: snow); await sheetShot("10d-album-tags", AlbumTagsSheet(), width: 1000, height: 640); albumTags.showing = false }
        if let id = songs[0]?.id { await tagEditor.open(ids: [id]); await sheetShot("10-tag-editor", TagEditorSheet(), width: 780, height: 520); tagEditor.showing = false }
    }
}
