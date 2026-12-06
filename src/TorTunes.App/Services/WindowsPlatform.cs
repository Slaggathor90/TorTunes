using System.Diagnostics;

namespace TorTunes.App.Services;

public sealed class WindowsPlatform : IPlatform
{
    public string FileManagerName => "File Explorer";

    public void ShowInFileManager(string filePath) => Process.Start("explorer.exe", $"/select,\"{filePath}\"");

    public void OpenTextFile(string filePath) => Process.Start("notepad.exe", $"\"{filePath}\"");

    public void OpenFolder(string folderPath) => Process.Start("explorer.exe", $"\"{folderPath}\"");
}
