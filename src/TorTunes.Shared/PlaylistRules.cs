using TorTunes.Core.Models;

namespace TorTunes.Shared;

/// <summary>Playlist rules both interfaces follow.</summary>
public static class PlaylistRules
{
    /// <summary>
    /// Splits songs being added to a playlist into those not in it yet and those already in it.
    /// Each list keeps the order the songs came in.
    /// </summary>
    public static (List<Track> New, List<Track> Duplicates) SplitDuplicates(IEnumerable<long> idsInPlaylist, IEnumerable<Track> adding)
    {
        var inList = idsInPlaylist.ToHashSet();
        var fresh = new List<Track>();
        var dupes = new List<Track>();
        foreach (var t in adding) (inList.Contains(t.Id) ? dupes : fresh).Add(t);
        return (fresh, dupes);
    }

    /// <summary>The wording of the "some songs are already in this playlist" question (at least one duplicate).</summary>
    public static (string Title, string Message) DuplicatePrompt(string playlistName, int total, int duplicates)
    {
        var all = duplicates == total;
        var one = duplicates == 1;
        var title = all
            ? (total == 1 ? "Already in this playlist" : "All of these songs are already in this playlist")
            : $"{duplicates} of {total} songs are already in this playlist";
        var has = one ? "1 of these songs" : all ? "these songs" : $"{duplicates} of these songs";
        var message = $"\"{playlistName}\" already has {has}. Add {(one ? "it" : "them")} again, or skip {(one ? "it" : "them")}?";
        return (title, message);
    }

    /// <summary>The notice after adding.</summary>
    public static string AddedNotice(string playlistName, int count) =>
        count == 0 ? $"No new songs added to \"{playlistName}\"." : $"Added {count} {(count == 1 ? "song" : "songs")} to \"{playlistName}\".";
}
