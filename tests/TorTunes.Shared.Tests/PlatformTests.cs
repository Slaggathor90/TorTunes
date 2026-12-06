using TorTunes.Shared;

namespace TorTunes.Shared.Tests;

public class PlatformTests
{
    private sealed class FakeMac : IPlatform
    {
        public string FileManagerName => "Finder";
        public void ShowInFileManager(string filePath) { }
        public void OpenFolder(string folderPath) { }
        public void OpenTextFile(string filePath) { }
    }

    [Fact]
    public void Menu_text_names_the_systems_file_manager() =>
        Assert.Equal("Show in Finder", ((IPlatform)new FakeMac()).ShowInText);
}
