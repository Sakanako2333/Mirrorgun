using System.Text;
using RonMods.Contracts;

namespace RonMods.Game.Tests;

public sealed class RonbankTests : IDisposable
{
    private readonly TempFolder _temp = new();
    private readonly HashSet<InstallTarget> _managed = [];
    private readonly string _root;

    public RonbankTests() => _root = SteamTree.CreateGame(_temp.Folder("Games", "Ready Or Not"));

    public void Dispose() => _temp.Dispose();

    private string Dll => Path.Combine(_root, "ReadyOrNot", "Binaries", "Win64", "dsound.dll");

    private EnvironmentReport Inspect() => new EnvironmentInspector(new FakeHost())
        .Inspect(new GameInstall(_root, _temp.Folder("Local"), null, null), Path.Combine(_temp.Root, "Library"), new AppSettings(), _managed);

    private RonbankFound Found() => Inspect().Ronbank;

    /// <summary>Bytes that are no text, the mark in the middle of them.</summary>
    private static byte[] Ronbank(int before = 5000, int after = 3000)
    {
        var bytes = new byte[before + after];
        new Random(7).NextBytes(bytes);
        return [.. bytes[..before], .. Encoding.ASCII.GetBytes(RonbankPaths.ContentMark), .. bytes[before..]];
    }

    private void Put(byte[] content)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Dll)!);
        File.WriteAllBytes(Dll, content);
    }

    [Fact]
    public void Nothing_there_is_none()
    {
        Assert.Equal(RonbankFound.None, Found());

        // What ronbank leaves behind does nothing by itself.
        TempFolder.Touch(Path.GetDirectoryName(Dll)!, "ronbank.ini");
        TempFolder.Touch(Path.GetDirectoryName(Dll)!, "ronbank.log");
        Assert.Equal(RonbankFound.None, Found());

        Directory.Delete(Path.Combine(_root, "ReadyOrNot", "Binaries"), recursive: true);
        Assert.Equal(RonbankFound.None, Found());
        Directory.Delete(_root, recursive: true);
        Assert.Equal(RonbankFound.None, Found());
        Directory.CreateDirectory(_root);
    }

    [Theory]
    [InlineData(5000, 3000)]
    [InlineData(0, 100)]
    [InlineData(100, 0)]
    public void The_mark_anywhere_in_the_file_makes_it_ronbank(int before, int after)
    {
        Put(Ronbank(before, after));
        Assert.Equal(RonbankFound.ByHand, Found());
    }

    [Fact]
    public void Another_dll_or_an_empty_file_is_another_tool()
    {
        foreach (var content in new[] { "MZ some sound tool", "", "ronbank", "RONBANK LOADER", "ronbank  loader" })
        {
            Put(Encoding.ASCII.GetBytes(content));
            Assert.Equal(RonbankFound.OtherTool, Found());
        }
    }

    [Fact]
    public void Only_a_file_of_sensible_size_is_read()
    {
        Put(Ronbank());
        using (var stream = File.OpenWrite(Dll)) stream.SetLength(RonbankPaths.MaxDllSize);
        Assert.Equal(RonbankFound.ByHand, Found());
        using (var stream = File.OpenWrite(Dll)) stream.SetLength(RonbankPaths.MaxDllSize + 1);
        Assert.Equal(RonbankFound.OtherTool, Found());
    }

    [Fact]
    public void Our_copy_is_managed_while_it_is_there()
    {
        _managed.Add(InstallTarget.Create(TargetRoot.Game, RonbankPaths.Dll.ToLowerInvariant()));
        // Taken away by a virus scanner.
        Assert.Equal(RonbankFound.None, Found());
        Put(Ronbank());
        Assert.Equal(RonbankFound.Managed, Found());
        File.Delete(Dll);
        Assert.Equal(RonbankFound.None, Found());
    }

    [Fact]
    public void Our_settings_alone_do_not_make_the_dll_ours()
    {
        _managed.Add(InstallTarget.Create(TargetRoot.Game, RonbankPaths.Settings));
        Assert.Equal(RonbankFound.None, Found());
        Put(Ronbank());
        Assert.Equal(RonbankFound.ByHand, Found());
    }

    [Fact]
    public void What_cannot_be_read_is_another_tool_and_never_none()
    {
        Directory.CreateDirectory(Dll);
        Assert.Equal(RonbankFound.OtherTool, Found());
        Directory.Delete(Dll);

        Put(Ronbank());
        Assert.SkipUnless(TempFolder.CanLock, "需要能用权限位锁住文件的系统");
        _temp.Lock(Dll);
        Assert.Equal(RonbankFound.OtherTool, Found());
        _temp.Lock(Path.GetDirectoryName(Dll)!);
        Assert.Equal(RonbankFound.OtherTool, Found());
    }

    [Fact]
    public void A_link_is_followed_and_one_to_nowhere_still_takes_the_place()
    {
        var elsewhere = Path.Combine(_temp.Folder("Elsewhere"), "dsound.dll");
        File.WriteAllBytes(elsewhere, Ronbank());
        try
        {
            File.CreateSymbolicLink(Dll, elsewhere);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Assert.Skip("这个系统不允许当前用户创建符号链接");
        }

        Assert.Equal(RonbankFound.ByHand, Found());
        File.Delete(elsewhere);
        Assert.Equal(RonbankFound.OtherTool, Found());
    }

    [Fact]
    public void A_file_the_game_has_open_can_be_looked_at_and_nothing_changes()
    {
        Put(Ronbank());
        var time = File.GetLastWriteTimeUtc(Dll);
        using (new FileStream(Dll, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete))
            Assert.Equal(RonbankFound.ByHand, Found());
        Assert.Equal(time, File.GetLastWriteTimeUtc(Dll));
        Assert.Equal(Ronbank(), File.ReadAllBytes(Dll));
        Assert.Empty(Inspect().Findings);
    }
}
