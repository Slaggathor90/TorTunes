using TorTunes.Shared;
using TorTunes.Sync;
using TorTunes.Sync.Models;
using static TorTunes.MacHost.LibraryMethods;

namespace TorTunes.MacHost;

/// <summary>Sync presets as devices in the sidebar: which exist and which are plugged in. Reading only: nothing here writes to a card.</summary>
public static class DeviceMethods
{
    public sealed record DeviceDto(string Id, string Name, bool Connected, bool Chosen, string Where, bool Syncing);
    public sealed record VolumeDto(string Id, string Label, string Path, bool Removable, long TotalBytes, long FreeBytes, string Format);

    public static void Register(Bridge bridge, SyncService sync)
    {
        DeviceDto Dto(Preset p) => new(p.Id, p.Name, sync.IsConnected(p), p.Destination.IsChosen,
            p.Destination.IsChosen ? p.Destination.DisplayName : Destination.ChooseText, sync.SyncingPresetId == p.Id);

        sync.PresetsChanged += (_, _) => bridge.Emit("devices.changed", new { });
        sync.ConnectionChanged += (_, _) => bridge.Emit("devices.changed", new { });

        // Which songs each preset includes, for the "In N sync presets" item of the song menu.
        bridge.Add("devices.membership", _ => Task.Run<object?>(() => sync.Presets.ToDictionary(p => p.Id, p => sync.Included(p).ToList())));

        bridge.Add("devices.list", _ => Task.FromResult<object?>(sync.Presets.Select(Dto).ToList()));

        // A new device (preset) that syncs to a folder or a plugged-in disk. Nothing is written there until a sync is started.
        bridge.Add("devices.create", args =>
        {
            var preset = new Preset { Name = Str(args, "name", "New preset"), Destination = VolumeInfo.ForFolder(Str(args, "folder"), preferVolume: true) };
            if (Bool(args, "all")) preset.Selection.All = true;
            sync.Save(preset);
            return Task.FromResult<object?>(new { preset.Id });
        });
        bridge.Add("devices.delete", args =>
        {
            if (sync.Store.GetPreset(Str(args, "id")) is { } p) sync.Delete(p);
            return Task.FromResult<object?>(null);
        });

        // What a sync of this preset would do, worked out without touching the destination (the planner only reads it).
        bridge.Add("devices.plan", async args =>
        {
            var preset = sync.Store.GetPreset(Str(args, "id")) ?? throw new ArgumentException("No such device.");
            var plan = await sync.PlanAsync(preset);
            if (plan == null) return new { connected = false };
            return new
            {
                connected = true, changes = plan.HasChanges, fits = plan.Fits,
                add = plan.Count(PlanAction.Add), replace = plan.Count(PlanAction.Replace), updateTags = plan.Count(PlanAction.UpdateTags),
                move = plan.Count(PlanAction.Move), repair = plan.Count(PlanAction.Repair), delete = plan.Count(PlanAction.Delete),
                unchanged = plan.Count(PlanAction.Unchanged),
                totalBytes = plan.TotalBytes, freeBytes = plan.FreeBytes, otherBytes = plan.OtherBytes, keptBytes = plan.KeptBytes,
                toAddBytes = plan.ToAddBytes, toRemoveBytes = plan.ToRemoveBytes, projectedFree = plan.ProjectedFree,
            };
        });

        // The disks a person could sync to right now, cards first.
        bridge.Add("devices.volumes", _ => Task.Run<object?>(() =>
            VolumeInfo.List().Select(v => new VolumeDto(v.Id, v.Label, v.RootPath, v.Removable, v.TotalBytes, v.FreeBytes, v.Format)).ToList()));
    }
}
