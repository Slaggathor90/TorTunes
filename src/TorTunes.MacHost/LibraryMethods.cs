using System.Text.Json;
using TorTunes.Core.Library;
using TorTunes.Core.Models;
using TorTunes.Shared;

namespace TorTunes.MacHost;

/// <summary>What the app can ask about the library. Big lists are always paged (offset, limit), never all 20,000 songs at once.</summary>
public static class LibraryMethods
{
    public sealed record AlbumDto(string Key, string Title, string Artist, int Year, int Songs, long DurationMs, bool HasCover);
    public sealed record Page<T>(int Total, int Offset, IReadOnlyList<T> Items);

    public static void Register(Bridge bridge, LibraryService library)
    {
        var albums = new AlbumIndex(library);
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
            var all = albums.Get();
            var offset = Math.Clamp(Int(args, "offset", 0), 0, all.Count);
            var limit = Math.Clamp(Int(args, "limit", 100), 1, 500);
            var page = all.Skip(offset).Take(limit)
                .Select(a => new AlbumDto(a.Key, a.Title, a.Artist, a.Year, a.Tracks.Count, a.DurationMs, a.Tracks.Any(t => t.HasCover)))
                .ToList();
            return Task.FromResult<object?>(new Page<AlbumDto>(all.Count, offset, page));
        });

        // The path of a small JPEG on disk (the app and helper share the machine); null if the album has no art.
        bridge.Add("library.cover", args => Task.Run<object?>(() =>
        {
            var key = Str(args, "albumKey");
            var album = albums.Get().FirstOrDefault(a => a.Key == key) ?? throw new ArgumentException("No such album.");
            return covers.GetThumbnailPath(album.CoverTrack, Math.Clamp(Int(args, "size", 300), 32, 1000));
        }));

        bridge.Add("library.roots", _ => Task.FromResult<object?>(
            library.Roots.GetAll().Select(r => new { r.Id, r.Path }).ToList()));
        bridge.Add("library.addRoot", args =>
        {
            var root = library.AddRoot(Str(args, "path"));
            return Task.FromResult<object?>(new { root.Id, root.Path });
        });
    }

    private static object Status(LibraryService library) => new { songs = library.AllTracks.Count, status = library.Status, scanning = library.IsScanning };

    private static int Int(JsonElement args, string name, int fallback) =>
        args.TryGetProperty(name, out var v) && v.TryGetInt32(out var n) ? n : fallback;

    private static string Str(JsonElement args, string name) =>
        args.TryGetProperty(name, out var v) && v.GetString() is { Length: > 0 } s ? s : throw new ArgumentException($"Missing {name}.");

    /// <summary>Albums of the current song list, grouped once per change and not once per page.</summary>
    private sealed class AlbumIndex(LibraryService library)
    {
        private readonly object _lock = new();
        private IReadOnlyList<Track>? _source;
        private List<Album> _albums = [];

        public List<Album> Get()
        {
            var tracks = library.AllTracks; // replaced as a whole on every change, never edited
            lock (_lock)
            {
                if (!ReferenceEquals(tracks, _source)) { _albums = Grouping.Albums(tracks); _source = tracks; }
                return _albums;
            }
        }
    }
}
