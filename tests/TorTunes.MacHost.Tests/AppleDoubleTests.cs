namespace TorTunes.MacHost.Tests;

public class AppleDoubleTests
{
    [Fact]
    public void Only_sidecars_of_files_sync_wrote_are_removed()
    {
        var dir = Directory.CreateTempSubdirectory("tt-ad").FullName;
        try
        {
            void Write(string rel)
            {
                var path = Path.Combine(dir, rel);
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.WriteAllText(path, "x");
            }
            bool Has(string rel) => File.Exists(Path.Combine(dir, rel));

            // Written by sync: a manifest entry and one of the app's own files.
            Write("Artist/a.flac"); Write("Artist/._a.flac");
            Write(".tortunes/favorites.json"); Write(".tortunes/._favorites.json");
            // Not written by sync: other files with their sidecars, and a sidecar with nothing beside it.
            Write("Artist/mine.mp3"); Write("Artist/._mine.mp3");
            Write(".tortunes/notes.txt"); Write(".tortunes/._notes.txt");
            Write("Artist/._gone.flac");

            Assert.Equal(2, SyncMethods.RemoveAppleDouble(dir, ["Artist/a.flac", "Artist/gone.flac"]));

            Assert.True(Has("Artist/a.flac"));
            Assert.False(Has("Artist/._a.flac"));
            Assert.True(Has(".tortunes/favorites.json"));
            Assert.False(Has(".tortunes/._favorites.json"));
            Assert.True(Has("Artist/._mine.mp3"));
            Assert.True(Has(".tortunes/._notes.txt"));
            Assert.True(Has("Artist/._gone.flac"));
        }
        finally { Directory.Delete(dir, true); }
    }
}
