using RonMods.Contracts;

namespace RonMods.App.Demo;

/// <summary>ronbank or ReShade: what is there of it.</summary>
public enum DemoTool
{
    /// <summary>There is no mod that needs it.</summary>
    NotNeeded,
    /// <summary>Mods that need it are enabled, but it is nowhere.</summary>
    Missing,
    /// <summary>In the library; goes into the game with the next apply.</summary>
    Ready,
    /// <summary>Our copy is in the game.</summary>
    Installed,
    /// <summary>The player put it in by hand.</summary>
    ByHand,
    /// <summary>Another tool has the place of its dll.</summary>
    OtherTool,
}

// Sounds that need ronbank, and one mod as a zip, made up like the rest.
public sealed partial class DemoManager
{
    private ModPackage? _bankLoader;

    private void InitializeRonbank()
    {
        if (_options.Ronbank is DemoTool.Ready or DemoTool.Installed) _bankLoader = DemoData.BankLoader("0.1.0");
    }

    private RonbankStatus RonbankStatusOf(Profile profile) => new(_options.Ronbank switch
    {
        DemoTool.ByHand => RonbankFound.ByHand,
        DemoTool.OtherTool => RonbankFound.OtherTool,
        _ => _inGame.Values.Any(p => p.Kind == FileKind.BankLoader) ? RonbankFound.Managed : RonbankFound.None,
    }, _bankLoader, CountNeedingRonbank(profile));

    private int CountNeedingRonbank(Profile profile) => profile.Enabled.Count(id => _mods.TryGetValue(id, out var mod) && mod.NeedsRonbank);

    private IEnumerable<Placed> BankLoaderFiles(Profile profile) =>
        _bankLoader is null || _options.Ronbank is DemoTool.ByHand or DemoTool.OtherTool || CountNeedingRonbank(profile) == 0 ? []
            : _bankLoader.Files.Select(f => new Placed(_bankLoader.Id, "ronbank", f.Target!, f.Kind, f.Size));

    public Task<ToolRelease> FindRonbankAsync(CancellationToken ct, bool online = false) => Task.FromResult(new ToolRelease("ronbank", RonbankPaths.KnownReleases[0].Version, RonbankPaths.KnownFileName, RonbankPaths.KnownFileUrl, string.Empty, 0, IsKnown: true));

    public async Task<ModPackage> DownloadRonbankAsync(ToolRelease release, IProgress<OperationProgress>? progress, CancellationToken ct)
    {
        if (_options.Offline) throw new ManagerException(Trf($"现在连不上 GitHub，ronbank 没有下载成功，什么都没有改动。可以再试一次，或者自己下载 {RonbankPaths.DownloadName}，不用解压，直接拖进来。"));
        await WorkAsync(Trf($"正在下载 {"ronbank"}…"), progress, ct, () => _bankLoader = DemoData.BankLoader("0.1.0"));
        return _bankLoader!;
    }

    public Task RemoveRonbankAsync() => RunAsync(_options.QuickDelay, default, () => _bankLoader = null);

    /// <summary>"ronbank-loader-0.1.0.zip" is the known release; with any other number in its name it is one nobody looked at.</summary>
    private Session? BeginRonbank(IReadOnlyList<string> paths, string fileName)
    {
        if (!fileName.StartsWith("ronbank", StringComparison.OrdinalIgnoreCase)) return null;
        var check = new RonbankCheck(RonbankPaths.KnownReleases.Select(r => r.Version).FirstOrDefault(fileName.Contains));
        var files = DemoData.BankLoader(check.Version).Files.Select(f => new PlannedFile("Core/" + f.Target!.RelativePath, f.Size, f.Kind, f.Target)).ToList();
        var analysis = new PackageAnalysis("ronbank", check.Version, new ModSource(fileName, null, null, null, null), files.Select(f => f with { Target = null }).ToList(), [], [], [])
        {
            BankLoader = new BundledBankLoader(files),
            IsBankLoaderOnly = true,
        };
        return new Session(paths, analysis, null) { Ronbank = check, CurrentBankLoader = _bankLoader };
    }

    private ModPackage KeepBankLoader(IImportSession session, ImportChoices choices) => session.Ronbank is { IsKnown: true } || choices.TrustBankLoader
        ? _bankLoader = DemoData.BankLoader(session.Ronbank?.Version)
        : throw new ManagerException(Tr("没有核对过这个版本的 ronbank，也没有勾选信任它，所以没有保存。Mod 库没有改动。"));

    public ModExportPlan PlanModExport(Guid modId)
    {
        if (!_mods.TryGetValue(modId, out var mod)) throw new ManagerException(Tr("这个 Mod 已经不在列表里。"));
        var files = mod.InstallFiles.ToList();
        if (files.Count == 0) throw new ManagerException(Trf($"“{mod.Name}”在 Mod 库里没有可以导出的文件，要先重新导入。"));
        var languages = files.Select(f => f.Language?.Language).OfType<string>().Distinct().ToList();
        return new ModExportPlan(Path.ChangeExtension(mod.Source.OriginalFileName ?? mod.FolderName, ".zip"), files.Sum(f => f.Size), languages.Count > 1 ? languages : [],
            // As if the Chinese voices were the ones in use; a mod that is off has none.
            languages.Count > 1 && Active.Enabled.Contains(modId) ? languages[0] : null, mod.Source.IsPatch == true, mod.Ue4ss is not null, mod.NeedsRonbank,
            mod.Files.Any(f => !f.Selected)) { NeedsReShade = mod.NeedsReShade, Whole = new WholeMod(mod.Files.Count, mod.Files.Sum(f => f.Size), 0) };
    }

    public Task ExportModAsync(Guid modId, string? language, string destination, IProgress<OperationProgress>? progress, CancellationToken ct) =>
        WorkAsync(Tr("正在写入 zip"), progress, ct, () => { });

    public Task ExportWholeModAsync(Guid modId, string destination, IProgress<OperationProgress>? progress, CancellationToken ct) =>
        WorkAsync(Tr("正在写入 zip"), progress, ct, () => { });
}
