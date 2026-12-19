using TorTunes.Core.Home;

namespace TorTunes.Core.Tests;

public class LibraryFileTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "tortunes-libfile-" + Guid.NewGuid().ToString("N"));
    public LibraryFileTests() => Directory.CreateDirectory(_dir);
    public void Dispose() { try { Directory.Delete(_dir, true); } catch (IOException) { } }

    [Fact]
    public void New_library_gets_a_file_with_a_unique_id_and_the_folder_name()
    {
        var info = LibraryFile.Create(_dir);
        var read = LibraryFile.Read(LibraryFile.PathIn(_dir));
        Assert.True(read.Ok);
        Assert.Equal(info.Id, read.Info!.Id);
        Assert.Equal(new DirectoryInfo(_dir).Name, read.Info.Name);
        Assert.NotEqual(info.Id, LibraryFile.Create(Directory.CreateDirectory(Path.Combine(_dir, "other")).FullName).Id);
    }

    [Fact]
    public void Missing_file_is_reported_as_missing()
        => Assert.Equal(LibraryFileState.Missing, LibraryFile.Read(LibraryFile.PathIn(_dir)).State);

    [Fact]
    public void Create_never_replaces_an_existing_file()
    {
        var first = LibraryFile.Create(_dir);
        Assert.Throws<IOException>(() => LibraryFile.Create(_dir));
        Assert.Equal(first.Id, LibraryFile.Read(LibraryFile.PathIn(_dir)).Info!.Id);
    }

    [Fact]
    public void ReadOrCreate_keeps_the_id_of_an_existing_file()
    {
        var a = LibraryFile.ReadOrCreate(_dir)!;
        Assert.Equal(a.Id, LibraryFile.ReadOrCreate(_dir)!.Id);
    }

    [Fact]
    public void Damaged_file_is_left_alone()
    {
        var path = LibraryFile.PathIn(_dir);
        File.WriteAllText(path, "{ not json");
        Assert.Equal(LibraryFileState.Unreadable, LibraryFile.Read(path).State);
        Assert.Null(LibraryFile.ReadOrCreate(_dir));
        Assert.Equal("{ not json", File.ReadAllText(path));
    }

    [Fact]
    public void File_from_a_newer_format_is_left_alone()
    {
        var path = LibraryFile.PathIn(_dir);
        var text = "{\"format\": 99, \"name\": \"x\", \"id\": \"" + Guid.NewGuid() + "\"}";
        File.WriteAllText(path, text);
        Assert.Equal(LibraryFileState.Unreadable, LibraryFile.Read(path).State);
        Assert.Null(LibraryFile.ReadOrCreate(_dir));
        Assert.Equal(text, File.ReadAllText(path));
    }

    [Fact]
    public void Rewriting_keeps_the_previous_version_as_bak_and_leaves_no_temp_files()
    {
        var info = LibraryFile.Create(_dir);
        var path = LibraryFile.PathIn(_dir);
        LibraryFile.Write(path, info with { Name = "Renamed" });
        Assert.Equal("Renamed", LibraryFile.Read(path).Info!.Name);
        Assert.True(File.Exists(path + ".bak"));
        Assert.Empty(Directory.GetFiles(_dir, "*.tmp-*"));
    }

    [Fact]
    public void The_music_folder_is_the_folder_the_file_sits_in()
        => Assert.Equal(Path.GetFullPath(_dir), LibraryFile.FolderOf(LibraryFile.PathIn(_dir)));
}
