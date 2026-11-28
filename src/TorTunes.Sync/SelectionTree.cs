using TorTunes.Core;
using TorTunes.Core.Data;
using TorTunes.Core.Library;
using TorTunes.Core.Models;
using TorTunes.Sync.Models;

namespace TorTunes.Sync;

public enum NodeKind { ArtistsGroup, Artist, Album, Track, PlaylistsGroup, Playlist }

public enum CheckState { Unchecked, Partial, Checked }

/// <summary>One row in the selection tree (SPEC §7.2): Artist → Album → Track, plus Playlists.</summary>
public sealed class SelectionNode
{
    public required NodeKind Kind { get; init; }
    public required string Name { get; init; }
    /// <summary>Artist name, album key, track path key or playlist id.</summary>
    public string Key { get; init; } = "";
    public string Detail { get; init; } = "";
    public SelectionNode? Parent { get; private set; }
    public List<SelectionNode> Children { get; } = [];
    public Track? Track { get; init; }
    public long PlaylistId { get; init; }
    public int Depth { get; private set; }
    public bool IsExpanded { get; set; }
    public CheckState State { get; internal set; }
    public long Size { get; internal set; }

    internal SelectionNode Add(SelectionNode child)
    {
        child.Parent = this;
        child.Depth = Depth + 1;
        Children.Add(child);
        return child;
    }

    public bool HasChildren => Children.Count > 0;

    public IEnumerable<SelectionNode> Leaves() =>
        Children.Count == 0 ? [this] : Children.SelectMany(c => c.Leaves());
}

/// <summary>
/// The checkbox tree for a preset's selection. Checking a whole artist means "this artist, including albums added
/// later"; checking the whole Artists group means "everything". Partially checked parents fall back to listing
/// the checked albums or tracks.
/// </summary>
public sealed class SelectionTree
{
    public SelectionNode Artists { get; }
    public SelectionNode Playlists { get; }
    public IReadOnlyList<SelectionNode> Roots => [Artists, Playlists];

    private SelectionTree(SelectionNode artists, SelectionNode playlists)
    {
        Artists = artists;
        Playlists = playlists;
    }

    public static SelectionTree Build(IReadOnlyList<Track> library, IReadOnlyList<Playlist> playlists, Selection selection)
    {
        var artistsNode = new SelectionNode { Kind = NodeKind.ArtistsGroup, Name = "Library", IsExpanded = true };
        var playlistsNode = new SelectionNode { Kind = NodeKind.PlaylistsGroup, Name = "Playlists", IsExpanded = true };

        // What's checked under Artists comes from the selection without its playlists.
        var noPlaylists = new Selection
        {
            All = selection.All, Artists = selection.Artists, Albums = selection.Albums, Tracks = selection.Tracks,
            ExcludedAlbums = selection.ExcludedAlbums, ExcludedTracks = selection.ExcludedTracks,
        };
        var included = SelectionResolver.Resolve(noPlaylists, library, _ => []).Select(t => t.Id).ToHashSet();

        foreach (var artist in Grouping.Artists(Grouping.Albums(library)))
        {
            var an = artistsNode.Add(new SelectionNode { Kind = NodeKind.Artist, Name = artist.Name, Key = artist.Name, Detail = artist.Summary });
            foreach (var album in artist.Albums)
            {
                var detail = album.Year > 0 ? $"{album.Year} · {album.Tracks.Count} songs" : $"{album.Tracks.Count} songs";
                var aln = an.Add(new SelectionNode { Kind = NodeKind.Album, Name = album.Title, Key = album.Key, Detail = detail });
                foreach (var t in album.Tracks)
                {
                    var tn = aln.Add(new SelectionNode
                    {
                        Kind = NodeKind.Track, Name = t.DisplayTitle, Key = PathUtil.Key(t.Path), Track = t,
                        Detail = t.FormatLabel, Size = t.Size,
                    });
                    tn.State = included.Contains(t.Id) ? CheckState.Checked : CheckState.Unchecked;
                }
            }
        }
        foreach (var p in playlists)
        {
            var pn = playlistsNode.Add(new SelectionNode
            {
                Kind = NodeKind.Playlist, Name = p.Name, Key = p.Id.ToString(), PlaylistId = p.Id,
                Detail = $"{p.Count} songs",
            });
            pn.State = selection.Playlists.Contains(p.Id) ? CheckState.Checked : CheckState.Unchecked;
        }

        var tree = new SelectionTree(artistsNode, playlistsNode);
        tree.Recompute(artistsNode);
        tree.Recompute(playlistsNode);
        return tree;
    }

    /// <summary>Checks or unchecks a node and everything under it, then updates its parents.</summary>
    public void Toggle(SelectionNode node) => Set(node, node.State != CheckState.Checked);

    public void Set(SelectionNode node, bool check)
    {
        foreach (var leaf in node.Leaves()) leaf.State = check ? CheckState.Checked : CheckState.Unchecked;
        if (node.HasChildren) Recompute(node);
        for (var p = node.Parent; p != null; p = p.Parent) RecomputeOne(p);
    }

    private void Recompute(SelectionNode n)
    {
        foreach (var c in n.Children) if (c.HasChildren) Recompute(c);
        RecomputeOne(n);
    }

    private static void RecomputeOne(SelectionNode n)
    {
        if (n.Children.Count == 0) return;
        bool all = n.Children.All(c => c.State == CheckState.Checked);
        bool none = n.Children.All(c => c.State == CheckState.Unchecked);
        n.State = all ? CheckState.Checked : none ? CheckState.Unchecked : CheckState.Partial;
        n.Size = n.Children.Sum(c => c.State == CheckState.Unchecked ? 0 : c.Size);
    }

    /// <summary>The selection the checkboxes describe.</summary>
    public Selection ToSelection()
    {
        var s = new Selection();
        if (Artists.State == CheckState.Checked && Artists.Children.Count > 0)
        {
            s.All = true;
        }
        else
        {
            foreach (var artist in Artists.Children)
            {
                if (artist.State == CheckState.Checked) { s.Artists.Add(artist.Key); continue; }
                if (artist.State == CheckState.Unchecked) continue;
                foreach (var album in artist.Children)
                {
                    if (album.State == CheckState.Checked) { s.Albums.Add(album.Key); continue; }
                    if (album.State == CheckState.Unchecked) continue;
                    s.Tracks.AddRange(album.Children.Where(t => t.State == CheckState.Checked).Select(t => t.Key));
                }
            }
        }
        s.Playlists.AddRange(Playlists.Children.Where(p => p.State == CheckState.Checked).Select(p => p.PlaylistId));
        return s;
    }

    /// <summary>The rows to show: every node whose ancestors are all expanded, in order.</summary>
    public List<SelectionNode> Visible(string? filter = null)
    {
        var list = new List<SelectionNode>();
        var f = string.IsNullOrWhiteSpace(filter) ? null : filter.Trim();
        foreach (var r in Roots) Walk(r, list, f);
        return list;
    }

    private static void Walk(SelectionNode n, List<SelectionNode> into, string? filter)
    {
        if (filter != null && n.Kind is NodeKind.Artist or NodeKind.Album or NodeKind.Track or NodeKind.Playlist && !Matches(n, filter)) return;
        into.Add(n);
        if (n.IsExpanded || (filter != null && n.Kind is NodeKind.ArtistsGroup or NodeKind.PlaylistsGroup))
            foreach (var c in n.Children) Walk(c, into, filter);
    }

    private static bool Matches(SelectionNode n, string f) =>
        n.Name.Contains(f, StringComparison.CurrentCultureIgnoreCase) || n.Children.Any(c => Matches(c, f));
}
