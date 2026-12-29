using RonMods.Contracts;

namespace RonMods.App.Demo;

public enum DemoUe4ss
{
    /// <summary>No script mods besides the one from an older version.</summary>
    NoScripts,
    /// <summary>Script mods are enabled, but there is no UE4SS.</summary>
    Missing,
    /// <summary>Our copy is in the library and in the game.</summary>
    Ready,
    /// <summary>The player put 3.0.1 in by hand, without BPModLoaderMod.</summary>
    ByHand,
    /// <summary>Two copies by hand, and a good one in the library.</summary>
    Broken,
    /// <summary>The same without one in the library.</summary>
    BrokenAlone,
}

// Script mods and UE4SS, made up like the rest.
public sealed partial class DemoManager
{
    private const string TakenFolder = "RonCQB";

    private readonly List<StoredPlayerFiles> _stored = [];
    private ModPackage? _loader;
    private Ue4ssState _handMade = Ue4ssState.None;
    private bool _folderTaken;

    private void InitializeUe4ss()
    {
        var kind = _options.Ue4ss;
        _folderTaken = kind != DemoUe4ss.NoScripts;
        if (kind is DemoUe4ss.Ready or DemoUe4ss.Broken) _loader = DemoData.Loader("4.0.0");
        _handMade = kind switch
        {
            DemoUe4ss.ByHand => new(Ue4ssOwner.ByHand, Ue4ssLayout.Old, "3.0.1", Ue4ssProblem.None) { BpModLoader = BpModLoaderState.Missing, Files = ["ReadyOrNot/Binaries/Win64/UE4SS.dll", "ReadyOrNot/Binaries/Win64/Mods/"] },
            DemoUe4ss.Broken or DemoUe4ss.BrokenAlone => new(Ue4ssOwner.ByHand, null, null, Ue4ssProblem.BothLayouts) { Files = ["ReadyOrNot/Binaries/Win64/UE4SS.dll", "ReadyOrNot/Binaries/Win64/Mods/", "ReadyOrNot/Binaries/Win64/ue4ss/"] },
            _ => Ue4ssState.None,
        };
        if (kind == DemoUe4ss.Ready)
            _stored.Add(new StoredPlayerFiles("QuietDoors", @"C:\Users\Player\AppData\Local\Mirrorgun\deploy\player-files\QuietDoors", ["Scripts/config.lua", "state.txt"], 5_200));
    }

    private Ue4ssStatus Ue4ssStatusOf(Profile profile) => new(
        _handMade != Ue4ssState.None ? _handMade
            : _inGame.Values.Any(p => p.ModId == IModStore.LoaderId) ? new Ue4ssState(Ue4ssOwner.Managed, Ue4ssLayout.New, "4.0.0", Ue4ssProblem.None) { BpModLoader = BpModLoaderState.On }
            : Ue4ssState.None,
        _loader, profile.Enabled.Count(id => _mods.TryGetValue(id, out var mod) && mod.Ue4ss is not null));

    private ModBlock? BlockOf(ModPackage mod)
    {
        if (mod.Ue4ss is not { } info) return null;
        if (info.NeedsReimport) return new(BlockReason.ReimportNeeded, Tr("这个 mod 的脚本部分当时没有入库，所以整个 mod 都没有装进游戏。请找到原来的压缩包，重新导入一次。"));
        if (_handMade.Problem != Ue4ssProblem.None)
            return new(BlockReason.Ue4ssBroken, Tr("游戏里有两套 UE4SS，新旧位置各一套，不知道哪一套会生效，所以整个 mod 都没有装进游戏。"));
        if (_handMade == Ue4ssState.None && _loader is null)
            return new(BlockReason.Ue4ssMissing, Trf($"这个 mod 需要 UE4SS，现在还没有，所以整个 mod 都没有装进游戏。点“下载 UE4SS”就会自动装好；也可以自己下载 {ViewModels.BlockInfo.DownloadName}，不用解压，直接拖进来。"));
        if (info.NeedsBpModLoader && _handMade != Ue4ssState.None && _handMade.BpModLoader == BpModLoaderState.Missing)
            return new(BlockReason.BpModLoaderMissing, Trf($"游戏里的 UE4SS 不完整，缺少 BPModLoaderMod，所以整个 mod 都没有装进游戏。请下载 {ViewModels.BlockInfo.DownloadName}，用里面的文件补全。"));
        return _folderTaken && info.Folders.Contains(TakenFolder)
            ? new(BlockReason.Conflict, Trf($"和“{Tr("安静开门")}”有同名的脚本文件夹 {TakenFolder}，内容不同，不能一起用。“{Tr("安静开门")}”的优先级更高，所以这个 mod 整个没有装进游戏。想用这个 mod，就停用“{Tr("安静开门")}”，或者把这个 mod 的优先级调到它上面。")) : null;
    }

    private IEnumerable<Placed> LoaderFiles(Profile profile)
    {
        if (_loader is null || _handMade != Ue4ssState.None) return [];
        var needed = profile.Enabled.Any(id => _mods.TryGetValue(id, out var mod) && mod.Ue4ss is not null && BlockOf(mod) is null);
        return needed ? _loader.Files.Select(f => new Placed(_loader.Id, "UE4SS", f.Target!, f.Kind, f.Size)) : [];
    }

    public Task TakeOverUe4ssAsync(IProgress<OperationProgress>? progress, CancellationToken ct) => WorkAsync(Tr("正在移走原来的 UE4SS"), progress, ct, () =>
    {
        if (_loader is null) throw new ManagerException(Tr("mod 库里还没有 UE4SS。没有改动任何文件。"));
        SetAside(_handMade.Files);
        _handMade = Ue4ssState.None;
    });

    private void SetAside(IReadOnlyList<string> files) =>
        _setAside.Add(new SetAsideEntry($"demo-{_setAside.Count + 1}", DateTimeOffset.Now, files, 24L * 1024 * 1024, @"D:\Mirrorgun\Library\set-aside\demo"));

    public Task<ToolRelease> FindUe4ssAsync(CancellationToken ct, bool online = false) => Task.FromResult(new ToolRelease("UE4SS", Ue4ssPaths.KnownReleases[0].Version, Ue4ssPaths.KnownFileName, Ue4ssPaths.KnownFileUrl, string.Empty, 0, IsKnown: true));

    public async Task<ModPackage> DownloadUe4ssAsync(ToolRelease release, IProgress<OperationProgress>? progress, CancellationToken ct)
    {
        if (_options.Offline) throw new ManagerException(Trf($"现在连不上 GitHub，UE4SS 没有下载成功，什么都没有改动。可以再试一次，或者自己下载 {Ue4ssPaths.DownloadName}，不用解压，直接拖进来。"));
        await WorkAsync(Trf($"正在下载 {"UE4SS"}…"), progress, ct, () => _loader = DemoData.Loader("4.0.0"));
        return _loader!;
    }

    public Task RemoveUe4ssAsync() => RunAsync(_options.QuickDelay, default, () => _loader = null);

    public Task DeletePlayerFilesAsync(string folder, CancellationToken ct) => RunAsync(_options.QuickDelay, ct, () => _stored.RemoveAll(s => s.Folder == folder));

    /// <summary>"UE4SS_v4.0.0.zip" is UE4SS itself; a name with "脚本" or "script" is a script mod that brings its own.</summary>
    private PackageAnalysis? AnalyzeScripts(string fileName, string name)
    {
        var loader = DemoData.Loader(fileName.Contains("3.0.1") ? "3.0.1" : "4.0.0");
        var bundled = new BundledLoader(Ue4ssLayout.New, loader.Version, true, loader.Files.Select(f => new PlannedFile(f.LibraryPath, f.Size, f.Kind, f.Target)).ToList());
        var source = new ModSource(fileName, null, null, null, null);
        var core = bundled.Files.Select(f => f with { Target = null }).ToList();
        if (fileName.StartsWith("UE4SS", StringComparison.OrdinalIgnoreCase))
            return new PackageAnalysis("UE4SS", loader.Version, source, core, [], [], []) { Loader = bundled, IsLoaderOnly = true };
        if (!name.Contains("脚本") && !name.Contains("script", StringComparison.OrdinalIgnoreCase)) return null; // zh only
        var scripts = DemoData.Script($"Demo{++_imports}", ("Scripts/main.lua", 20), ("Scripts/config.lua", 2), ("enabled.txt", 0));
        return new PackageAnalysis(name, null, source, [.. scripts.Select(f => new PlannedFile(f.LibraryPath, f.Size, f.Kind, f.Target)), .. core], [], [], []) { Loader = bundled };
    }

    private bool KeepLoader(IImportSession session, ImportChoices choices)
    {
        if (session.Analysis.Loader is not { } bundled || !(session.Analysis.IsLoaderOnly || (choices.UseBundledLoader && session.CanUseBundledLoader))) return false;
        _loader = DemoData.Loader(bundled.Version);
        return true;
    }
}
