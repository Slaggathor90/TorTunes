using System.Text.Json;
using TorTunes.Core.Library;
using TorTunes.Core.Models;
using TorTunes.Shared;

namespace TorTunes.MacHost;

/// <summary>What the app can ask about the library. Big lists are always paged (offset, limit), never all 20,000 songs at once.</summary>
public static class LibraryMethods
{
    public sealed record AlbumDto(string Key, string Title, string Artist, int Year, int Songs, long DurationMs, bool HasCover);
    public sealed record SongDto(long Id, string Title, string Artist, string Album, string Genre, int Year, long DurationMs, int TrackNo, string Format, bool Favorite, bool Featured);
    /// <summary>Whether a song is hearted; set once the favorites service exists.</summary>
    public static Func<Track, bool> IsFavorite { get; set; } = _ => false;
    public static SongDto Dto(Track t) => new(t.Id, t.DisplayTitle, t.Artist, t.Album, t.Genre, t.Year, t.DurationMs, t.TrackNo, Track.QualitySummary([t]), IsFavorite(t), TorTunes.Core.Tags.Featuring.HasFeatured(t.Artist));
    public sealed record AlbumSongDto(long Id, string Title, int TrackNo, int DiscNo, long DurationMs, bool Favorite, bool Featured);
    public sealed record TintDto(int[] Dark, int[] DarkLine, int[] Light, int[] LightLine);
    public sealed record AlbumDetailDto(string Key, string Title, string Artist, string Meta, IReadOnlyList<AlbumSongDto> Songs, TintDto? Tint, bool Favorite);
    public static Func<Artist, bool> IsArtistFavorite { get; set; } = _ => false;
    public static Func<Album, bool> IsAlbumFavorite { get; set; } = _ => false;
    public sealed record GroupDto(string Name, int Albums, int Songs, bool Favorite = false, IReadOnlyList<long>? Ids = null);
    public sealed record SidebarItemDto(string Tag, string Title, bool On);
    public sealed record Page<T>(int Total, int Offset, IReadOnlyList<T> Items);

    public static (AlbumIndex Albums, SongIndex Songs) Register(Bridge bridge, LibraryService library)
    {
        var albums = new AlbumIndex(library);
        var songs = new SongIndex(library);
        var covers = new CoverCache(CoverCache.DefaultFolder);

        library.Changed += (_, _) => bridge.Emit("library.changed", Status(library));
        library.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(LibraryService.Status) or nameof(LibraryService.IsScanning)) bridge.Emit("library.status", Status(library));
        };

        bridge.Add("ping", _ => Task.FromResult<object?>("pong"));
        bridge.Add("library.status", _ => Task.FromResult<object?>(Status(library)));

        bridge.Add("library.albums", args =>
        {
            var all = albums.Matching(Str(args, "query", ""));
            var group = Str(args, "name", "");
            if (group.Length > 0) // inside one artist or genre of the Artists / Genres pages
            {
                if (Str(args, "kind", "") == "genre")
                {
                    var keys = Grouping.Genres(library.AllTracks).FirstOrDefault(g => g.Name == group)?.Albums.Select(a => a.Key).ToHashSet() ?? [];
                    all = all.Where(a => keys.Contains(a.Key)).ToList();
                }
                else all = all.Where(a => string.Equals(a.Artist, group, StringComparison.CurrentCultureIgnoreCase)).ToList();
            }
            if (Bool(args, "descending")) all = all.AsEnumerable().Reverse().ToList(); // Z–A (the list is A–Z)
            var offset = Math.Clamp(Int(args, "offset", 0), 0, all.Count);
            var limit = Math.Clamp(Int(args, "limit", 100), 1, 500);
            var page = all.Skip(offset).Take(limit)
                .Select(a => new AlbumDto(a.Key, a.Title, a.Artist, a.Year, a.Tracks.Count, a.DurationMs, a.Tracks.Any(t => t.HasCover)))
                .ToList();
            return Task.FromResult<object?>(new Page<AlbumDto>(all.Count, offset, page));
        });

        // The names on the Artists and Genres pages (kind: "artist" or "genre"), for the current search.
        bridge.Add("library.groups", args =>
        {
            var query = Str(args, "query", "");
            var desc = Bool(args, "descending");
            var rows = Str(args, "kind", "") == "genre"
                ? PageRules.GenresFor(library.AllTracks, query, desc).Select(g => new GroupDto(g.Name, g.Albums.Count, g.TrackCount)).ToList()
                : Grouping.Artists(albums.Matching(query)).Select(a => new GroupDto(a.Name, a.Albums.Count, a.TrackCount, IsArtistFavorite(a))).ToList();
            if (desc && Str(args, "kind", "") != "genre") rows.Reverse();
            return Task.FromResult<object?>(rows);
        });

        // Songs a page at a time. sort: Title, Time, Album, Genre, Year, Format (anything else: by artist), as PageRules.SortSongs.
        bridge.Add("library.songs", args =>
        {
            var all = songs.Get(Str(args, "query", ""), Str(args, "sort", ""), Bool(args, "descending"));
            var offset = Math.Clamp(Int(args, "offset", 0), 0, all.Count);
            var limit = Math.Clamp(Int(args, "limit", 100), 1, 500);
            var page = all.Skip(offset).Take(limit)
                .Select(Dto)
                .ToList();
            return Task.FromResult<object?>(new Page<SongDto>(all.Count, offset, page));
        });

        // The Library pages in the order and visibility the person chose (shared with Windows: SidebarLayout).
        bridge.Add("sidebar.get", _ => Task.FromResult<object?>(
            SidebarLayout.Parse(new AppSettings(library.Db).SidebarLibrary).Select(p => new SidebarItemDto(p.Entry.Tag, p.Entry.Title, p.On)).ToList()));

        // The path of a small JPEG on disk (the app and helper share the machine); null if the album has no art.
        bridge.Add("library.cover", args => Task.Run<object?>(() =>
        {
            var key = Str(args, "albumKey");
            var album = albums.Get().FirstOrDefault(a => a.Key == key) ?? throw new ArgumentException("No such album.");
            return covers.GetThumbnailPath(album.CoverTrack, Math.Clamp(Int(args, "size", 300), 32, 1000));
        }));

        // What the open album card shows: header text, the songs in order, and the cover's tint colours (DESIGN.md section 2).
        bridge.Add("library.album", args => Task.Run<object?>(() =>
        {
            var key = Str(args, "albumKey");
            var a = albums.Get().FirstOrDefault(x => x.Key == key) ?? throw new ArgumentException("No such album.");
            var minutes = (int)TimeSpan.FromMilliseconds(a.DurationMs).TotalMinutes;
            var meta = string.Join(" · ", new[]
            {
                a.Genre.Length > 0 ? a.Genre : null,
                a.Year > 0 ? a.Year.ToString() : null,
                $"{a.Tracks.Count} {(a.Tracks.Count == 1 ? "song" : "songs")}, {Format.Time(a.DurationMs)}",
                Track.QualitySummary(a.Tracks),
            }.Where(p => !string.IsNullOrEmpty(p)));
            var path = covers.GetThumbnailPath(a.CoverTrack, 300);
            var tint = path == null ? null : CoverTint.FromImageFile(path);
            static int[] Rgbs(Rgb c) => [c.R, c.G, c.B];
            return new AlbumDetailDto(a.Key, a.Title, a.Artist, meta,
                a.Tracks.Select(t => new AlbumSongDto(t.Id, t.DisplayTitle, t.TrackNo, t.DiscNo, t.DurationMs, IsFavorite(t), TorTunes.Core.Tags.Featuring.HasFeatured(t.Artist))).ToList(),
                tint is { } c ? new TintDto(Rgbs(c.Dark()), Rgbs(c.DarkLine()), Rgbs(c.Light()), Rgbs(c.LightLine())) : null,
                IsAlbumFavorite(a));
        }));

        bridge.Add("library.roots", _ => Task.FromResult<object?>(
            library.Roots.GetAll().Select(r => new { r.Id, r.Path }).ToList()));
        bridge.Add("library.addRoot", args =>
        {
            var root = library.AddRoot(Str(args, "path"));
            return Task.FromResult<object?>(new { root.Id, root.Path });
        });

        return (albums, songs);
    }

    private static object Status(LibraryService library) => new { songs = library.AllTracks.Count, status = library.Status, scanning = library.IsScanning };

    internal static int Int(JsonElement args, string name, int fallback) =>
        args.TryGetProperty(name, out var v) && v.TryGetInt32(out var n) ? n : fallback;

    internal static bool Bool(JsonElement args, string name) =>
        args.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.True;

    internal static string Str(JsonElement args, string name, string fallback) =>
        args.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? fallback : fallback;

    internal static string Str(JsonElement args, string name) =>
        args.TryGetProperty(name, out var v) && v.GetString() is { Length: > 0 } s ? s : throw new ArgumentException($"Missing {name}.");

    /// <summary>Albums of the current song list, grouped once per change and not once per page.</summary>
    public sealed class AlbumIndex(LibraryService library)
    {
        private readonly object _lock = new();
        private IReadOnlyList<Track>? _source;
        private List<Album> _albums = [];

        private string? _query;
        private List<Album> _matching = [];

        public List<Album> Get()
        {
            var tracks = library.AllTracks; // replaced as a whole on every change, never edited
            lock (_lock)
            {
                if (!ReferenceEquals(tracks, _source)) { _albums = Grouping.Albums(tracks); _source = tracks; _query = null; }
                return _albums;
            }
        }

        /// <summary>The albums matching a search (all of them when it is empty), remembered while the same search is paged through.</summary>
        public List<Album> Matching(string query)
        {
            var all = Get();
            lock (_lock)
            {
                if (_query != query || !ReferenceEquals(_matchSource, _source)) { _matching = PageRules.MatchingAlbums(all, query); _query = query; _matchSource = _source; }
                return _matching;
            }
        }

        private IReadOnlyList<Track>? _matchSource;
    }

    /// <summary>One sorted, filtered list of songs, kept while the app pages through it. A new search, sort or library change builds the next one.</summary>
    public sealed class SongIndex(LibraryService library)
    {
        private readonly object _lock = new();
        private (IReadOnlyList<Track> Source, string Query, string Sort, bool Desc)? _key;
        private List<Track> _list = [];

        public List<Track> Get(string query, string sort, bool descending)
        {
            var tracks = library.AllTracks;
            lock (_lock)
            {
                if (_key is not { } k || !ReferenceEquals(k.Source, tracks) || k.Query != query || k.Sort != sort || k.Desc != descending)
                {
                    _list = PageRules.SortSongs(LibraryFilter.Apply(tracks, query), sort, descending, IsFavorite);
                    _key = (tracks, query, sort, descending);
                }
                return _list;
            }
        }
    }
}
