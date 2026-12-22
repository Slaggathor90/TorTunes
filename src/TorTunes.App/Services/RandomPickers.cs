using TorTunes.Shared;

namespace TorTunes.App.Services;

/// <summary>One Random-button memory per page type. Lives as long as the app runs (so it survives switching pages); never saved.</summary>
public static class RandomPickers
{
    public static readonly RandomPicker Albums = new();
    public static readonly RandomPicker Artists = new();
    public static readonly RandomPicker Genres = new();
}
