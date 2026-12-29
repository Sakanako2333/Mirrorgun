using RonMods.Contracts;

namespace RonMods.Manager.Tests;

public class Ue4ssChoiceTests
{
    private static ModFile Core(string path, long size = 1) => new(path, FileKind.Ue4ssCore, InstallTarget.Create(TargetRoot.Game, GameFolders.Binaries + "/" + path), size, true);

    private static ModPackage Loader(Ue4ssLayout layout, long proxySize = 1, bool bp = true, string? without = null)
    {
        var root = layout == Ue4ssLayout.New ? "ue4ss/" : "";
        var files = new List<ModFile> { Core("dwmapi.dll", proxySize), Core(root + "UE4SS.dll"), Core(root + "UE4SS-settings.ini") };
        if (bp) files.Add(Core(root + "Mods/BPModLoaderMod/Scripts/main.lua"));
        files.RemoveAll(f => f.LibraryPath.EndsWith(without ?? "-"));
        return new ModPackage(IModStore.LoaderId, "UE4SS", "ue4ss", null, new ModSource(null, null, null, null, null), DateTimeOffset.UtcNow, files, null);
    }

    private static Ue4ssState Found(Ue4ssOwner owner, Ue4ssProblem problem = Ue4ssProblem.None, Ue4ssLayout? layout = Ue4ssLayout.Old, params string[] files) => new(owner, layout, null, problem) { Files = files, BpModLoader = BpModLoaderState.Off };

    [Theory]
    [InlineData(Ue4ssOwner.ByHand, Ue4ssLayout.Old)]
    [InlineData(Ue4ssOwner.ByHand, Ue4ssLayout.New)]
    [InlineData(Ue4ssOwner.Vortex, Ue4ssLayout.Old)]
    public void One_that_works_in_the_game_is_used_with_or_without_ours(Ue4ssOwner owner, Ue4ssLayout layout)
    {
        foreach (var loader in new[] { null, Loader(Ue4ssLayout.New), Loader(Ue4ssLayout.Old) })
            Assert.Equal(new Ue4ssChoice(layout, false, true, null), Ue4ssChoice.Of(Found(owner, layout: layout), loader, true));
        Assert.False(Ue4ssChoice.Of(Found(owner, layout: layout) with { BpModLoader = BpModLoaderState.Missing }, Loader(layout), true).HasBpModLoader);
    }

    [Theory]
    [InlineData(Ue4ssOwner.ByHand, Ue4ssProblem.BothLayouts, "接管")]
    [InlineData(Ue4ssOwner.ByHand, Ue4ssProblem.Incomplete, "接管")]
    [InlineData(Ue4ssOwner.ByHand, Ue4ssProblem.ProxyDoesNotFit, "接管")]
    [InlineData(Ue4ssOwner.ByHand, Ue4ssProblem.ProxyOfOtherTool, "那个工具")]
    [InlineData(Ue4ssOwner.Vortex, Ue4ssProblem.Incomplete, "Purge")]
    [InlineData(Ue4ssOwner.Vortex, Ue4ssProblem.ProxyOfOtherTool, "Purge")]
    [InlineData(Ue4ssOwner.Managed, Ue4ssProblem.BothLayouts, "接管")]
    public void A_broken_one_of_others_blocks_whatever_the_library_has(Ue4ssOwner owner, Ue4ssProblem problem, string advice)
    {
        foreach (var loader in new[] { null, Loader(Ue4ssLayout.New) })
        {
            var choice = Ue4ssChoice.Of(Found(owner, problem, null, "x"), loader, true);
            Assert.Null(choice.Layout);
            Assert.Equal(BlockReason.Ue4ssBroken, choice.Block!.Reason);
            Assert.Contains("整个 Mod 都没有装进游戏", choice.Block.Message);
            Assert.Contains(advice, choice.Block.Message);
        }
    }

    [Theory]
    [InlineData(Ue4ssOwner.None, Ue4ssProblem.None)]
    [InlineData(Ue4ssOwner.Managed, Ue4ssProblem.None)]
    [InlineData(Ue4ssOwner.Managed, Ue4ssProblem.Incomplete)]
    [InlineData(Ue4ssOwner.Managed, Ue4ssProblem.BothLayouts)]
    [InlineData(Ue4ssOwner.Managed, Ue4ssProblem.ProxyDoesNotFit)]
    public void Otherwise_ours_is_used_in_its_own_layout(Ue4ssOwner owner, Ue4ssProblem problem)
    {
        var found = Found(owner, problem);
        Assert.Equal(new Ue4ssChoice(Ue4ssLayout.New, true, true, null), Ue4ssChoice.Of(found, Loader(Ue4ssLayout.New), true));
        Assert.Equal(new Ue4ssChoice(Ue4ssLayout.Old, true, false, null), Ue4ssChoice.Of(found, Loader(Ue4ssLayout.Old, 58_368, bp: false), true));
        Assert.Equal(BlockReason.Ue4ssMissing, Ue4ssChoice.Of(found, null, false).Block!.Reason);
    }

    [Fact]
    public void A_copy_in_the_library_that_cannot_work_counts_as_missing()
    {
        ModBlock Block(ModPackage loader, bool there = true) => Ue4ssChoice.Of(Ue4ssState.None, loader, there).Block!;
        var blocks = new[]
        {
            Block(Loader(Ue4ssLayout.New), there: false), Block(Loader(Ue4ssLayout.New, 58_368)), Block(Loader(Ue4ssLayout.New, without: "UE4SS.dll")),
            Block(Loader(Ue4ssLayout.Old, without: "dwmapi.dll")), Block(Loader(Ue4ssLayout.Old, without: "settings.ini")),
        };
        Assert.All(blocks, b => { Assert.Equal(BlockReason.Ue4ssMissing, b.Reason); Assert.Contains($"下载 {Ue4ssPaths.DownloadName}，不用解压，直接拖进来", b.Message); });
        Assert.Contains("杀毒软件", blocks[0].Message);
    }
}
