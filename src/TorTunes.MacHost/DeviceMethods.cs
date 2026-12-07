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

        bridge.Add("devices.list", _ => Task.FromResult<object?>(sync.Presets.Select(Dto).ToList()));

        // The disks a person could sync to right now, cards first.
        bridge.Add("devices.volumes", _ => Task.Run<object?>(() =>
            VolumeInfo.List().Select(v => new VolumeDto(v.Id, v.Label, v.RootPath, v.Removable, v.TotalBytes, v.FreeBytes, v.Format)).ToList()));
    }
}
