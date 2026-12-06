using TorTunes.Core.Data;
using TorTunes.Core.Models;

namespace TorTunes.Core.Home;

/// <summary>What one pass of syncing with the library disk did.</summary>
public sealed record HomeReport(bool Ran, string Message, int Took, int Wrote, int Blocked)
{
    public bool ChangedLocal => Took > 0;
    public static HomeReport Skipped(string why) => new(false, why, 0, 0, 0);
}

/// <summary>
/// Keeps ids, playlists, favorites, kept-out songs and play history in step with the ".tortunes" folder of the home
/// library folder (see docs/LIBRARY-DISK-FORMAT.md). Off until the user turns it on (setting "home_sync").
/// Order matters: <see cref="Prepare"/> before scanning (so new songs get the disk's ids), <see cref="SyncAll"/> after.
/// </summary>
public sealed class HomeCoordinator(LibraryDb db)
{
    public const string EnabledKey = "home_sync";
    private readonly RootRepository _roots = new(db);
    private readonly FavoritesRepository _favorites = new(db);
    private readonly Lock _lock = new();

    /// <summary>More kinds of data from projects that sit on top of Core (sync presets).</summary>
    public Func<IReadOnlyList<IHomeDomain>>? ExtraDomains { get; set; }

    public bool Enabled
    {
        get => db.GetSetting(EnabledKey) == "on";
        set => db.SetSetting(EnabledKey, value ? "on" : "off");
    }

    /// <summary>
    /// Turns the library-disk files on. First saves a copy of the database next to it (library.db.before-disk-sync.bak,
    /// never overwritten) so the switch can always be undone. Returns the copy's path.
    /// </summary>
    public string Enable()
    {
        var backup = db.FilePath + ".before-disk-sync.bak";
        if (!File.Exists(backup))
        {
            using var c = db.Open();
            Dapper.SqlMapper.Execute(c, "VACUUM INTO @path", new { path = backup });
        }
        Enabled = true;
        return backup;
    }

    /// <summary>The library folder whose .tortunes holds the files: the first one by its place on its disk (the same on every computer).</summary>
    public LibraryRoot? HomeRoot() => _roots.GetAll()
        .OrderBy(r => r.VolumePath.Length == 0).ThenBy(r => r.VolumePath, StringComparer.OrdinalIgnoreCase).ThenBy(r => r.Path, StringComparer.OrdinalIgnoreCase)
        .FirstOrDefault(r => Directory.Exists(r.Path));

    /// <summary>Before a scan: read the disk's ids so new songs take them instead of making up their own.</summary>
    public void Prepare()
    {
        if (!Enabled) return;
        lock (_lock)
            if (HomeRoot() is { } home) IdMapDomain.LoadHints(db, [home]);
    }

    public HomeReport SyncAll()
    {
        if (!Enabled) return HomeReport.Skipped("Off");
        lock (_lock)
        {
            var roots = _roots.GetAll();
            if (HomeRoot() is not { } home) return HomeReport.Skipped("The library disk isn't connected.");
            var folder = HomeFile.FolderOf(home.Path);
            var writer = Machine();
            IHomeDomain[] domains =
            [
                new IdMapDomain(db, roots), new PlaylistsDomain(db), new FavoritesDomain(_favorites),
                new RemovedDomain(db, roots), new PlaysDomain(db),
                .. ExtraDomains?.Invoke() ?? [],
            ];
            int took = 0, wrote = 0, blocked = 0;
            try
            {
                foreach (var d in domains)
                    switch (HomeSync.Sync(folder, writer, d))
                    {
                        case HomeOutcome.Took: took++; break;
                        case HomeOutcome.Wrote: wrote++; break;
                        case HomeOutcome.Both: took++; wrote++; break;
                        case HomeOutcome.Blocked: blocked++; break;
                    }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return new HomeReport(false, "Couldn't reach the library disk: " + ex.Message, took, wrote, blocked);
            }
            var msg = blocked > 0 ? $"{blocked} file(s) on the disk are from a newer TorTunes or damaged and were left alone." : "In step with the library disk.";
            db.SetSetting("home_last_sync", DateTime.UtcNow.ToString("o"));
            return new HomeReport(true, msg, took, wrote, blocked);
        }
    }

    private string Machine()
    {
        var id = db.GetSetting("machine_id");
        if (!string.IsNullOrEmpty(id)) return id;
        id = Environment.MachineName.ToLowerInvariant() + "-" + Guid.NewGuid().ToString("N")[..6];
        db.SetSetting("machine_id", id);
        return id;
    }
}
