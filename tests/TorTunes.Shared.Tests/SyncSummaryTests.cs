using TorTunes.Core.Models;
using TorTunes.Sync;
using TorTunes.Sync.Models;

namespace TorTunes.Shared.Tests;

public class SyncSummaryTests
{
    private static PlanItem Item(PlanAction a, bool convert = false) => new()
    {
        Action = a, DestPath = Guid.NewGuid() + ".flac",
        Decision = new FileDecision(convert ? FileAction.Convert : FileAction.Copy, AudioCodec.Flac, 16, 44100, "", ""),
    };

    private static SyncPlan Plan(params PlanItem[] items) => new()
    {
        Preset = new Preset(), TargetDir = "x", Items = [.. items], Manifest = [],
    };

    [Fact]
    public void Song_count_ignores_covers_and_playlists()
    {
        var manifest = new[]
        {
            new ManifestEntry { Kind = EntryKind.Track }, new ManifestEntry { Kind = EntryKind.Track },
            new ManifestEntry { Kind = EntryKind.Cover }, new ManifestEntry { Kind = EntryKind.Playlist },
        };
        Assert.Equal(2, SyncSummary.SongCount(manifest));
        Assert.Equal("2 songs at last sync".Replace("2", 2.ToString("N0")), SyncSummary.OfflineSongsText(manifest));
        Assert.Equal("", SyncSummary.OfflineSongsText([new ManifestEntry { Kind = EntryKind.Cover }]));
    }

    [Fact]
    public void Next_line_counts_new_edits_and_removals_and_skips_zeros()
    {
        var plan = Plan(Item(PlanAction.Add), Item(PlanAction.Add, convert: true), Item(PlanAction.Replace), Item(PlanAction.UpdateTags),
                        Item(PlanAction.Delete), Item(PlanAction.Unchanged));
        Assert.Equal("Next sync: 2 new · 2 edits · 1 removal", SyncSummary.NextLine(plan));
        Assert.Equal("Next sync: 1 new", SyncSummary.NextLine(Plan(Item(PlanAction.Add), Item(PlanAction.Unchanged))));
    }

    [Fact]
    public void Nothing_pending_is_up_to_date()
    {
        Assert.Equal("Up to date", SyncSummary.NextLine(Plan(Item(PlanAction.Unchanged))));
        Assert.Equal("Up to date", SyncSummary.NextLine(Plan()));
    }

    [Fact]
    public void Detail_separates_straight_copies_from_conversions_and_tag_edits()
    {
        var plan = Plan(Item(PlanAction.Add), Item(PlanAction.Add), Item(PlanAction.Add, convert: true), Item(PlanAction.UpdateTags), Item(PlanAction.Delete));
        var lines = SyncSummary.NextDetail(plan).Split('\n');
        Assert.Contains("2 straight copies", lines);
        Assert.Contains("1 converting", lines);
        Assert.Contains("1 tag-only edit", lines);
        Assert.Contains("1 removed", lines);
        Assert.Equal("Nothing to do.", SyncSummary.NextDetail(Plan()));
    }

    [Fact]
    public void Sync_button_explains_itself_when_it_cant_be_used()
    {
        var none = new Preset();
        Assert.Equal("Choose where to sync in Settings.", SyncSummary.SyncDisabledReason(none, connected: false, anotherSyncRunning: false));

        var folder = new Preset { Destination = new Destination { Kind = DestinationKind.Folder, FolderPath = "D:\\Music" } };
        Assert.Equal("The folder D:\\Music isn't available.", SyncSummary.SyncDisabledReason(folder, false, false));

        var card = new Preset { Destination = new Destination { Kind = DestinationKind.Volume, VolumeId = "win-serial:1234", VolumeLabel = "JM21" } };
        Assert.Equal("Insert \"JM21\" to sync.", SyncSummary.SyncDisabledReason(card, false, false));

        Assert.Equal("Another sync is running.", SyncSummary.SyncDisabledReason(card, true, true));
        Assert.Null(SyncSummary.SyncDisabledReason(card, true, false));
    }

    [Fact]
    public void Without_the_card_the_hover_says_the_numbers_come_from_the_last_sync()
    {
        var plan = Plan(Item(PlanAction.Add));
        Assert.DoesNotContain("last sync", SyncSummary.NextDetail(plan));
        Assert.EndsWith("Anything changed on the card since then isn't counted.", SyncSummary.NextDetail(plan, offline: true));
        Assert.Contains("Nothing to do.", SyncSummary.NextDetail(Plan(), offline: true));
    }
}
