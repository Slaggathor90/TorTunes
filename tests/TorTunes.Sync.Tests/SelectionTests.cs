using TorTunes.Core;
using TorTunes.Core.Data;
using TorTunes.Core.Library;
using TorTunes.Core.Models;
using TorTunes.Sync.Models;

namespace TorTunes.Sync.Tests;

public class SelectionTests
{
    private static long _id;

    private static Track T(string artist, string album, string title, int track = 1) => new()
    {
        Id = ++_id, Artist = artist, Album = album, Title = title, TrackNo = track, Size = 1000,
        Path = $@"C:\m\{artist}\{album}\{track:00} {title}.flac",
    };

    private readonly List<Track> _lib =
    [
        T("Abba", "Gold", "Dancing Queen", 1), T("Abba", "Gold", "SOS", 2), T("Abba", "Arrival", "Money", 1),
        T("Bowie", "Low", "Warszawa", 1), T("Bowie", "Low", "Sound and Vision", 2),
    ];

    private List<Track> Resolve(Selection s, Func<long, IReadOnlyList<Track>>? pl = null) =>
        SelectionResolver.Resolve(s, _lib, pl ?? (_ => []));

    [Fact]
    public void Artist_selection_includes_albums_added_later()
    {
        var s = new Selection { Artists = ["Abba"] };
        Assert.Equal(3, Resolve(s).Count);
        _lib.Add(T("Abba", "Voulez-Vous", "Chiquitita"));
        Assert.Equal(4, Resolve(s).Count);
    }

    [Fact]
    public void Album_and_track_selections_and_exclusions()
    {
        var gold = Grouping.AlbumKey(_lib[0]);
        Assert.Equal(2, Resolve(new Selection { Albums = [gold] }).Count);
        Assert.Single(Resolve(new Selection { Tracks = [PathUtil.Key(_lib[3].Path)] }));
        var s = new Selection { Artists = ["Abba"], ExcludedAlbums = [gold], ExcludedTracks = [] };
        Assert.Equal(["Money"], Resolve(s).Select(t => t.Title));
    }

    [Fact]
    public void Playlist_selection_uses_current_contents()
    {
        var contents = new List<Track> { _lib[4] };
        var s = new Selection { Playlists = [7] };
        Assert.Single(Resolve(s, id => id == 7 ? contents : []));
        contents.Add(_lib[0]);
        Assert.Equal(2, Resolve(s, id => id == 7 ? contents : []).Count);
    }

    [Fact]
    public void Tree_checks_propagate_and_map_back_to_a_selection()
    {
        var tree = SelectionTree.Build(_lib, [], new Selection());
        var abba = tree.Artists.Children.Single(a => a.Name == "Abba");
        tree.Toggle(abba);
        Assert.Equal(CheckState.Checked, abba.State);
        Assert.Equal(CheckState.Partial, tree.Artists.State);
        Assert.Equal(["Abba"], tree.ToSelection().Artists);

        // Unchecking one track makes the artist and album partial; the selection lists what's left.
        var gold = abba.Children.Single(a => a.Name == "Gold");
        tree.Toggle(gold.Children[0]);
        Assert.Equal(CheckState.Partial, abba.State);
        Assert.Equal(CheckState.Partial, gold.State);
        var s = tree.ToSelection();
        Assert.Empty(s.Artists);
        Assert.Equal([Grouping.AlbumKey(_lib[2])], s.Albums);    // Arrival is still whole
        Assert.Equal([PathUtil.Key(_lib[1].Path)], s.Tracks);     // SOS only
        Assert.Equal(["SOS", "Money"], Resolve(s).Select(t => t.Title).OrderByDescending(x => x));
    }

    [Fact]
    public void Checking_everything_means_all_including_future_artists()
    {
        var tree = SelectionTree.Build(_lib, [], new Selection());
        tree.Toggle(tree.Artists);
        var s = tree.ToSelection();
        Assert.True(s.All);
        _lib.Add(T("Cher", "Believe", "Believe"));
        Assert.Equal(6, Resolve(s).Count);
    }

    [Fact]
    public void Tree_reflects_an_existing_selection()
    {
        var s = new Selection { Artists = ["Bowie"], Playlists = [3] };
        var tree = SelectionTree.Build(_lib, [new Playlist { Id = 3, Name = "Faves", Count = 1 }, new Playlist { Id = 4, Name = "Other" }], s);
        Assert.Equal(CheckState.Checked, tree.Artists.Children.Single(a => a.Name == "Bowie").State);
        Assert.Equal(CheckState.Unchecked, tree.Artists.Children.Single(a => a.Name == "Abba").State);
        Assert.Equal(CheckState.Partial, tree.Playlists.State);
        var back = tree.ToSelection();
        Assert.Equal(["Bowie"], back.Artists);
        Assert.Equal([3L], back.Playlists);
    }

    [Fact]
    public void Visible_rows_follow_expansion_and_filter()
    {
        var tree = SelectionTree.Build(_lib, [], new Selection());
        var rows = tree.Visible();
        Assert.Equal(["Library", "Abba", "Bowie", "Playlists"], rows.Select(r => r.Name));
        tree.Artists.Children[0].IsExpanded = true;
        Assert.Equal(6, tree.Visible().Count); // + Arrival, Gold
        var filtered = tree.Visible("warsz");
        Assert.Contains(filtered, r => r.Name == "Bowie");
        Assert.DoesNotContain(filtered, r => r.Name == "Abba");
    }
}
