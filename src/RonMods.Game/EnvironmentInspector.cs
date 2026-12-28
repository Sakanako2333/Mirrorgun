using RonMods.Contracts;

namespace RonMods.Game;

/// <summary>
/// Looks at what else lives in and around the game folder. It lists folders and reads a few small files: nothing
/// is created, changed, opened for writing or deleted, and a folder that is missing or may not be read never makes it fail.
/// </summary>
public sealed class EnvironmentInspector : IEnvironmentInspector
{
    private readonly HostSystem _host;

    public EnvironmentInspector()
        : this(HostSystem.Current)
    {
    }

    internal EnvironmentInspector(HostSystem host) => _host = host;

    public EnvironmentReport Inspect(GameInstall game, string libraryRoot, AppSettings settings, IReadOnlySet<InstallTarget> managed)
    {
        ArgumentNullException.ThrowIfNull(game);
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(managed);
        return new Inspection(_host, game, managed).Run(libraryRoot, settings);
    }

    private sealed class Inspection(HostSystem host, GameInstall game, IReadOnlySet<InstallTarget> managed)
    {
        // The game id of Ready or Not on mod.io; its client stores downloads below %PUBLIC%\mod.io\<id>.
        private const string ModIoGameId = "3791";

        private static readonly EnumerationOptions VortexManifests = new()
        {
            MatchCasing = MatchCasing.CaseInsensitive,
            AttributesToSkip = 0,
            IgnoreInaccessible = false,
        };

        private readonly HashSet<string> _managed = managed.Select(target => target.Key).ToHashSet(StringComparer.Ordinal);

        /// <summary>Without those that come with UE4SS: we add a file to one of them although it belongs to a UE4SS put in by hand.</summary>
        private HashSet<string> OurScriptFolders() => managed
            .Where(target => Ue4ssPaths.ModFolder(target) is { } folder && !Ue4ssPaths.BundledFolders.Contains(folder))
            .Select(target => target.RelativePath[..^(Ue4ssPaths.PathInModFolder(target)!.Length + 1)])
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        private readonly List<EnvironmentFinding> _findings = [];
        private readonly List<string> _foreignPaks = [];
        private readonly List<string> _unreadable = [];
        private readonly List<string> _vortexManifests = [];
        private readonly List<string> _modIoFolders = [];
        private int _modIoPaks;
        private Ue4ssState _ue4ss = Ue4ssState.None;
        private RonbankFound _ronbank;
        private ReShadeFound _reShade;
        private IReadOnlySet<string> _foreignShaders = new HashSet<string>();

        public EnvironmentReport Run(string? libraryRoot, AppSettings settings)
        {
            var hasGame = Path.IsPathFullyQualified(game.RootPath ?? string.Empty) && Directory.Exists(game.RootPath);
            var hasLocal = Path.IsPathFullyQualified(game.LocalAppDataPath ?? string.Empty) && Directory.Exists(game.LocalAppDataPath);

            if (hasGame)
            {
                InspectPaks();
                InspectVoiceFolder();
                InspectUe4ss();
                _ronbank = RonbankLook.At(GamePath(RonbankPaths.Dll), IsManaged(TargetRoot.Game, RonbankPaths.Dll));
                _reShade = ReShadeLook.At(GamePath, IsManaged(TargetRoot.Game, ReShadePaths.Dll));
                _foreignShaders = ReShadeLook.ForeignShaders(GamePath(ReShadePaths.ShaderRoot), path => IsManaged(TargetRoot.Game, path));
            }
            else
            {
                Add(EnvironmentFindingKind.MissingFolder, IssueSeverity.Blocking,
                    Trf($"找不到游戏文件夹：{game.RootPath}。游戏可能被移动或卸载了，或者它所在的硬盘没有接上。请接好硬盘后刷新，或者重新选择游戏文件夹。"),
                    [game.RootPath ?? string.Empty]);
            }

            InspectModIoOutsideTheGame(hasLocal);
            ReportModIo();
            InspectVortex(hasGame, hasLocal, settings.VortexCompatibility);
            ReportLibraryDrive(libraryRoot, settings);
            ReportGameUpdate(settings);
            ReportUnreadable();

            return new EnvironmentReport(_findings.OrderByDescending(finding => finding.Severity).ToArray(), _foreignPaks.ToArray())
            {
                Ue4ss = _ue4ss, Ronbank = _ronbank, ReShade = _reShade, ForeignShaders = _foreignShaders,
            };
        }

        private void InspectPaks()
        {
            var paks = GamePath(GameFolders.Paks);
            if (!Directory.Exists(paks))
            {
                Add(EnvironmentFindingKind.MissingFolder, IssueSeverity.Blocking,
                    Tr(@"游戏文件夹里没有 ReadyOrNot\Content\Paks，游戏文件可能不完整，也可能选错了文件夹。请在 Steam 里对游戏做一次“验证游戏文件的完整性”，或者重新选择游戏文件夹。"),
                    [paks]);
                return;
            }

            var files = Scan(paks);
            var ioStoreNames = files.Where(file => GameFiles.IsIoStoreContainer(file.Name))
                .Select(file => WithoutExtension(file.RelativePath))
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            var gameIoStore = new List<string>();
            var foreign = new List<string>();
            var foreignWithIoStore = 0;
            foreach (var file in files)
            {
                if (file.IsTopLevel && GameFiles.HasStockName(file.Name))
                {
                    if (GameFiles.IsIoStoreContainer(file.Name)) gameIoStore.Add(file.FullPath);
                    continue;
                }

                if (!GameFiles.IsPak(file.Name)) continue;
                var relative = GameFolders.Paks + "/" + file.RelativePath;
                if (IsManaged(TargetRoot.Game, relative)) continue;

                // Every pak the engine will mount besides the game's and ours, wherever below Paks it is.
                _foreignPaks.Add(relative);
                if (GameFiles.IsModIoFolder(file.TopFolder))
                {
                    NoteModIoPak(Path.Combine(paks, file.TopFolder!));
                    continue;
                }

                foreign.Add(file.FullPath);
                if (ioStoreNames.Contains(WithoutExtension(file.RelativePath))) foreignWithIoStore++;
            }

            if (gameIoStore.Count > 0)
            {
                Add(EnvironmentFindingKind.IoStoreGame, IssueSeverity.Warning,
                    Tr("游戏本体的 Paks 文件夹里有 .utoc / .ucas 文件，说明这个版本的游戏换了一种资源打包格式（IoStore）。"
                    + "普通的 .pak mod 在这种格式下可能不生效，本管理器也读不了这种文件，冲突检查可能不完整。"
                    + "如果 mod 没有效果，请到 mod 的发布页确认它是否支持当前的游戏版本。"),
                    gameIoStore);
            }

            if (foreign.Count > 0)
            {
                var message =
                    Trf($"游戏的 Paks 文件夹里有 {foreign.Count} 个不是本管理器安装的 mod 文件（.pak），可能是手动放进去的，或是其他工具安装的。"
                    + $"游戏会照常加载它们；平时本管理器不会改动这些文件，也没法单独停用它们，只有“还原成原版”可以把它们移出游戏文件夹。"
                    + $"想在这里统一管理的话，可以把对应的压缩包导入本管理器，再把这些文件从游戏文件夹里移走。");
                if (foreignWithIoStore > 0)
                {
                    message += Trf($"其中 {foreignWithIoStore} 个带有同名的 .utoc / .ucas 文件（另一种打包格式），本管理器读不了这种格式，没法检查它们和其他 mod 是否冲突。");
                }

                Add(EnvironmentFindingKind.ForeignPak, IssueSeverity.Info, message, foreign);
            }
        }

        private void InspectVoiceFolder()
        {
            var voiceRoot = GamePath(GameFolders.VoiceMod);
            if (!Directory.Exists(voiceRoot)) return;

            var count = 0;
            var folders = new List<string>();
            foreach (var file in Scan(voiceRoot))
            {
                if (!GameFiles.IsVoiceFile(file.Name)) continue;
                if (IsManaged(TargetRoot.Game, GameFolders.VoiceMod + "/" + file.RelativePath)) continue;
                count++;

                // A voice mod has hundreds of files; the character folders are what the user can act on.
                var folder = file.TopFolder is { } character ? Path.Combine(voiceRoot, character) : voiceRoot;
                if (!folders.Contains(folder, StringComparer.OrdinalIgnoreCase)) folders.Add(folder);
            }

            if (count == 0) return;
            Add(EnvironmentFindingKind.LooseVoiceFolder, IssueSeverity.Info,
                Trf($"VO_MOD 文件夹里有 {count} 个不是本管理器安装的语音文件，分布在 {folders.Count} 个文件夹里。"
                + $"游戏会照常使用它们，本管理器不会改动。"
                + $"之后启用的语音 mod 如果带有同名文件，原来的文件会先被备份，停用那个 mod 后再放回去。"),
                folders);
        }

        private void InspectUe4ss()
        {
            var look = Ue4ssLook.At(game.RootPath, path => IsManaged(TargetRoot.Game, path), OurScriptFolders());
            _unreadable.AddRange(look.Unreadable);
            _ue4ss = look.State;
            if (_ue4ss.Owner is Ue4ssOwner.None or Ue4ssOwner.Managed) return;

            // UE4SS is loaded through this proxy DLL. Without it leftover UE4SS files do nothing, and a proxy of another
            // tool is none of our business: both matter only to script mods, whose rows get the reason from the state.
            if (look.Proxy is null || _ue4ss.Problem == Ue4ssProblem.ProxyOfOtherTool) return;

            var name = _ue4ss.Version is { } version ? $"UE4SS {version}" : "UE4SS";
            var source = _ue4ss.Owner == Ue4ssOwner.Vortex ? Tr("由 Vortex 安装") : Tr("不是本管理器安装的");
            const string newMods = @"ReadyOrNot\Binaries\Win64\ue4ss\Mods";
            const string oldMods = @"ReadyOrNot\Binaries\Win64\Mods";
            var place = _ue4ss.Layout switch
            {
                Ue4ssLayout.New => Trf($"，它的 mod 放在 {newMods}"),
                Ue4ssLayout.Old => Trf($"，它是旧版的目录结构，mod 放在 {oldMods}"),
                _ => string.Empty,
            };
            var message = Trf($"游戏里装了 {name}（脚本类 mod 需要的加载器），{source}{place}。");
            if (_ue4ss.Usable)
            {
                message += Tr("需要 UE4SS 的 mod 会直接使用它，本管理器不会改动它原有的文件。"
                    + "游戏更新后如果一启动就崩溃，可以先把 Win64 文件夹里的 dwmapi.dll 暂时移到别处再试，用来判断是不是 UE4SS 引起的。");
            }
            else
            {
                message += _ue4ss.Problem switch
                {
                    Ue4ssProblem.BothLayouts => Tr(@"但是新旧两种目录里各有一份（Win64\ue4ss 和 Win64），没法确定该用哪一份。"),
                    Ue4ssProblem.ProxyDoesNotFit => Tr("但是 dwmapi.dll 是旧版 3.0.1 的，它找不到放在 ue4ss 文件夹里的新版文件，所以 UE4SS 不会启动。"),
                    _ when look.Unclear => Tr("但是它的文件夹打不开，没法确认它是否完整。"),
                    _ => Trf($"但是它不完整，缺少 {string.Join(Tr("、"), look.Missing)}，可能是没有解压完整，也可能被杀毒软件隔离了。"),
                };
                message += Tr("需要 UE4SS 的 mod 会先不装进游戏，现有的文件没有改动。") + (look.Unclear, _ue4ss.Owner) switch
                {
                    (true, _) => Tr("请关掉正在使用这个文件夹的程序，或者检查访问权限，然后刷新。"),
                    (_, Ue4ssOwner.Vortex) => Tr("请先在 Vortex 里清除已部署的 mod（Purge），再回来刷新。"),
                    _ => Tr("可以让本管理器接管：现有的 UE4SS 会整套移到一边，以后可以放回，然后装上完整的一份。也可以自己重新安装 UE4SS，再回来刷新。"),
                };
            }

            Add(EnvironmentFindingKind.Ue4ssInstalled, IssueSeverity.Info, message, look.Paths());
        }

        private void InspectModIoOutsideTheGame(bool hasLocal)
        {
            if (host.PublicFolder is { } publicFolder)
            {
                var folder = Path.Combine(publicFolder, "mod.io", ModIoGameId);
                if (Directory.Exists(folder))
                {
                    foreach (var file in Scan(folder))
                    {
                        if (GameFiles.IsPak(file.Name)) NoteModIoPak(folder);
                    }
                }
            }

            // The engine mounts every pak in Saved\Paks as well; this is one of the places mod.io is said to use.
            const string savedPaks = "Saved/Paks";
            if (hasLocal && Directory.Exists(LocalPath(savedPaks)))
            {
                foreach (var file in Scan(LocalPath(savedPaks)))
                {
                    if (GameFiles.IsPak(file.Name) && !IsManaged(TargetRoot.LocalAppData, savedPaks + "/" + file.RelativePath))
                        NoteModIoPak(LocalPath(savedPaks));
                }
            }
        }

        private void NoteModIoPak(string folder)
        {
            _modIoPaks++;
            if (!_modIoFolders.Contains(folder, StringComparer.OrdinalIgnoreCase)) _modIoFolders.Add(folder);
        }

        private void ReportModIo()
        {
            if (_modIoPaks == 0) return;
            Add(EnvironmentFindingKind.ModIoFolder, IssueSeverity.Info,
                Trf($"发现 {_modIoPaks} 个可能是通过游戏内置的 mod 功能（mod.io）下载的 mod 文件。"
                + $"这类 mod 请在游戏里的 mod 菜单中订阅或取消，本管理器不会改动它们。"
                + $"同一个 mod 不要在两边都装，否则游戏会加载两份，可能出问题。"),
                _modIoFolders);
        }

        private void InspectVortex(bool hasGame, bool hasLocal, bool compatible)
        {
            // Vortex writes its manifest into every folder it deploys to. The ones below Paks, VO_MOD and Saved\Paks
            // were already collected while those folders were scanned.
            if (hasGame)
            {
                string[] folders =
                [
                    string.Empty, "ReadyOrNot", "ReadyOrNot/Content", GameFolders.Fmod, GameFolders.Movies, GameFolders.Binaries,
                    GameFolders.Binaries + "/Mods", GameFolders.Binaries + "/ue4ss", GameFolders.Binaries + "/ue4ss/Mods",
                ];
                foreach (var folder in folders) CollectVortexManifests(GamePath(folder));
            }

            if (hasLocal)
            {
                foreach (var folder in new[] { string.Empty, "Saved", GameFolders.SaveGames, GameFolders.Config })
                    CollectVortexManifests(LocalPath(folder));
            }

            if (_vortexManifests.Count == 0) return;
            Add(EnvironmentFindingKind.VortexManaged, compatible ? IssueSeverity.Info : IssueSeverity.Warning,
                compatible ? Tr("已启用 Vortex 兼容。请保持 Vortex 运行，并选择 Ready or Not。") :
                Tr("检测到 Vortex 部署记录。可在“更多 → 设置 → 导入”中勾选“启用 Vortex 兼容”，在主列表中查看和管理两边的模组。请先安装 Mirrorgun-Bridge.zip 扩展并重启 Vortex。启用兼容无需清除部署。若要独立部署，请先在 Vortex 中清除部署（Purge）。"),
                _vortexManifests.Distinct(StringComparer.OrdinalIgnoreCase).ToArray());
        }

        private void CollectVortexManifests(string folder)
        {
            if (!Directory.Exists(folder)) return;
            try
            {
                _vortexManifests.AddRange(Directory.GetFiles(folder, "vortex.deployment*.json", VortexManifests));
            }
            catch (Exception e) when (PathText.IsExpectedError(e))
            {
                _unreadable.Add(folder);
            }
        }

        private void ReportLibraryDrive(string? libraryRoot, AppSettings settings)
        {
            // With separate copies every file is copied anyway, whichever drive the library is on.
            if (settings.KeepSeparateCopies) return;
            if (string.IsNullOrWhiteSpace(libraryRoot) || string.IsNullOrWhiteSpace(game.RootPath)) return;
            if (Volumes.Same(libraryRoot, game.RootPath, host)) return;
            Add(EnvironmentFindingKind.LibraryOnOtherDrive, IssueSeverity.Info,
                Trf($"mod 库（存放 mod 文件的文件夹，现在是 {libraryRoot}）和游戏不在同一个盘。"
                + $"设置里选了节省空间，但不同的盘之间没法共用同一份文件，所以启用 mod 时还是会完整复制一份到游戏所在的盘。"
                + $"想节省空间的话，需要把 mod 库放到游戏所在的盘。"),
                [libraryRoot, game.RootPath]);
        }

        private void ReportGameUpdate(AppSettings settings)
        {
            var deployed = settings.LastDeployedBuildId?.Trim();
            var current = game.BuildId?.Trim();
            if (string.IsNullOrEmpty(deployed) || string.IsNullOrEmpty(current) || deployed == current) return;
            Add(EnvironmentFindingKind.GameUpdated, IssueSeverity.Warning,
                Trf($"游戏更新过了：上次应用 mod 时游戏的版本号是 {deployed}，现在是 {current}。"
                + $"游戏更新后 mod 常会失效，表现为启动崩溃或提示数据损坏。"
                + $"如果游戏出了问题，可以先停用全部 mod，确认游戏本身正常后再逐个启用，并到 mod 的发布页看看有没有适配新版本的更新。"),
                []);
        }

        private void ReportUnreadable()
        {
            var folders = _unreadable.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            if (folders.Length == 0) return;
            Add(EnvironmentFindingKind.MissingFolder, IssueSeverity.Warning,
                Trf($"有 {folders.Length} 个文件夹打不开（没有访问权限，或者正被其他程序占用），里面的内容没有检查到，所以这里的结果可能不完整。"
                + $"可以关掉正在使用这些文件夹的程序后再刷新。"),
                folders);
        }

        /// <summary>All files below a folder. Vortex manifests and folders that could not be opened are noted on the way.</summary>
        private List<ScannedFile> Scan(string folder)
        {
            var scan = FolderScan.Run(folder);
            _unreadable.AddRange(scan.Unreadable);
            _vortexManifests.AddRange(scan.Files.Where(file => GameFiles.IsVortexManifest(file.Name)).Select(file => file.FullPath));
            return scan.Files;
        }

        private bool IsManaged(TargetRoot root, string relativePath) =>
            _managed.Count > 0
            && SafePath.TryNormalize(relativePath, out var normalized, out _)
            && _managed.Contains(InstallTarget.Create(root, normalized).Key);

        private void Add(EnvironmentFindingKind kind, IssueSeverity severity, string message, IReadOnlyList<string> paths) =>
            _findings.Add(new EnvironmentFinding(kind, severity, message, paths));

        private string GamePath(string relative) => Below(game.RootPath, relative);

        private string LocalPath(string relative) => Below(game.LocalAppDataPath, relative);

        private static string Below(string root, string relative) =>
            relative.Length == 0 ? root : Path.Combine(root, relative.Replace('/', Path.DirectorySeparatorChar));

        private static string WithoutExtension(string relativePath) => relativePath[..relativePath.LastIndexOf('.')];
    }
}
