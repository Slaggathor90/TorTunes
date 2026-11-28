using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using TorTunes.Core.Data;

namespace TorTunes.App.Services;

public static class FolderActions
{
    public static async Task<string?> PickFolderAsync()
    {
        var picker = new Windows.Storage.Pickers.FolderPicker();
        picker.FileTypeFilter.Add("*");
        WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(App.MainWindow));
        var folder = await picker.PickSingleFolderAsync();
        return folder?.Path;
    }

    public static async Task AddLibraryFolderAsync(XamlRoot root)
    {
        var path = await PickFolderAsync();
        if (path == null) return;
        try
        {
            App.Library.AddRoot(path);
        }
        catch (NestedRootException ex)
        {
            await ShowMessageAsync(root, "Can't add this folder", ex.Message);
        }
    }

    public static async Task ShowMessageAsync(XamlRoot root, string title, string message)
    {
        var dlg = new ContentDialog { Title = title, Content = message, CloseButtonText = "OK", XamlRoot = root };
        await dlg.ShowAsync();
    }

    public static async Task<bool> ConfirmAsync(XamlRoot root, string title, string message, string primary)
    {
        var dlg = new ContentDialog
        {
            Title = title, Content = message, PrimaryButtonText = primary, CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary, XamlRoot = root,
        };
        return await dlg.ShowAsync() == ContentDialogResult.Primary;
    }
}
