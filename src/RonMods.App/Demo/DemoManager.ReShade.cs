using RonMods.Contracts;

namespace RonMods.App.Demo;

// Presets that need ReShade, made up like the rest.
public sealed partial class DemoManager
{
    private ModPackage? _reShade;
    /// <summary>The one ReShade.ini names.</summary>
    private string? _chosenPreset;

    private static string KnownReShade => ReShadePaths.KnownReleases[0].Version;

    private void InitializeReShade()
    {
        if (_options.ReShade is DemoTool.Ready or DemoTool.Installed) _reShade = DemoData.ReShade(KnownReShade);
    }

    private ReShadeStatus ReShadeStatusOf(Profile profile) => new(_options.ReShade switch
    {
        DemoTool.ByHand => ReShadeFound.ByHand,
        DemoTool.OtherTool => ReShadeFound.OtherTool,
        _ => _inGame.Values.Any(p => p.Kind == FileKind.ReShadeCore) ? ReShadeFound.Managed : ReShadeFound.None,
    }, _reShade, EnabledPictures(profile).Count(), TopPreset(profile))
    {
        Fetchable = _options.ReShade == DemoTool.OtherTool ? [] : ReShadePackages.For(EnabledPictures(profile).SelectMany(m => FetchableOf(MissingShadersOf(m, profile)))),
    };

    private string? TopPreset(Profile profile) => EnabledPictures(profile).Reverse()
        .Select(m => m.InstallFiles.Where(f => f.Kind == FileKind.ReShadePreset).Select(f => Path.GetFileName(f.Target!.RelativePath)).Order(StringComparer.OrdinalIgnoreCase).FirstOrDefault())
        .FirstOrDefault(name => name is not null);

    /// <summary>Null when our ReShade is not used: then nothing is chosen.</summary>
    private string? PresetToUse(Profile profile) => ReShadeFiles(profile).Any() ? TopPreset(profile) : null;

    /// <summary>In load order.</summary>
    private IEnumerable<ModPackage> EnabledPictures(Profile profile) =>
        profile.Order.Where(profile.Enabled.Contains).Select(id => _mods.GetValueOrDefault(id)).OfType<ModPackage>().Where(m => m.NeedsReShade);

    private IEnumerable<Placed> ReShadeFiles(Profile profile) =>
        _reShade is null || _options.ReShade is DemoTool.ByHand or DemoTool.OtherTool || !EnabledPictures(profile).Any() ? []
            : _reShade.Files.Select(f => new Placed(_reShade.Id, "ReShade", f.Target!, f.Kind, f.Size));

    private IReadOnlyList<string> MissingShadersOf(ModPackage mod, Profile profile) =>
        mod.FolderName == DemoData.PresetWithGaps && profile.Enabled.Contains(mod.Id) ? DemoData.MissingShaders.Where(n => ReShadePackages.Of(n) is not { } p || !ReShadePackages.In(_reShade).Contains(p.Id)).ToArray() : [];

    private static IReadOnlyList<string> FetchableOf(IReadOnlyList<string> missing) => missing.Where(n => ReShadePackages.Of(n) is not null).ToArray();

    public Task DownloadShadersAsync(IProgress<OperationProgress>? progress, CancellationToken ct) => _reShade is null ? DownloadReShadeAsync(progress, ct)
        : _options.Offline ? throw new ManagerException(Tr("现在连不上 GitHub，着色器没有下载成功。可以再点一次。"))
        : WorkAsync(Tr("正在下载着色器…"), progress, ct, AddPackages);

    private void AddPackages() => _reShade = _reShade! with
    {
        Files = [.. _reShade.Files, .. ReShadePackages.For(DemoData.MissingShaders).Where(p => !ReShadePackages.In(_reShade).Contains(p.Id)).SelectMany(p => p.Files.Select(f =>
            new ModFile($"{ReShadePackages.FolderName}/{p.Id}/{f.Path}", FileKind.ReShadeShader, DemoData.Target(TargetRoot.Game, $"{ReShadePaths.ShaderRoot}/{f.Path}"), f.Size, true)))],
    };

    public async Task<ModPackage> DownloadReShadeAsync(IProgress<OperationProgress>? progress, CancellationToken ct)
    {
        if (_options.Offline) throw new ManagerException(Trf($"现在连不上 reshade.me，ReShade 没有下载成功，什么都没有改动。可以再试一次，或者自己下载 {ReShadePaths.DownloadName}，不用运行，直接拖进来。"));
        await WorkAsync(Trf($"正在下载 {"ReShade"}…"), progress, ct, () => { _reShade = DemoData.ReShade(KnownReShade); if (_mods.Values.Any(m => m.FolderName == DemoData.PresetWithGaps)) AddPackages(); });
        return _reShade!;
    }

    public Task RemoveReShadeAsync() => RunAsync(_options.QuickDelay, default, () => _reShade = null);

    /// <summary>The installer with the known version in its name is the known release; any other is one nobody looked at.</summary>
    private Session? BeginReShade(IReadOnlyList<string> paths, string fileName)
    {
        if (!fileName.StartsWith("ReShade_Setup_", StringComparison.OrdinalIgnoreCase)) return null;
        var check = new ReShadeCheck(ReShadePaths.KnownReleases.Select(r => r.Version).FirstOrDefault(v => fileName.Contains(v) && !fileName.Contains("Addon", StringComparison.OrdinalIgnoreCase)));
        var dll = new PlannedFile(ReShadePaths.DllInSetup, 5_395_736, FileKind.ReShadeCore, DemoData.Target(TargetRoot.Game, ReShadePaths.Dll));
        var analysis = new PackageAnalysis("ReShade", check.Version, new ModSource(fileName, null, null, null, null), [dll with { Target = null }], [], [], [])
        {
            ReShade = new BundledReShade(dll),
            IsReShadeOnly = true,
        };
        return new Session(paths, analysis, null) { ReShade = check, CurrentReShade = _reShade };
    }

    private ModPackage KeepReShade(IImportSession session, ImportChoices choices) => session.ReShade is { IsKnown: true } || choices.TrustReShade
        ? _reShade = DemoData.ReShade(session.ReShade?.Version)
        : throw new ManagerException(Tr("没有核对过这个版本的 ReShade，也没有勾选信任它，所以没有保存。mod 库没有改动。"));
}
