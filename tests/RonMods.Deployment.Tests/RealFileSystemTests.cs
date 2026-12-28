namespace RonMods.Deployment.Tests;

/// <summary>"There is no file" and "it cannot be looked at" lead to opposite decisions after a crash.</summary>
public sealed class RealFileSystemTests : IDisposable
{
    private readonly string _root = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "ronmods-deployment-tests", Guid.NewGuid().ToString("N"))).FullName;
    private readonly RealFileSystem _fs = new() { RetryLocks = false };

    private string Closed()
    {
        if (OperatingSystem.IsWindows() || Environment.IsPrivilegedProcess) Assert.Skip("需要能给当前用户关掉权限的系统");
        var folder = Path.Combine(_root, "closed");
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "manifest.json"), "{}");
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(folder, UnixFileMode.None);
        return folder;
    }

    [Fact]
    public void Only_a_file_that_is_not_there_reads_as_nothing()
    {
        Assert.Null(_fs.ReadAll(Path.Combine(_root, "none")));
        Assert.Null(_fs.ReadAll(Path.Combine(_root, "none", "none")));
        Assert.Null(_fs.ReadAll(_root));
        var path = Path.Combine(Closed(), "manifest.json");
        Assert.False(File.Exists(path)); // what used to be taken for "no records"
        Assert.Throws<UnauthorizedAccessException>(() => _fs.ReadAll(path));
        Assert.Equal(LoadStatus.Unreadable, StateFiles.LoadManifest(_fs, path).Status);
        Assert.Throws<UnauthorizedAccessException>(() => StateFiles.LoadJournal(_fs, path));
    }

    /// <summary>On some computers Windows gives such files a new time, and the engine would take them for changed by somebody else.</summary>
    [Theory]
    [InlineData(1)]
    [InlineData(16)]
    [InlineData(4096)]
    [InlineData(4097)]
    public void A_rename_keeps_the_time_of_a_file_with_two_names(int size)
    {
        var (library, game) = (Path.Combine(_root, "library.pak"), Path.Combine(_root, "game.pak"));
        File.WriteAllBytes(library, new byte[size]);
        var time = new DateTime(2026, 11, 28, 14, 10, 0, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(library, time);
        var fs = new RealFileSystem { RetryLocks = false, Durable = OperatingSystem.IsWindows() };
        fs.HardLink(library, game);
        fs.Rename(game, game + ".old");
        Assert.Equal((time, time), (File.GetLastWriteTimeUtc(game + ".old"), File.GetLastWriteTimeUtc(library)));
    }

    [Fact]
    public void Only_a_file_with_the_same_content_gets_its_time_back()
    {
        var path = Path.Combine(_root, "small.pak");
        File.WriteAllText(path, "ours");
        File.SetLastWriteTimeUtc(path, new DateTime(2026, 11, 28, 14, 10, 0, DateTimeKind.Utc));
        var before = _fs.Stat(path)!;
        File.SetLastWriteTimeUtc(path, DateTime.UtcNow);
        _fs.KeepTime(path, before, "ours"u8.ToArray());
        Assert.Equal(before, _fs.Stat(path));

        File.WriteAllText(path, "game"); // as long, and written by somebody else
        _fs.KeepTime(path, before, "ours"u8.ToArray());
        Assert.NotEqual(before.MtimeTicks, _fs.Stat(path)!.MtimeTicks);
        Assert.Equal("game", File.ReadAllText(path));
    }

    [Fact]
    public void A_file_that_cannot_be_opened_for_writing_may_be_in_use()
    {
        var path = Path.Combine(_root, "dxgi.dll");
        Assert.False(_fs.MayBeInUse(path));
        File.WriteAllText(path, "dll");
        var time = File.GetLastWriteTimeUtc(path);
        Assert.False(_fs.MayBeInUse(path));
        Assert.Equal(("dll", time), (File.ReadAllText(path), File.GetLastWriteTimeUtc(path)));
        File.SetAttributes(path, FileAttributes.ReadOnly);
        Assert.True(Environment.IsPrivilegedProcess || _fs.MayBeInUse(path));
        File.SetAttributes(path, FileAttributes.Normal);
        Assert.True(_fs.MayBeInUse(Path.Combine(Closed(), "dxgi.dll")));
    }

    public void Dispose()
    {
        var closed = Path.Combine(_root, "closed");
        if (!OperatingSystem.IsWindows() && Directory.Exists(closed)) File.SetUnixFileMode(closed, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        Directory.Delete(_root, recursive: true);
    }
}
