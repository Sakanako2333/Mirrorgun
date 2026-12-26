using System.Text;

namespace RonMods.EndToEnd.Tests;

/// <summary>ronbank's dsound.dll comes and goes with the sounds that need it, and somebody else's is never touched.</summary>
public sealed class RonbankScenarios
{
    private static readonly byte[] Settings = Encoding.UTF8.GetBytes("[ronbank]\r\nPreloadSampleData=1\r\nLog=1\r\n");

    private static byte[] Dll(string build) => Encoding.UTF8.GetBytes($"MZ{Content.Tag}{build}|ronbank loader 0.1 attached to %s|{new string('x', 900)}");

    private static ArchiveEntry Entry(string path, byte[] bytes) => new(path, bytes, null, Place.NotInstalled);

    private static ModArchive Loader(string build) => new("ronbank-" + build, $"ronbank-loader-{build}.zip", "",
    [
        Entry("Core/ReadyOrNot/Binaries/Win64/dsound.dll", Dll(build)), Entry("Core/ReadyOrNot/Binaries/Win64/ronbank.ini", Settings),
        Entry("fomod/info.xml", "<fomod/>"u8.ToArray()), Entry("fomod/ModuleConfig.xml", "<config/>"u8.ToArray()),
    ]);

    private static async Task<ModPackage> ImportLoader(World world, string build, bool trust = true)
    {
        var archive = Loader(build);
        var path = Path.Combine(world.Sandbox.Root, "MoreDownloads", archive.FileName);
        FileTools.Write(path, archive.ToZip());
        await using var session = await world.Manager.BeginImportAsync([path], World.Ct);
        Assert.True(session.Analysis.IsBankLoaderOnly, string.Join(" | ", session.Analysis.Issues.Select(i => i.Message)));
        Assert.False(session.Ronbank!.IsKnown);
        return await world.Manager.CommitImportAsync(session, ImportChoices.Defaults(session.Analysis) with { TrustBankLoader = trust }, replaceModId: null, null, World.Ct);
    }

    private static string InGame(World world, string path) => world.Sandbox.GameFile(path);

    [Fact(DisplayName = "坏了的话：ronbank 没跟着声音 mod 装进游戏，关掉之后还留在游戏里，或玩家改的设置丢了")]
    public async Task It_comes_and_goes_with_the_sounds()
    {
        await using var world = await World.CreateAsync();
        var sound = await world.ImportAsync("modbanks");
        var pak = await world.ImportAsync("flashlight");
        await world.EnableAsync(sound, pak);
        await world.ApplyAsync();
        Assert.True(world.State.Ronbank.IsMissing);
        Assert.True(world.Row(sound).Applied);

        // A build nobody looked at needs a clear yes.
        await Assert.ThrowsAsync<ManagerException>(() => ImportLoader(world, "a", trust: false));
        Assert.Null(world.State.Ronbank.Loader);
        await ImportLoader(world, "a");
        Assert.False(world.State.Ronbank.IsMissing);
        Assert.True(world.State.Preview.NeedsApply);
        await world.ApplyAsync();
        Assert.Equal(RonbankFound.Managed, world.State.Ronbank.Game);
        Assert.Equal(Dll("a"), File.ReadAllBytes(InGame(world, RonbankPaths.Dll)));

        // The game ran: a log, and the player turned the log off afterwards.
        FileTools.Write(InGame(world, RonbankPaths.Log), "loaded ModBanks/RadioChatter.bank"u8.ToArray());
        world.Edits.RonbankSettings = Encoding.UTF8.GetBytes("[ronbank]\r\nPreloadSampleData=0\r\nLog=0\r\n");
        FileTools.Write(InGame(world, RonbankPaths.Settings), world.Edits.RonbankSettings);
        await world.RestartAppAsync();
        await world.DisableAsync(sound);
        await world.ApplyAsync();
        Assert.False(File.Exists(InGame(world, RonbankPaths.Dll)) || File.Exists(InGame(world, RonbankPaths.Settings)) || File.Exists(InGame(world, RonbankPaths.Log)));
        world.AssertSurvives(world.Edits.RonbankSettings, "The changed ronbank.ini");

        await world.EnableAsync(sound);
        await world.ApplyAsync();
        await ImportLoader(world, "b");
        await world.ApplyAsync();
        Assert.Equal(Dll("b"), File.ReadAllBytes(InGame(world, RonbankPaths.Dll)));
        Assert.Equal(world.Edits.RonbankSettings, File.ReadAllBytes(InGame(world, RonbankPaths.Settings)));

        await world.Manager.RemoveRonbankAsync();
        await world.ApplyAsync();
        Assert.False(File.Exists(InGame(world, RonbankPaths.Dll)));
        Assert.True(world.Row(sound).Applied);
        await world.RestoreAsync();
        world.AssertNothingElseWasTouched();
    }

    [Theory(DisplayName = "坏了的话：玩家自己装的 ronbank，或别的工具的 dsound.dll，被管理器换掉或删掉")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_dll_that_is_not_ours_stays(bool isRonbank)
    {
        await using var world = await World.CreateAsync(start: false, scenario: $"dsound-{isRonbank}");
        FileTools.Write(InGame(world, RonbankPaths.Dll), isRonbank ? Dll("by hand") : Content.Bytes("dsound.dll", "surround sound tool", 4));
        FileTools.Write(InGame(world, RonbankPaths.Settings), "[ronbank]\r\nLog=0\r\n"u8.ToArray());
        world.Rebaseline();
        await world.StartAppAsync();
        await ImportLoader(world, "a");
        var sound = await world.ImportAsync("modbanks");
        await world.EnableAsync(sound);
        await world.ApplyAsync();
        Assert.Equal(isRonbank ? RonbankFound.ByHand : RonbankFound.OtherTool, world.State.Ronbank.Game);
        Assert.Equal(!isRonbank, world.State.Ronbank.IsBlocked);
        Assert.True(world.Row(sound).Applied);
        await world.RestartAppAsync();
        await world.DisableAsync(sound);
        await world.ApplyAsync();
        await world.EnableAsync(sound);
        await world.ApplyAsync();
        await world.RestoreAsync();

        var plan = await world.Manager.PlanFullResetAsync(World.Ct);
        Assert.Equal(isRonbank, plan.ForeignFiles.Contains(RonbankPaths.Dll));
        await world.Manager.FullResetAsync(plan.ForeignFiles, null, World.Ct);
        Assert.Equal(!isRonbank, File.Exists(InGame(world, RonbankPaths.Dll)));
        if (world.State.SetAside.Count > 0) await world.Manager.PutBackAsync(Assert.Single(world.State.SetAside).Id, null, World.Ct);
        world.AssertPristine("a full reset, and everything put back");
        world.AssertNothingElseWasTouched();
    }

    [Fact(DisplayName = "坏了的话：枪械 mod 自带 ronbank 时整包导不进来，或自带的那份被装进了游戏")]
    public async Task One_that_a_mod_brings_is_not_used()
    {
        await using var world = await World.CreateAsync();
        var builder = new ModArchiveCatalog.Builder("mygun", 5);
        var gun = await world.ImportAsync(new ModArchive("mygun", "My Gun-9600-1-0-1796000000.zip", "",
        [
            builder.Pak("ReadyOrNot/Content/Paks/~mods/pakchunk99-Mods_MyGun_P.pak", ModArchiveCatalog.RootMount, ["ReadyOrNot/Content/Mods/MyGun/Gun.uasset"]),
            builder.Bank("ReadyOrNot/Content/FMOD/Desktop/ModBanks/MyGun.bank"),
            Entry("ReadyOrNot/Binaries/Win64/dsound.dll", Dll("bundled")),
        ]));
        Assert.True(gun.NeedsRonbank);
        Assert.Null(world.State.Ronbank.Loader);
        await world.EnableAsync(gun);
        await world.ApplyAsync();
        Assert.False(File.Exists(InGame(world, RonbankPaths.Dll)));
        Assert.True(world.State.Ronbank.IsMissing);
        await ImportLoader(world, "a");
        await world.ApplyAsync();
        await world.RemoveAsync(gun);
        await world.ApplyAsync();
        world.AssertPristine("removing the only mod that needed ronbank");
        world.AssertNothingElseWasTouched();
    }

    [Fact(DisplayName = "真实的 ronbank 压缩包能导入和安装（没有提供文件时跳过）")]
    public async Task The_real_archives_are_known()
    {
        var folder = Environment.GetEnvironmentVariable("RONMODS_RONBANK");
        Assert.SkipWhen(folder is null, "RONMODS_RONBANK is not set");
        await using var world = await World.CreateAsync();
        await world.EnableAsync(await world.ImportAsync("modbanks"));
        foreach (var zip in Directory.GetFiles(folder!, "*.zip"))
        {
            await using var session = await world.Manager.BeginImportAsync([zip], World.Ct);
            Assert.True(session.Analysis.IsBankLoaderOnly && session.Ronbank!.IsKnown, zip);
            var loader = await world.Manager.CommitImportAsync(session, ImportChoices.Defaults(session.Analysis), replaceModId: null, null, World.Ct);
            Assert.Equal(session.Ronbank!.Version, loader.Version);
            await world.ApplyAsync();
            var release = RonbankPaths.KnownReleases.Single(r => r.Version == loader.Version);
            Assert.Equal(release.DllSha256, Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(InGame(world, RonbankPaths.Dll)))));
        }
        await world.RestoreAsync();
    }
}
