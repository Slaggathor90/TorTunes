# Mac app: what Tor still needs to try by hand

Everything below builds and passed the automatic checks (`mac/check-*.sh`, `dotnet test`), but the window itself can't be seen without a screen. Tick off as you go.

- [ ] Sidebar looks like Music/Xcode (standard, folds with the system button); amber looks bright in light mode.
- [ ] Toolbar: search box, one glass panel with library numbers + Import; panel resizes when the numbers change; the icon sits on the text's line.
- [ ] Song titles in Medium weight look close to Windows.
- [ ] Shuffle button background matches the "…" button (album card and artist header). No marker beside the playing song.
- [x] (tested on screen 2026-12-11) Albums grid and Recently Added: arrows, Home/End, Return plays, the page scrolls along. Gallery: arrows, big cover.
- [ ] Escape closes the open album card in the grid (could not be tested: the screen-control tool keeps Escape for itself).
- [ ] No spinner or "Scanning…" left in the toolbar after startup (checked in the helper, not yet seen in the window).
- [ ] Drag songs out of Most Played / Recently Played / Favorites / Recently Added onto a playlist (single and several selected).
- [ ] Look Up Online / Find Cover Art: Apply closes the window at once, "Saving…" shows, then covers refresh in the album list and card; the "Saved" message fades after 10 s.
- [ ] Edit Album Tags… (artist "…" menu): album list, per-album edits (dot on edited albums), Save writes all in one undo. Not built: Look Up Online inside this editor.
- [ ] Song menu: "In N sync presets" submenu; picking a preset opens its page.
- [ ] Settings: new Data section (Open data folder, Open sync logs).
- [ ] Spinning play button, window tint, drag and drop of covers, full screen big cover, media keys, Playback menu shortcuts (Space must not fire while typing in a text field).
- [ ] Tag editor: saving a new cover refreshes the cover in the album list and card without clicking away.
- [ ] Output device: does sound follow the macOS sound menu? (picker skipped by decision.)
- [ ] `Update TorTunes.command` installs into Applications (not yet run).
- [ ] Edit Album Tags > Look Up Online…: the lookup window opens on top of the editor, Apply returns to the editor (dot on the album, note about N songs), Save writes everything and Undo reverts it all; Cancel in the editor writes nothing.
- [ ] Import > Tags step > open an album > Look Up Online…: the lookup window opens on top of Import (with the import still behind it), Apply returns to the Tags step with new titles/numbers and the album fields filled; the Options step example name and the imported copies use the found tags; the original files are unchanged.
- [ ] Sync preset page (new 2026-12-12, written on Windows, not yet built here): "Next sync: N new · N edits · N removals" line under the title (hover shows details), also when the card/folder is missing ("based on the last sync"); badge says Connected / Not connected / No destination; hovering the greyed-out Sync button says why; labels "Library" / "On the device"; filter New · Edits · Removals · Converted.
- [ ] Preset Settings → "File settings": rules list. Underlined settings open panels of on/off buttons (formats can be switched on and off, lossless and lossy never mixed); input left, output right, arrows in one column; ▲ ▼ ✕ move/remove; "+ Add a rule" adds at the top; the limit is dimmed when "any" and picking one makes it "up to"; cover choice appears only when converting to MP3/AAC. Save and reopen keeps the rules. The sheet is larger and can be resized.
- [ ] Sync with a rule that converts to AAC, MP3 and ALAC (throwaway folder): `.m4a` / `.mp3` / `.m4a` files with tags and cover, MP3 with ID3v2.3; a second sync changes nothing; changing one rule's bit rate redoes only the songs that rule touches.
