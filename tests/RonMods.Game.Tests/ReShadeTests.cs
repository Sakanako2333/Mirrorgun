using System.Text;
using RonMods.Contracts;

namespace RonMods.Game.Tests;

/// <summary>What ReShade's place does not share with <see cref="RonbankTests"/>.</summary>
public sealed class ReShadeTests : IDisposable
{
    private static readonly byte[] ReShade = Encoding.ASCII.GetBytes("MZ\0\0 crosire's ReShade version '6.9.1'");
    private static readonly byte[] Other = Encoding.ASCII.GetBytes("MZ\0\0 OptiScaler");
    private readonly TempFolder _temp = new();
    private readonly HashSet<InstallTarget> _managed = [];
    private readonly string _root;

    public ReShadeTests() => _root = SteamTree.CreateGame(_temp.Folder("Games", "Ready Or Not"));
    public void Dispose() => _temp.Dispose();

    private EnvironmentReport Inspect() => new EnvironmentInspector(new FakeHost())
        .Inspect(new GameInstall(_root, _temp.Folder("Local"), null, null), Path.Combine(_temp.Root, "Library"), new AppSettings(), _managed);

    private string Put(string relative, byte[]? content = null)
    {
        var path = Path.Combine(_root, relative.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, content ?? [1]);
        return path;
    }

    private void Ours(string relative) => _managed.Add(InstallTarget.Create(TargetRoot.Game, relative));

    [Fact]
    public void The_dll_is_told_by_its_content()
    {
        Assert.Equal(ReShadeFound.None, Inspect().ReShade);
        Put(ReShadePaths.Settings);
        Put(ReShadePaths.Log);
        Assert.Equal(ReShadeFound.None, Inspect().ReShade);
        Put(ReShadePaths.Dll, Other);
        Assert.Equal(ReShadeFound.OtherTool, Inspect().ReShade);
        Put(ReShadePaths.Dll, ReShade);
        Assert.Equal(ReShadeFound.ByHand, Inspect().ReShade);
    }

    [Theory]
    [InlineData("d3d11.dll")]
    [InlineData("d3d12.dll")]
    public void ReShade_under_another_name_is_used_and_another_tool_there_is_not_in_the_way(string name)
    {
        Put(GameFolders.Binaries + "/" + name, Other);
        Assert.Equal(ReShadeFound.None, Inspect().ReShade);
        Put(GameFolders.Binaries + "/" + name, ReShade);
        Assert.Equal(ReShadeFound.ByHand, Inspect().ReShade);
        // Works all the same when somebody else has the usual place.
        Put(ReShadePaths.Dll, Other);
        Assert.Equal(ReShadeFound.ByHand, Inspect().ReShade);
    }

    [Fact]
    public void Our_copy_is_managed_while_it_is_there()
    {
        Ours(ReShadePaths.Dll);
        Assert.Equal(ReShadeFound.None, Inspect().ReShade);
        Put(ReShadePaths.Dll, ReShade);
        Assert.Equal(ReShadeFound.Managed, Inspect().ReShade);
    }

    [Fact]
    public void Shaders_of_others_are_named_and_ours_are_not()
    {
        Assert.Empty(Inspect().ForeignShaders);
        Ours(ReShadePaths.Shaders + "/Ours.fx");
        foreach (var name in new[] { "Ours.fx", "SMAA.fx", "sub/deep/Tint.FX", "Other.addonfx", "ReShade.fxh", "readme.txt" }) Put(ReShadePaths.Shaders + "/" + name);
        Put(ReShadePaths.ShaderRoot + "/Loose.fx");
        Put(ReShadePaths.Textures + "/lut.png");
        Put(GameFolders.Binaries + "/Outside.fx");
        var found = Inspect().ForeignShaders;
        Assert.Equal(["Loose.fx", "Other.addonfx", "ReShade.fxh", "SMAA.fx", "Tint.FX"], found.Order(StringComparer.Ordinal));
        Assert.Contains("smaa.FX", found);
        Assert.Empty(Inspect().Findings);
    }

    // ---- the log ----

    private const string Shaders = @"D:\Steam\Ready Or Not\ReadyOrNot\Binaries\Win64\reshade-shaders\Shaders\";

    private static string Entry(string level, string text) => $"14:25:07:123 [ 1234] | {level,-5} | {text}";

    [Fact]
    public void The_log_tells_which_effects_did_not_compile()
    {
        var at = DateTimeOffset.UnixEpoch;
        var log = GameLogReader.ParseReShade(at,
        [
            Entry("INFO", "Initializing crosire's ReShade version '6.9.1.2253' (64-bit) loaded from 'D:\\x\\dxgi.dll' into 'D:\\x\\game.exe' (0x1) ..."),
            Entry("INFO", $"Successfully compiled '{Shaders}Good.fx' in 0.1 s."),
            Entry("ERROR", $"Failed to compile '{Shaders}Bad.fx':"),
            $"{Shaders}Bad.fx(3, 1): warning X3206: implicit truncation",
            $"{Shaders}Bad.fx(12, 3): error X3004: undeclared identifier 'foo'",
            $"{Shaders}Bad.fx(13, 3): error X3000: another one",
            Entry("ERROR", $"Failed to compile '{Shaders}Again.fx' permutation:"),
            "x: error X1: y",
            Entry("ERROR", $"Failed to compile '{Shaders}Quiet.fx'!"),
            Entry("ERROR", "Source 'lut.png' for texture 'LutTex' was not found in any of the texture search paths!"),
            Entry("ERROR", "Source 'lut.png' for texture 'LutTex2' was not found in any of the texture search paths!"),
            Entry("WARN", $"Successfully compiled '{Shaders}Again.fx' in 0.2 s with warnings:"),
            "x: warning: an error is near",
            Entry("ERROR", "Failed to create screenshot directory 'x' with error code 5!"),
        ]);
        Assert.Equal((at, "6.9.1"), (log.At, log.Version));
        Assert.Equal([(Shaders + "Bad.fx", $"{Shaders}Bad.fx(12, 3): error X3004: undeclared identifier 'foo'"), (Shaders + "Quiet.fx", $"Failed to compile '{Shaders}Quiet.fx'!")], log.Failed);
        Assert.Equal("lut.png", Assert.Single(log.MissingTextures).Texture);

        var none = GameLogReader.ParseReShade(at, ["", "something else"]);
        Assert.Null(none.Version);
        Assert.Empty(none.Failed);
    }

    /// <summary>What 6.9.1 really wrote, shortened, with other paths.</summary>
    [Fact]
    public void A_real_log_is_understood()
    {
        const string log = """
            14:49:03:552 [30768] | INFO  | Initializing crosire's ReShade version '6.9.1.2253' (64-bit) loaded from 'D:\Game\dxgi.dll' into 'D:\Game\game.exe' (0xA5D0D5B1) ...
            14:49:03:553 [30768] | INFO  | > Found 21 match(es). Installing ...
            14:49:03:763 [30768] | INFO  |   | SwapEffect                              | 0                                       |
            14:49:03:778 [30768] | INFO  | Recreated runtime environment on runtime 00000181B99AB020 ('D:\Game\ReShade.ini').
            14:49:03:778 [32792] | ERROR | Failed to compile 'D:\Game\reshade-shaders\Shaders\Bad.fx':
            D:\Game\reshade-shaders\Shaders\Bad.fx(1, 1): preprocessor error: could not open included file 'nothere.fxh'

            14:49:03:786 [32796] | INFO  | Successfully compiled 'D:\Game\reshade-shaders\Shaders\CX4\Red.fx' in 0.006000 s.
            14:49:03:805 [30768] | WARN  | Preset 'D:\Game\reshade-presets\我的 look.ini' uses unknown technique 'Bad@Bad.fx'.
            14:49:03:805 [30768] | WARN  | Preset 'D:\Game\reshade-presets\我的 look.ini' uses unknown technique 'Gone@Gone.fx'.
            14:49:03:836 [30768] | ERROR | Source 'CX4/gone.png' for texture 'V__Tex2' was not found in any of the texture search paths!
            14:49:11:190 [30768] | INFO  | Exiting ...
            """;
        var read = GameLogReader.ParseReShade(DateTimeOffset.UnixEpoch, log.ReplaceLineEndings("\n").Split('\n'));
        Assert.Equal("nothere.fxh", Assert.Single(read.MissingIncludes).Value);
        Assert.Equal("6.9.1", read.Version);
        var failed = Assert.Single(read.Failed);
        Assert.Equal(@"D:\Game\reshade-shaders\Shaders\Bad.fx", failed.Effect);
        Assert.EndsWith("could not open included file 'nothere.fxh'", failed.Line);
        Assert.Equal("CX4/gone.png", Assert.Single(read.MissingTextures).Texture);
        // Bad is told above already.
        Assert.Equal("Gone@Gone.fx", Assert.Single(read.UnknownTechniques).Technique);
    }

    [Fact]
    public void The_log_is_read_from_the_game_folder()
    {
        var game = new GameInstall(_root, _temp.Folder("Local"), null, null);
        Assert.Null(new GameLogReader().Read(game, TestContext.Current.CancellationToken).ReShade);
        Put(ReShadePaths.Log, Encoding.UTF8.GetBytes(Entry("ERROR", $"Failed to compile '{Shaders}Bad.fx'!") + "\r\n"));
        Assert.Single(new GameLogReader().Read(game, TestContext.Current.CancellationToken).ReShade!.Failed);
    }
}
