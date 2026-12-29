using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using RonMods.Contracts;

namespace RonMods.Manager;

/// <summary>ReShade itself; its presets and shaders are in ModManager.Shaders.cs.</summary>
public sealed partial class ModManager
{
    private const string ReShadeName = "ReShade";
    private static readonly string[] ReShadeDllNames = [ReShadePaths.DllInSetup, ReShadePaths.DllName, "d3d11.dll", "d3d12.dll"];

    /// <summary>Replaced in tests, which cannot have a file with the hash of a real release.</summary>
    internal IReadOnlyList<ReShadeRelease> ReShadeReleases { get; init; } = ReShadePaths.KnownReleases;

    private ReShadeCheck ReShadeCheckOf(string sha256) => new(ReShadeReleases.FirstOrDefault(r => r.DllSha256 == sha256)?.Version);

    // ---- import ----

    /// <summary>The installer is a program with a zip at its end. Null when it is no such file: then it is refused like any other program.</summary>
    /// <returns>The zip with the dll, and the folder to delete afterwards.</returns>
    private (string Folder, string Zip)? UnpackSetup(string[] sources)
    {
        if (reShadeSetup is null) return null;
        if (sources.Length > 1 && sources.Any(s => Path.GetFileName(s).StartsWith("ReShade_Setup", StringComparison.OrdinalIgnoreCase) && IsExe(s)))
            throw new ManagerException(Tr("ReShade 的安装程序要单独导入，这次什么都没有导入。请先只选它一个，再导入其余的文件。"));
        if (sources is not [var setup] || !IsExe(setup) || !File.Exists(setup)) return null;
        var folder = TemporaryFolder();
        string? zip = null;
        try
        {
            zip = reShadeSetup.Unpack(setup, folder);
            return zip is null ? null : (folder, zip);
        }
        finally
        {
            if (zip is null) DeleteLeftovers(folder);
        }

        static bool IsExe(string path) => path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase);
    }

    /// <returns>The 64 bit dll nearest the top; true when there is one for 32 bit only, which the game cannot load.</returns>
    private async Task<(FoundDll? Dll, bool Only32Bit)> FindReShade(string[] sources, PackageListing listing, CancellationToken ct)
    {
        var other = false;
        var found = await FindDll(sources, listing, ReShadeDllNames, ReShadePaths.MaxDllSize, path =>
        {
            if (ReadMarked(path, ReShadePaths.ContentMark, ReShadePaths.MaxDllSize) is not { } content) return null;
            if (Is64Bit(content)) return Convert.ToHexStringLower(SHA256.HashData(content));
            other = true;
            return null;
        }, ct).ConfigureAwait(false);
        return (found, found is null && other);
    }

    private static string? ReShadeHash(string path) =>
        ReadMarked(path, ReShadePaths.ContentMark, ReShadePaths.MaxDllSize) is { } content && Is64Bit(content) ? Convert.ToHexStringLower(SHA256.HashData(content)) : null;

    /// <summary>By the machine type in the header of the dll.</summary>
    private static bool Is64Bit(ReadOnlySpan<byte> dll)
    {
        if (dll.Length < 64) return false;
        var header = BinaryPrimitives.ReadInt32LittleEndian(dll[0x3C..]);
        return header > 0 && header <= dll.Length - 6 && dll.Slice(header, 4).SequenceEqual("PE\0\0"u8) && BinaryPrimitives.ReadUInt16LittleEndian(dll[(header + 4)..]) == 0x8664;
    }

    /// <summary>Only when there is nothing else to install; a mod that brings it along needs no word about it.</summary>
    private static PackageAnalysis Explain32Bit(PackageAnalysis analysis) => analysis.Issues.All(i => i.Code != IssueCode.NothingInstallable) ? analysis : analysis with
    {
        Issues = [new AnalysisIssue(IssueSeverity.Blocking, IssueCode.ContainsInjector,
            Trf($"这是 32 位的 ReShade，《严阵以待》是 64 位的游戏，用不了它。请下载 {ReShadePaths.DownloadName}，不用运行，直接拖进来。"), []), .. analysis.Issues],
    };

    private Task<ModPackage> KeepReShade(Op op, ImportSession import, BundledReShade reShade, bool trusted, ModSource source, IProgress<OperationProgress>? progress, CancellationToken ct)
    {
        if (import.ReShadeDll is not { } found || reShade.Dll.SourcePath != found.Entry)
            throw new ManagerException(Trf($"这个文件里没有找到可以用的 ReShade，Mod 库没有改动。请下载 {ReShadePaths.DownloadName}，不用运行，直接拖进来。"));
        var check = ReShadeCheckOf(found.Sha256);
        if (!check.IsKnown && !trusted)
            throw new ManagerException(Trf($"没有核对过这个版本的 ReShade，它会在游戏里运行代码，所以没有收下，Mod 库没有改动。确定要用，请单独导入它，并在导入窗口里勾选同意；也可以改用核对过的 {ReShadePaths.DownloadName}。"));
        var dll = new ModFile(found.Entry, FileKind.ReShadeCore, InstallTarget.Create(TargetRoot.Game, ReShadePaths.Dll), reShade.Dll.Size, true);
        return Keep(op, import, [dll], staging =>
        {
            // The archive may have changed since the player saw what it is.
            if (ReShadeHash(InStaging(staging, found.Entry)) != found.Sha256)
                throw new ManagerException(Tr("这次解压出来的 ReShade 和刚才检查的不一样，所以没有收下，Mod 库没有改动。请重新选择文件导入。"));
            var text = ReShadePaths.DefaultSettings.ReplaceLineEndings("\r\n");
            var settings = found.Entry[..(found.Entry.LastIndexOf('/') + 1)] + ReShadePaths.SettingsName;
            WriteGenerated(staging, settings, text);
            return store.SetReShade(staging, check.Version, source,
            [
                dll, new ModFile(settings, FileKind.ReShadeCore, InstallTarget.Create(TargetRoot.Game, ReShadePaths.Settings), Encoding.UTF8.GetByteCount(text), true) { Generated = true },
                .. AddStandard(staging, import.StandardShaders), .. AddFetched(staging, import.Packages), .. CarryPackages(staging, import.Packages),
            ]);
        }, progress, ct);
    }

    /// <summary>
    /// Puts the standard shaders beside the dll: those just downloaded, or the ones the library has, when only the dll is new.
    /// ReShade.fxh is always there: this program brings it along.
    /// </summary>
    private List<ModFile> AddStandard(string staging, string? downloaded)
    {
        var known = store.ReShade is { } old ? old.InstallFiles.Where(f => f.Kind == FileKind.ReShadeShader && ReShadePackages.IdOf(f) is null).ToDictionary(f => f.Target!, f => store.GetSourcePath(old, f)) : [];
        var result = new List<ModFile>();
        foreach (var file in ReShadePaths.StandardFiles)
        {
            var place = $"{HealthCheck.NameOf(ReShadePaths.ShaderRoot)}/{file.Path}";
            var target = InstallTarget.Create(TargetRoot.Game, $"{ReShadePaths.ShaderRoot}/{file.Path}");
            var from = downloaded is not null ? InStaging(downloaded, file.Path) : known.GetValueOrDefault(target);
            var isMain = HealthCheck.NameOf(file.Path) == ReShadePaths.StandardMainFile;
            var isThere = from is not null && IsStandard(from, file);
            if (!isThere && !isMain) continue;
            var to = InStaging(staging, place);
            Directory.CreateDirectory(Path.GetDirectoryName(to)!);
            if (isThere) File.Copy(from!, to, overwrite: true);
            else
            {
                using var own = typeof(ModManager).Assembly.GetManifestResourceStream(ReShadePaths.StandardMainFile)!;
                using var copy = File.Create(to);
                own.CopyTo(copy);
            }
            result.Add(new ModFile(place, FileKind.ReShadeShader, target, new FileInfo(to).Length, true));
        }
        return result;
    }

    /// <summary>Replaced in tests, which cannot have the real files.</summary>
    internal Func<string, ReShadeStandardFile, bool> IsStandard { get; init; } = (path, file) =>
        new FileInfo(path) is { Exists: true } info && info.Length == file.Size && Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(path))) == file.Sha256;

    public async Task<ModPackage> DownloadReShadeAsync(IProgress<OperationProgress>? progress, CancellationToken ct)
    {
        (string? Folder, ManagerException? Problem) standard = default;
        // Whoever asks for ReShade wants to see the effects.
        var wanted = RequireState().ReShade.Fetchable;
        var packages = (Fetched: new List<FetchedPackage>(), Failed: new List<(string, string)>());
        var kept = await Download(Tr("下载 ReShade"), ReShadePaths.DownloadName, reShadeSetup is null ? null : async (folder, report, stop) =>
        {
            // From another site. ReShade is of use without them too, so both are not lost together.
            try { standard.Folder = await reShadeSetup.FetchStandardAsync(folder, report, stop).ConfigureAwait(false); }
            catch (ManagerException e) { standard.Problem = e; }
            var setup = await reShadeSetup.FetchAsync(folder, report, stop).ConfigureAwait(false);
            packages = await FetchPackages(reShadeSetup, wanted, folder, report, stop).ConfigureAwait(false);
            return setup;
        }, session =>
        {
            // The file was checked, so it is ReShade. Only taking it out of the zip can have failed.
            if (!session.Analysis.IsReShadeOnly)
                throw new ManagerException(Tr("ReShade 已经下载，但取出来的 dll 读不到，可能被杀毒软件拦下了，Mod 库没有改动。请在杀毒软件里允许它，再下载一次。"));
            (session.StandardShaders, session.Packages) = (standard.Folder, packages.Fetched);
        }, progress, ct).ConfigureAwait(false);
        if (standard.Problem is { } problem && kept.InstallFiles.Count(f => f.Kind == FileKind.ReShadeShader && ReShadePackages.IdOf(f) is null) < ReShadePaths.StandardFiles.Count)
            throw new ManagerException(Language.Append(problem.Message, Tr("ReShade 本身已经存进 Mod 库，大部分效果能用，但公共着色器没有下全，有些效果不会出现。请再点一次“下载 ReShade”。")), problem);
        if (packages.Failed.Count > 0) throw NotAll(packages.Failed, someKept: true);
        return kept;
    }

    public Task RemoveReShadeAsync() => Enqueue(Tr("移除 ReShade"), op =>
    {
        RequireLibrary();
        if (store.ReShade is null) return;
        op.Mutated = true;
        store.RemoveReShade();
    });

    // ---- what goes into the game ----

    /// <summary>As ronbank: only when the place is free, and no reason to hold back a mod.</summary>
    private void AddReShade(List<DesiredFile> files, ModPackage[] free, EnvironmentReport? found, bool libraryThere, IReadOnlySet<InstallTarget> managed)
    {
        if (found is null or { ReShade: ReShadeFound.OtherTool } || !free.Any(m => m.NeedsReShade) || UsableReShade(libraryThere) is not { } core) return;
        // A ReShade put in by hand has its own dll and settings, and usually the standard shaders, but the player may not have ticked the right packages.
        if (found.ReShade == ReShadeFound.ByHand)
        {
            AddPackages(files, core, found.ForeignShaders, target => !managed.Contains(target) && File.Exists(_game!.Resolve(target)));
            return;
        }
        // A mod's own file wins, as if the player had unpacked the mod over ReShade. An effect is known by its file name only, see OneOfEachEffect.
        var places = files.Select(f => f.Target).ToHashSet();
        var effects = files.Where(IsEffect).Select(f => HealthCheck.NameOf(f.Target.RelativePath)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        files.AddRange(FilesOf(core, ReShadeName, FileKind.ReShadeShader).Where(f => ReShadePaths.FitsStandard(f.Target) && !places.Contains(f.Target) && !(IsEffect(f) && effects.Contains(HealthCheck.NameOf(f.Target.RelativePath)))).ToArray());
        files.AddRange(FilesOf(core, ReShadeName, FileKind.ReShadeCore));
        AddPackages(files, core, found.ForeignShaders, _ => false);
    }

    private ReShadeStatus ReShadeNow(ReShadeFound found, int neededBy, Wanted? wanted, bool libraryThere) =>
        new(found, UsableReShade(libraryThere), neededBy, wanted is null ? null : PresetOf(wanted));

    /// <summary>File name of the first preset of the mod with the highest priority that has one.</summary>
    private static string? PresetOf(Wanted wanted)
    {
        var presets = wanted.Plan.Files.Where(f => f.Kind == FileKind.ReShadePreset).ToArray();
        // In load order: the last one has the highest priority.
        return presets.Length == 0 ? null : presets.Where(f => f.ModId == presets[^1].ModId).Select(f => Path.GetFileName(f.Target.RelativePath)).Min(StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>Whether ours is there and set up; another preset would be chosen by applying then, even when there is nothing to copy.</summary>
    private static DeploymentPreview WithNextPreset(DeploymentPreview preview, IDeploymentEngine engine, Wanted wanted) =>
        wanted.ReShade == ReShadeFound.Managed && wanted.Files.Any(f => f.Kind == FileKind.ReShadeCore) && PresetOf(wanted) is { } preset && engine.WouldChooseReShadePreset(preset)
            ? preview with { NextPreset = preset } : preview;

    /// <summary>The mods are in the game by now, so whatever goes wrong here is only a notice.</summary>
    /// <returns>True when the preset is the current one now.</returns>
    private static bool ChoosePreset(Op op, IDeploymentEngine engine, Wanted wanted, bool newPresets)
    {
        if (PresetOf(wanted) is not { } preset) return false;
        if (wanted.Files.Any(f => f.Kind == FileKind.ReShadeCore))
        {
            if (engine.ChooseReShadePreset(preset) is not { } warning) return true;
            op.Notices.Add(warning);
        }
        else if (newPresets && wanted.ReShade == ReShadeFound.ByHand)
            op.Notices.Add(Trf($"预设已经放进游戏的 {ReShadePaths.PresetsName} 文件夹。游戏里的 ReShade 不是管理器装的，管理器不会改它的设置，请进游戏按 Home 键，自己选这个预设。"));
        return false;
    }

    private void AddReShadeNotices(List<string> notices, ReShadeStatus reShade, Wanted? wanted, DeploymentPreview? preview)
    {
        if (reShade.NeededBy == 0) return;
        if (reShade.IsBlocked)
            notices.Add(Tr("游戏 Win64 文件夹里的 dxgi.dll 是别的工具的，或者读不出来。ReShade 也要用这个位置，管理器不会覆盖它，所以画面预设不会生效。想用这些预设，请先停用或卸载那个工具，再点“刷新”。"));
        if (reShade.Core is null && store.ReShade is not null && reShade.Game is ReShadeFound.None or ReShadeFound.Managed)
            notices.Add(Trf($"Mod 库里的 ReShade 少了文件，或者和导入时不一样了（可能是杀毒软件动过），所以不能再用它。没有 ReShade，画面预设不会生效。请重新下载 {ReShadePaths.DownloadName}，不用运行，直接拖进来；如果又少了，请在杀毒软件里允许它。")
                + (reShade.Game == ReShadeFound.Managed ? Tr("在那之前点“应用”，游戏里的那份也会取出来。") : string.Empty));
        if (wanted?.TooLong.GetValueOrDefault(IModStore.ReShadeId) is { } tooLong)
            notices.Add(Trf($"ReShade 放不进这个游戏文件夹，所以没有安装，画面预设不会生效。{tooLong}"));
        if (wanted?.Unreadable.GetValueOrDefault(IModStore.ReShadeId) is { } unreadable)
            notices.Add(Trf($"ReShade 有文件读不了，所以这次没有安装，画面预设可能不会生效。{unreadable}"));
        if (GoneFromGame(wanted, preview, IModStore.ReShadeId).Length > 0)
            notices.Add(Tr("游戏里 ReShade 的 dxgi.dll 不见了，可能被杀毒软件隔离了，画面预设现在不会生效。点“应用”会重新放回去；如果又不见了，请在杀毒软件里允许它。"));
    }
}
