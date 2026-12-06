using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.UI.Xaml.Media;
using TorTunes.Core.Models;
using TorTunes.Playback;

namespace TorTunes.App.Services;

/// <summary>The shared player plus the cover picture in WinUI's picture type, for the player bar and big cover view.</summary>
public sealed partial class WinPlayerService(IUiDispatcher ui, LibraryService library, OutputMode mode, int wasapiDevice = -1)
    : PlayerService(ui, library, mode, wasapiDevice)
{
    [ObservableProperty] public partial ImageSource? Cover { get; set; }

    protected override async Task OnCoverNeeded(Track? track) =>
        Cover = track == null ? null : await CoverLoader.LoadAsync(track, 128);
}