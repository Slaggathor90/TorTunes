using TorTunes.Core.Audio;
using TorTunes.Core.Data;
using TorTunes.Core.Library;
using TorTunes.Core.Tags;

namespace TorTunes.Core.Tests;

public class TagEditTests : IDisposable
{
    private readonly TempDir _dir = new();
    private readonly LibraryDb _db;
    private readonly LibraryScanner _scanner;
    private readonly TrackRepository _tracks;
    private readonly TagEditService _edits;
    private readonly string _lib;

    public TagEditTests()
    {
        _db = new LibraryDb(_dir.Sub("db", "library.db"));
        _scanner = new LibraryScanner(_db);
        _tracks = new TrackRepository(_db);
        _edits = new TagEditService(_scanner);
        _lib = _dir.Sub("Music");
        new RootRepository(_db).Add(_lib);
    }

    public void Dispose() => _dir.Dispose();

    private async Task<List<Models.Track>> Library(params (string file, string kind, string title, string artist)[] files)
    {
        foreach (var f in files)
            TestAudio.Make(Path.Combine(_lib, f.file), f.kind, title: f.title, artist: f.artist, album: "Original Album");
        await _scanner.ScanAllAsync();
        return _tracks.GetAll().OrderBy(t => t.Path).ToList();
    }

    public static TheoryData<string, string> Formats => new()
    {
        { "flac", ".flac" }, { "mp3", ".mp3" }, { "m4a", ".m4a" }, { "alac", ".m4a" }, { "ogg", ".ogg" }, { "opus", ".opus" },
        { "wav", ".wav" }, { "aiff", ".aiff" },
    };

    [Theory]
    [MemberData(nameof(Formats))]
    public async Task Every_field_round_trips_and_audio_hash_stays(string kind, string ext)
    {
        var t = (await Library(("a" + ext, kind, "Old", "Old Artist"))).Single();
        var r = await _edits.ApplyAsync([t], new TagChanges
        {
            Title = "New Title", Artist = "New Artist", AlbumArtist = "Album Guy", Album = "New Album", Year = 2024,
            Genre = "Jazz", TrackNo = 3, TrackTotal = 12, DiscNo = 1, DiscTotal = 2, Composer = "Comp", Comment = "Hello",
        });
        Assert.Empty(r.Errors);

        var after = _tracks.GetById(t.Id)!; // DB refreshed immediately, same row
        Assert.Equal("New Title", after.Title);
        Assert.Equal("New Artist", after.Artist);
        Assert.Equal("Album Guy", after.AlbumArtist);
        Assert.Equal("New Album", after.Album);
        Assert.Equal(2024, after.Year);
        Assert.Equal("Jazz", after.Genre);
        Assert.Equal(3, after.TrackNo);
        Assert.Equal(12, after.TrackTotal);
        Assert.Equal(1, after.DiscNo);
        Assert.Equal(2, after.DiscTotal);
        Assert.Equal("Comp", after.Composer);
        Assert.Equal("Hello", after.Comment);
        Assert.Equal(t.AudioHash, after.AudioHash);
        Assert.NotEqual(t.TagHash, after.TagHash);
        Assert.Single(_tracks.GetAll());
    }

    [Fact]
    public async Task Null_fields_are_left_alone_in_multi_edit()
    {
        var tracks = await Library(("1.flac", "flac", "One", "A"), ("2.flac", "flac", "Two", "B"));
        await _edits.ApplyAsync(tracks, new TagChanges { Album = "Shared Album" });
        var after = _tracks.GetAll().OrderBy(t => t.Path).ToList();
        Assert.All(after, t => Assert.Equal("Shared Album", t.Album));
        Assert.Equal(["One", "Two"], after.Select(t => t.Title));
        Assert.Equal(["A", "B"], after.Select(t => t.Artist));
    }

    [Fact]
    public async Task Empty_string_clears_a_field()
    {
        var t = (await Library(("1.flac", "flac", "One", "A"))).Single();
        await _edits.ApplyAsync([t], new TagChanges { Artist = "" });
        Assert.Equal("", _tracks.GetById(t.Id)!.Artist);
    }

    [Fact]
    public async Task Cover_is_resized_embedded_and_folder_cover_written()
    {
        var tracks = await Library(("1.flac", "flac", "One", "A"), ("2.mp3", "mp3", "Two", "A"));
        var big = TestAudio.MakePng(_dir.Path, 2000, "blue");
        await _edits.ApplyAsync(tracks, new TagChanges { Cover = big }, new CoverOptions(Resize: true, MaxPx: 1000, WriteFolderCover: true));

        foreach (var t in _tracks.GetAll())
        {
            Assert.True(t.HasCover);
            var art = TagReader.ReadCover(t.Path)!;
            Assert.Equal("image/jpeg", ImageTools.MimeType(art));
            Assert.Equal((1000, 1000), ImageTools.Size(art));
        }
        Assert.True(File.Exists(Path.Combine(_lib, "cover.jpg")));
        Assert.Single(_tracks.GetAll().Select(t => t.CoverHash).Distinct());
    }

    [Fact]
    public async Task Undo_restores_tags_art_and_folder_cover()
    {
        var tracks = await Library(("1.flac", "flac", "One", "A"), ("2.m4a", "m4a", "Two", "B"));
        var red = TestAudio.MakePng(_dir.Path, 64, "red");
        await _edits.ApplyAsync(tracks, new TagChanges { Cover = red }, new CoverOptions(Resize: false));
        var before = _tracks.GetAll().OrderBy(t => t.Path).ToList();

        var blue = TestAudio.MakePng(_dir.Path, 64, "blue");
        await _edits.ApplyAsync(tracks, new TagChanges { Title = "Changed", Album = "Other", Cover = blue },
            new CoverOptions(Resize: false, WriteFolderCover: true));
        Assert.True(_edits.CanUndo);

        var r = await _edits.UndoAsync();
        Assert.Equal(2, r.Saved);
        Assert.False(_edits.CanUndo);
        var after = _tracks.GetAll().OrderBy(t => t.Path).ToList();
        Assert.Equal(before.Select(t => t.Title), after.Select(t => t.Title));
        Assert.Equal(before.Select(t => t.Album), after.Select(t => t.Album));
        Assert.Equal(before.Select(t => t.CoverHash), after.Select(t => t.CoverHash));
        Assert.Equal(before.Select(t => t.TagHash), after.Select(t => t.TagHash));
        Assert.False(File.Exists(Path.Combine(_lib, "cover.jpg")));
    }

    [Fact]
    public async Task Failed_write_leaves_master_untouched_and_no_temp_files()
    {
        var t = (await Library(("1.flac", "flac", "One", "A"))).Single();
        var bytes = File.ReadAllBytes(t.Path);
        // Windows refuses to replace a read-only file. On a Mac that's allowed, so lock the folder instead (no temp file can be made).
        void Lock(bool on)
        {
            if (OperatingSystem.IsWindows()) File.SetAttributes(t.Path, on ? FileAttributes.ReadOnly : FileAttributes.Normal);
            else File.SetUnixFileMode(_lib, on ? UnixFileMode.UserRead | UnixFileMode.UserExecute : UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
        Lock(true);
        try
        {
            var r = await _edits.ApplyAsync([t], new TagChanges { Title = "X" });
            Assert.Single(r.Errors);
        }
        finally { Lock(false); }
        Assert.Equal(bytes, File.ReadAllBytes(t.Path));
        Assert.Single(Directory.GetFiles(_lib));
    }

    [Theory]
    [MemberData(nameof(Formats))]
    public async Task Per_file_changes_with_label_and_ids_apply_as_one_batch_and_undo(string kind, string ext)
    {
        var ts = await Library(("1" + ext, kind, "a", "x"), ("2" + ext, kind, "b", "x"));
        var cover = TestAudio.MakePng(_dir.Path, 1200, "blue");
        var edits = ts.Select((t, i) => (t, new TagChanges
        {
            Title = $"Song {i + 1}", TrackNo = i + 1, TrackTotal = 2, Publisher = "V2", Album = "Silent Alarm",
            MusicBrainzReleaseId = "6ecc1689-b60a-4eb3-9a21-d9e162b55e25", MusicBrainzTrackId = $"rec-{i + 1}", Cover = cover,
        })).ToList();

        var r = await _edits.ApplyEachAsync(edits, new CoverOptions(MaxPx: 500));
        Assert.Empty(r.Errors);
        Assert.Equal(2, _edits.UndoCount);
        var after = _tracks.GetAll().OrderBy(t => t.Path).ToList();
        Assert.Equal(["Song 1", "Song 2"], after.Select(t => t.Title));
        Assert.Equal([1, 2], after.Select(t => t.TrackNo));
        Assert.All(after, t => Assert.True(t.HasCover));
        Assert.Single(after.Select(t => t.CoverHash).Distinct());
        Assert.Equal((500, 500), ImageTools.Size(TagReader.ReadCover(after[0].Path)!));
        var extras = TagReader.ReadExtras(after[1].Path);
        Assert.Equal("V2", extras.Publisher);
        Assert.Equal("6ecc1689-b60a-4eb3-9a21-d9e162b55e25", extras.MusicBrainzReleaseId);
        Assert.Equal("rec-2", extras.MusicBrainzTrackId);
        Assert.Equal(ts[0].AudioHash, after[0].AudioHash);

        var u = await _edits.UndoAsync();
        Assert.Empty(u.Errors);
        var undone = _tracks.GetAll().OrderBy(t => t.Path).ToList();
        Assert.Equal(ts.Select(t => t.Title), undone.Select(t => t.Title));
        Assert.All(undone, t => Assert.False(t.HasCover));
        Assert.Equal("", TagReader.ReadExtras(undone[0].Path).Publisher);
        Assert.Equal("", TagReader.ReadExtras(undone[0].Path).MusicBrainzReleaseId);
    }
}
