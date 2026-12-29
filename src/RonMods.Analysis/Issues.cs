using RonMods.Contracts;

namespace RonMods.Analysis;

internal static class Issues
{
    /// <param name="WrongPackage">What it is instead, when this is a UE4SS download that is not for players.</param>
    /// <param name="NamedFolder">The script folder that got the name of the archive.</param>
    public sealed record Ue4ssFacts(BundledLoader? Loader, bool IsLoaderOnly, string? WrongPackage, string? ModsTxt, bool HasGameProgram, string? NamedFolder)
    {
        /// <summary>See <see cref="Ue4ssSettings.Find"/>.</summary>
        public IReadOnlyDictionary<string, Ue4ssLayout> Settings { get; init; } = new Dictionary<string, Ue4ssLayout>();
    }

    public static List<AnalysisIssue> Build(List<Item> items, IReadOnlyList<RejectedEntry> rejected, List<string> collidingPaths, List<string> doubtfulPaths, Ue4ssFacts ue4ss, bool isBankLoaderOnly, bool isReShadeOnly)
    {
        var issues = new List<AnalysisIssue>();
        void Add(IssueSeverity severity, IssueCode code, string message, IEnumerable<Item> about) =>
            issues.Add(new AnalysisIssue(severity, code, message, about.Select(i => i.Path).ToList()));
        List<Item> Of(Func<Item, bool> filter) => items.Where(filter).ToList();
        List<Item> Noted(Note note) => Of(i => (i.Notes & note) != 0);

        var scripts = Of(i => i.IsScript);
        var installable = Of(i => i.Target is not null || i.LooseVoiceFolder is not null);

        if (ue4ss.WrongPackage is not null)
        {
            issues.Add(new AnalysisIssue(IssueSeverity.Blocking, IssueCode.WrongUe4ssPackage,
                Trf($"{ue4ss.WrongPackage}。没有文件会被导入，请改为下载 {Ue4ssPaths.DownloadName}，不用解压，直接拖进来。"), []));
        }
        else if (installable.Count == 0 && !items.Any(i => i.AskedPlace is not null) && !ue4ss.IsLoaderOnly && !isBankLoaderOnly && !isReShadeOnly)
        {
            issues.Add(new AnalysisIssue(CannotBeImported(items, ue4ss.Loader) ? IssueSeverity.Blocking : IssueSeverity.Warning, IssueCode.NothingInstallable,
                NothingInstallable(items, rejected.Count, ue4ss.Loader), []));
        }

        if (rejected.Count > 0)
        {
            issues.Add(new AnalysisIssue(IssueSeverity.Warning, IssueCode.UnsafePathRejected,
                Trf($"有 {rejected.Count} 个文件的路径不安全，已跳过，不会导入。其余文件不受影响。"),
                rejected.Select(r => r.RawPath).ToList()));
        }

        // The wizard in ronbank's own zip offers nothing but ronbank.
        var fomod = Noted(Note.Fomod);
        if (fomod.Count > 0 && !isBankLoaderOnly)
        {
            Add(IssueSeverity.Warning, IssueCode.ContainsFomodInstaller,
                Tr("这个压缩包带有安装向导（FOMOD），本程序还不支持。能识别的文件会按各自的位置安装，向导里的可选项不会生效。"), fomod);
        }

        AddUe4ss(items, ue4ss, isBankLoaderOnly || isReShadeOnly, Add);

        var ioStore = Noted(Note.IoStore);
        if (ioStore.Count > 0)
        {
            Add(IssueSeverity.Warning, IssueCode.ContainsIoStore,
                Tr("这些文件是 .utoc / .ucas 格式的资源包（连同配套的 pak），本程序还不支持，不会安装。"), ioStore);
        }

        var saves = Of(i => i.Kind == FileKind.PlayerSave);
        if (saves.Count > 0)
        {
            Add(IssueSeverity.Warning, IssueCode.ContainsPlayerSave,
                Tr("压缩包里有存档文件，装上可能会覆盖你的游戏进度，所以不会安装。你现有的存档不会被改动。"), saves);
        }

        var voices = Of(i => i.Kind == FileKind.VoiceOver && (i.Target is not null || i.LooseVoiceFolder is not null));
        if (voices.Count > 0) Add(IssueSeverity.Warning, IssueCode.VoiceReplacesCharacter, VoiceMessage(voices), voices);

        var wavs = Noted(Note.WavVoice);
        if (wavs.Count > 0)
        {
            var hasOgg = voices.Any(v => v.Extension == ".ogg");
            Add(hasOgg ? IssueSeverity.Info : IssueSeverity.Warning, IssueCode.UnsupportedAudio,
                Trf($"有 {wavs.Count} 个 .wav 语音文件。游戏只播放 .ogg 格式的语音，这些文件不会安装。"), wavs);
        }

        // Info like NeedsUe4ss: nothing breaks and nothing is left out, and the main window offers ronbank as long as it is missing.
        var modBanks = Of(i => i is { Kind: FileKind.FmodBank, Target: { } target } && RonbankPaths.NeedsLoader(target));
        if (modBanks.Count > 0)
        {
            Add(IssueSeverity.Info, IssueCode.NeedsBankLoader,
                Tr("ModBanks 文件夹里的音频文件游戏自己不会加载，要有 ronbank（Nexus 上的 9485 号 Mod）才有声音。文件会照常安装，没有 ronbank 的话，可以在主界面点“下载 ronbank”。"), modBanks);
        }

        var bankLoader = Of(i => i.Kind == FileKind.BankLoader);
        if (bankLoader.Count > 0 && !isBankLoaderOnly)
        {
            Add(IssueSeverity.Info, IssueCode.ContainsInjector,
                Tr("压缩包里自带 ronbank（dsound.dll）。它不算 Mod 的内容，不会使用，也不会安装。所有 Mod 共用另外安装的那一份 ronbank。"), bankLoader);
        }

        AddReShade(items, isReShadeOnly, Add);

        var addOns = Of(Classifier.IsReShadeAddOn);
        if (addOns.Count > 0)
        {
            Add(IssueSeverity.Warning, IssueCode.ContainsInjector,
                Tr("压缩包里有 ReShade 的附加组件（.addon64、.addon32 一类）。它们要另一种 ReShade 才能用，本程序不支持，也不会安装。"), addOns);
        }

        // Only said here. The mod is imported with all its files, and what the marks on them mean counts when it is applied.
        var withGame = Of(i => i is { AskedPlace: not null, Refused.Reason: RefusalReason.WithTheGame });
        if (withGame.Count > 0)
        {
            Add(IssueSeverity.Warning, IssueCode.ContainsInjector,
                Trf($"压缩包里带着游戏自己的程序，作者可能把整个游戏文件夹打包了。里面有 {withGame.Count} 个 dll 或游戏配置文件，分不清是不是 Mod 需要的。启用这个 Mod 时会问你装不装。"), withGame);
        }
        var asked = Of(i => i is { AskedPlace: not null, Refused.Reason: RefusalReason.PlaceUnknown });
        if (asked.Count > 0)
        {
            Add(IssueSeverity.Warning, IssueCode.ContainsInjector,
                Trf($"{string.Join(Tr("、"), asked.Select(i => i.Name).Take(4))} 要放在游戏程序旁边，但压缩包里没有写明放在哪个文件夹。启用这个 Mod 时会问你放哪里；不选位置，整个 Mod 都不会装进游戏。"), asked);
        }
        var refused = Of(i => i is { Refused.OnlyAPart: false, AskedPlace: null });
        if (Refusals.Why(refused.Select(i => (i.Path, i.Refused)), false) is { Length: > 0 } stops)
        {
            Add(IssueSeverity.Warning, IssueCode.ContainsInjector, installable.Count > 0
                ? Trf($"{stops}。所以不会装进游戏，其他文件照常安装，启用时会再提醒你。没有它，Mod 可能不能正常使用；需要的话请按作者的说明手动安装。") : stops + Tr("。"), refused);
        }
        var ofTools = Of(i => i.Refused is { Reason: RefusalReason.OfATool });
        if (ofTools.Count > 0)
        {
            Add(IssueSeverity.Info, IssueCode.ContainsExecutable,
                Trf($"{string.Join(Tr("、"), ofTools.Select(i => i.Name).Distinct(StringComparer.OrdinalIgnoreCase).Take(4))} 旁边有 exe，是作者附带的工具自己用的。它们只存进 Mod 库，不会装进游戏，启用时也不会问。"), ofTools);
        }
        var left = Of(i => i.Refused is { OnlyAPart: true, Reason: not RefusalReason.OfATool });
        if (Refusals.Why(left.Select(i => (i.Path, i.Refused)), true) is { Length: > 0 } skips)
            Add(IssueSeverity.Warning, IssueCode.ContainsInjector, Trf($"{skips}。它在可选的部分里，所以只有它不会装进游戏。") + (items.Any(i => i.BesideRefused is not null) ? Tr("作者和它放在一起的文件可以在下面勾选，默认不勾；没有它，这些文件可能没有效果。") : Tr("其他文件照常安装。")), left);
        var placed = Of(i => i.Kind == FileKind.GameDll && GameDllPaths.IsCode(i.Target!));
        if (placed.Count > 0)
        {
            Add(IssueSeverity.Warning, IssueCode.ContainsCode,
                Trf($"这个 Mod 会把 {string.Join(Tr("、"), placed.Select(i => i.Name).Distinct(StringComparer.OrdinalIgnoreCase).Take(4))} 放在游戏程序旁边，游戏每次启动都会运行里面的代码。请只使用你信任的来源。"), placed);
        }

        // The game reads that folder as well, and what an editor for maps has in it was not made for that.
        if (items.Any(i => i.Extension == ".uproject") && Of(i => i.Kind == FileKind.GameConfig) is { Count: > 0 } ofProject)
        {
            Add(IssueSeverity.Warning, IssueCode.ContainsConfig,
                Trf($"这是做地图用的工程文件，里面有 {ofProject.Count} 个游戏配置文件（ini）。它们会照常安装，但装进去可能影响游戏。启用时会再问你一次。"), ofProject);
        }

        var injectors = Of(i => i.Kind == FileKind.Injector && !Classifier.IsReShadeAddOn(i) && i.Refused is null && i.AskedPlace is null);
        var hasReShadeFiles = items.Any(IsReShadeFile);
        if (injectors.Count > 0 && hasReShadeFiles && injectors.All(Classifier.MayBeReShade))
        {
            Add(IssueSeverity.Warning, IssueCode.ContainsInjector,
                Trf($"压缩包里的 {string.Join(Tr("、"), injectors.Select(i => i.Name).Distinct(StringComparer.OrdinalIgnoreCase))} 看不出是不是 ReShade，不会安装。预设和着色器不需要它，会照常安装。"), injectors);
        }
        else if (injectors.Count > 0 && ue4ss.HasGameProgram)
        {
            Add(IssueSeverity.Warning, IssueCode.ContainsInjector,
                Tr("作者把整个游戏文件夹打进了压缩包，里面有注入游戏的文件（如 dxgi.dll、dsound.dll 一类）。分不清哪些是 Mod 需要的，所以不会安装。需要的话请按作者的说明手动安装。"), injectors);
        }
        else if (injectors.Count > 0)
        {
            Add(IssueSeverity.Warning, IssueCode.ContainsInjector,
                Tr("压缩包里有注入游戏的文件（如 dxgi.dll、dsound.dll 一类），它们不会安装，其他文件照常。需要的话请按作者的说明手动安装。"), injectors);
        }

        var configs = Of(i => i.Kind == FileKind.Config && i.AskedPlace is null);
        if (configs.Count > 0)
        {
            Add(IssueSeverity.Info, IssueCode.ContainsConfig,
                Tr("压缩包里有 .ini 配置文件，没有写明放在游戏的 ReadyOrNot\\Config 文件夹里。为了不改动你现有的游戏设置，这些文件不会安装。"), configs);
        }

        var programs = Of(i => i.Kind == FileKind.Executable && i.AskedPlace is null && i.Refused is null);
        if (programs.Count > 0)
        {
            Add(IssueSeverity.Info, IssueCode.ContainsExecutable,
                Tr("压缩包里有程序或脚本文件。本程序不会运行也不会安装它们。"), programs);
        }

        var archives = Of(i => i.Kind == FileKind.NestedArchive);
        if (archives.Count > 0)
        {
            Add(IssueSeverity.Info, IssueCode.ContainsNestedArchive,
                Tr("压缩包里还有压缩包，里面的内容没有检查，也不会安装。可以先把它解压出来，再单独导入。"), archives);
        }

        if (collidingPaths.Count > 0)
        {
            var set = collidingPaths.ToHashSet(StringComparer.Ordinal);
            Add(IssueSeverity.Info, IssueCode.DuplicateTarget,
                Tr("压缩包里有几个文件会装到游戏里的同一个位置，通常是同一个 Mod 的不同版本。请在下面选一个，其余的不会安装。"),
                items.Where(i => set.Contains(i.Path)));
        }

        var again = Noted(Note.SecondDownload);
        if (again.Count > 0)
        {
            Add(IssueSeverity.Info, IssueCode.DuplicateTarget,
                Tr("这些文件的名字带“(1)”一类的编号，旁边有名字和大小都相同的文件，应该是同一个文件下载了两次。只安装不带编号的那一个。"), again);
        }

        if (doubtfulPaths.Count > 0)
        {
            var set = doubtfulPaths.ToHashSet(StringComparer.Ordinal);
            Add(IssueSeverity.Warning, IssueCode.PossiblyExclusive,
                Tr("这里面的几个 pak 可能互相排斥，作者可能要求只选其中一个，同时安装有可能让游戏出错。默认只勾选了一部分，请先看 Mod 的说明再决定。"),
                items.Where(i => set.Contains(i.Path)));
        }

        var oldWorldGen = Noted(Note.OldWorldGen);
        if (oldWorldGen.Count > 0)
        {
            Add(IssueSeverity.Warning, IssueCode.UnknownFiles,
                Tr("这些地图缓存文件用的是旧的命名方式（worldgen_地图名.sav），现在的游戏据说已经不认，所以不会安装。地图第一次加载可能会比较慢。"), oldWorldGen);
        }

        var originals = Of(i => i.LooksOriginal);
        if (originals.Count > 0)
        {
            Add(IssueSeverity.Info, IssueCode.ContainsGameFiles,
                Tr("这些文件看起来是游戏原版文件的副本或作者留的备份，一般不用装：本程序替换文件前会自己备份原版。它们列在选项里，默认不勾。"), originals);
        }
        var gameFiles = Of(i => (i.Notes & Note.GameFile) != 0 && !i.LooksOriginal && i.AskedPlace is null);
        if (gameFiles.Count > 0)
        {
            Add(IssueSeverity.Info, IssueCode.ContainsGameFiles,
                Tr("这些文件是游戏自己的，不是 Mod 的内容，不会安装。"), gameFiles);
        }

        var assets = Noted(Note.ProjectAsset);
        if (assets.Count > 0)
        {
            Add(IssueSeverity.Info, IssueCode.UnknownFiles,
                Tr("这些是没有打包的制作素材（.uasset 等），游戏不能直接使用，不会安装。"), assets);
        }

        var unknown = Of(i => i.Kind == FileKind.Unknown && (i.Notes & (Note.IoStore | Note.GameFile | Note.WavVoice | Note.OldWorldGen | Note.ProjectAsset | Note.NamelessScript)) == 0 && i.Refused is null);
        if (unknown.Count > 0)
        {
            Add(IssueSeverity.Info, IssueCode.UnknownFiles,
                Trf($"有 {unknown.Count} 个文件认不出用途，不会安装，只保存在库里。"), unknown);
        }

        return issues;
    }

    private static bool IsReShadeFile(Item item) => item is { Kind: FileKind.ReShadePreset or FileKind.ReShadeShader, Target: not null };

    private static void AddReShade(List<Item> items, bool isReShadeOnly, Action<IssueSeverity, IssueCode, string, IEnumerable<Item>> add)
    {
        var files = items.Where(IsReShadeFile).ToList();
        if (files.Count > 0)
        {
            // Info for the same reason as with ronbank.
            add(IssueSeverity.Info, IssueCode.NeedsReShade,
                Tr("ReShade 的预设和着色器要有 ReShade 才有效果。文件会照常安装，没有 ReShade 的话，可以在主界面点“下载 ReShade”。"), files);
        }
        var core = items.Where(i => i.Kind == FileKind.ReShadeCore).ToList();
        if (core.Count > 0 && !isReShadeOnly)
        {
            add(IssueSeverity.Info, IssueCode.BundledReShade, core.Any(i => i.Extension == ".dll")
                ? Tr("压缩包里自带 ReShade。它不算 Mod 的内容，不会使用，也不会安装。所有 Mod 共用另外安装的那一份 ReShade。")
                : Tr("压缩包里有作者自己的 ReShade 设置或日志，不会使用，也不会安装。预设不受影响。"), core);
        }
    }

    private static void AddUe4ss(List<Item> items, Ue4ssFacts facts, bool isOtherLoaderOnly, Action<IssueSeverity, IssueCode, string, IEnumerable<Item>> add)
    {
        var scripts = items.Where(i => i.IsScript).ToList();
        if (scripts.Count > 0)
        {
            var message = Tr("这个 Mod 含有会在你电脑上运行的代码，请只使用你信任的来源。");
            var programs = scripts.Where(i => i.Extension == ".exe").Select(i => i.Name).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase).ToList();
            if (programs.Count > 0) message += Trf($"其中还有独立程序：{string.Join(Tr("、"), programs)}。");
            add(IssueSeverity.Info, IssueCode.ContainsCode, message, scripts);
        }

        var dependent = items.Where(i => i.IsScript || i.Kind == FileKind.LogicModPak).ToList();
        if (dependent.Count > 0)
            add(IssueSeverity.Info, IssueCode.NeedsUe4ss, Tr("这个 Mod 需要 UE4SS 才能运行。没有 UE4SS 时，整个 Mod 都不会装进游戏。"), dependent);

        var nameless = items.Where(i => (i.Notes & Note.NamelessScript) != 0).ToList();
        if (nameless.Count > 0)
        {
            add(IssueSeverity.Warning, IssueCode.UnknownFiles,
                Tr("这些脚本没有自己的文件夹，UE4SS 靠文件夹的名字认 Mod，所以不会安装。其余能识别的文件会照常安装，但缺少脚本时可能不起作用。"), nameless);
        }

        if (facts.NamedFolder is { } named && scripts.Count > 0)
        {
            // Without an enabled.txt it may just as well be a new main.lua for a mod the player has.
            var complete = scripts.Any(i => i.LowerName == Ue4ssPaths.EnabledFile);
            var message = Trf($"压缩包里的脚本没有自己的文件夹，已经用“{named}”作为文件夹名。");
            if (!complete) message += Tr("如果它是用来替换另一个 Mod 的脚本，请不要单独导入，按作者的说明处理。");
            add(complete ? IssueSeverity.Info : IssueSeverity.Warning, IssueCode.ScriptFolderNamed, message, scripts.Where(i => i.StartsScript));
        }

        var broughtIn = scripts.Where(i => i.BroughtIn).ToList();
        if (broughtIn.Count > 0)
            add(IssueSeverity.Info, IssueCode.ScriptSettingsMoved, Trf($"{string.Join(Tr("、"), broughtIn.Take(3).Select(i => i.Name))}放在脚本文件夹外面，像是给脚本用的设置，会一起放进“{broughtIn[0].Segments[^2]}”。如果没有效果，请看作者说要放在哪里。"), broughtIn);

        var native = scripts.Where(i => i.StartsScript && i.Extension == ".dll").ToList();
        if (native.Count > 0)
        {
            add(IssueSeverity.Warning, IssueCode.MayNeedExactUe4ss,
                Tr("这个 Mod 带有 dll，可能只能配合某一个版本的 UE4SS。如果启动游戏时出错，请看作者要求的是哪个版本。"), native);
        }

        var dotted = scripts.Where(i => i.ScriptFolder is not null && i.Segments[i.ScriptFolderDepth - 1].Contains('.')).ToList();
        if (dotted.Count > 0)
        {
            var names = dotted.Select(i => i.Segments[i.ScriptFolderDepth - 1]).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase);
            add(IssueSeverity.Warning, IssueCode.DotInScriptFolder,
                Trf($"脚本文件夹的名字里有点（{string.Join(Tr("、"), names)}），UE4SS 会去掉最后一个点后面的部分，可能认不出这个 Mod。文件会照常安装，名字不会改。"), dotted);
        }

        if (scripts.Count > 0 && facts.Loader is null && facts.ModsTxt is not null && facts.NamedFolder is null)
        {
            add(IssueSeverity.Warning, IssueCode.MayNeedScriptOrder,
                Tr("压缩包里带有 mods.txt，作者可能希望脚本按固定的顺序启动。本程序不会改动游戏里的 mods.txt，也不能保证启动顺序。"), items.Where(i => i.Path == facts.ModsTxt));
        }

        if (facts.IsLoaderOnly || facts.WrongPackage is not null) return;
        var core = items.Where(i => i.Kind == FileKind.Ue4ssCore && !i.LowerName.StartsWith("mods.", StringComparison.Ordinal)).ToList();
        if (core.Count == 0 || dependent.Count == 0 && !isOtherLoaderOnly && !items.Any(i => i.Target is not null || i.LooseVoiceFolder is not null)) return;
        var settings = core.Where(i => facts.Settings.ContainsKey(i.Path)).ToList();
        if (core.Count > settings.Count) add(IssueSeverity.Info, IssueCode.BundledUe4ss, facts.Loader switch
        {
            { Complete: true } => Trf($"压缩包里自带 UE4SS（{(facts.Loader.Version is { } version ? version : Tr("版本不明"))}）。它不算 Mod 的内容，不会随这个 Mod 安装。"),
            not null => Trf($"压缩包里自带的 UE4SS 不完整，{ScriptScan.WhatIsMissing(facts.Loader)}，不能使用，也不会安装。"),
            null => Tr("压缩包里有几个 UE4SS 自己的文件。它们由 UE4SS 提供，不会随这个 Mod 安装。"),
        }, core.Except(settings));
        if (settings.Count > 0)
            add(IssueSeverity.Info, IssueCode.BundledUe4ssSettings,
                Tr("它带了自己的 UE4SS 设置（UE4SS-settings.ini）。启用后，管理器装的 UE4SS 会用这份设置，停用后换回来。几个 Mod 都带设置时，用优先级最高的那个。"), settings);
    }

    private static string VoiceMessage(List<Item> voices)
    {
        var characters = voices.Where(v => v.Character is not null).GroupBy(v => v.Character!, StringComparer.OrdinalIgnoreCase)
            .OrderBy(g => g.Key, NaturalComparer.Instance).ToList();
        var names = characters.Select(g => g.Key).ToList();
        var hasLoose = voices.Any(v => v.Character is null);

        string who;
        if (names.Count == 0) who = Tr("你选的角色");
        else
        {
            who = names.Count <= 6 ? string.Join(Tr("、"), names) : string.Join(Tr("、"), names.Take(6)) + Trf($" 等 {names.Count} 个角色");
            if (hasLoose) who += Tr("，以及你选的角色");
        }

        var message = Trf($"这个语音包会接管 {who} 的全部语音：包里没有的台词在游戏里不会有声音，也不会用原版代替。");
        var subtitleOnly = characters.Where(g => g.All(v => v.Extension != ".ogg")).Select(g => g.Key).ToList();
        if (subtitleOnly.Count > 0)
            message += Trf($"其中 {string.Join(Tr("、"), subtitleOnly.Take(6))} 只有字幕没有语音，单独安装可能让这个角色完全没有声音。");
        if (voices.Any(v => (v.Notes & Note.OldVoiceLayout) != 0))
            message += Tr("这些文件是按旧的 Content\\VO 位置打包的，现在的游戏不再读取那里，已改为安装到 VO_MOD。");
        return message;
    }

    /// <summary>There is nothing to keep, or it is one of the tools: those have a place of their own in the library, and a broken one is of no use as a mod.</summary>
    private static bool CannotBeImported(List<Item> items, BundledLoader? loader) =>
        items.Count == 0 || loader is not null || items.Any(i => i.Kind == FileKind.Ue4ssCore) || items is [{ Extension: ".exe" } only] && only.LowerName.StartsWith("reshade_setup", StringComparison.Ordinal);

    private static string NothingInstallable(List<Item> items, int rejectedCount, BundledLoader? loader)
    {
        if (items.Count == 0)
        {
            return rejectedCount > 0
                ? Tr("压缩包里的文件路径都不安全，全部被跳过，没有可以安装的内容。")
                : Tr("压缩包是空的，没有可以安装的内容。");
        }

        bool Any(Func<Item, bool> filter) => items.Any(filter);
        string reason;
        var refusedDlls = Refusals.Why(items.Where(i => i.Refused is not null).Select(i => (i.Path, i.Refused)), false);
        // A dxgi.dll alone is most likely a ReShade that could not be read; below is said what to do then.
        if (refusedDlls.Length > 0 && !Any(i => Classifier.IsProxyDll(i) && Classifier.MayBeReShade(i))) reason = refusedDlls;
        else if (Any(i => (i.Notes & Note.NamelessScript) != 0)) reason = Tr("脚本直接放在最外层，没有自己的文件夹，UE4SS 靠文件夹的名字认 Mod。请按作者的说明建好文件夹，再把整个文件夹拖进来");
        else if (loader is not null) reason = Trf($"里面的 UE4SS 不完整，{ScriptScan.WhatIsMissing(loader)}。请下载 {Ue4ssPaths.DownloadName}，不用解压，直接拖进来");
        else if (Any(i => i.Kind == FileKind.Ue4ssCore)) reason = Tr("里面只有 UE4SS 自己的一部分文件，这些文件由 UE4SS 提供，不会单独替换");
        else if (Any(i => (i.Notes & Note.IoStore) != 0)) reason = Tr("它用的是 .utoc / .ucas 格式，本程序还不支持");
        else if (Any(i => i.Kind == FileKind.NestedArchive)) reason = Tr("里面只有另一个压缩包，请先解压出来再导入");
        else if (Any(i => (i.Notes & Note.WavVoice) != 0)) reason = Tr("语音都是 .wav 格式，游戏只播放 .ogg");
        else if (Any(i => (i.Notes & Note.OldWorldGen) != 0)) reason = Tr("地图缓存用的是游戏已经不认的旧命名");
        else if (Any(i => (i.Notes & Note.GameFile) != 0)) reason = Tr("里面只有游戏原版文件的副本或备份");
        else if (Any(i => i.Kind == FileKind.PlayerSave)) reason = Tr("里面是存档文件，为了保护你的进度不会安装");
        else if (Any(Classifier.IsReShadeAddOn)) reason = Tr("里面是 ReShade 的附加组件（.addon64、.addon32 一类），本程序不支持");
        else if (items.FirstOrDefault(Classifier.MayBeReShade) is { } dll)
            reason = Trf($"看不出里面的 {dll.Name} 是不是 ReShade。要装 ReShade，请从 {ReShadePaths.DownloadPage} 下载 {ReShadePaths.DownloadName}，不用运行，直接拖进来");
        else if (Any(i => i.Kind == FileKind.Injector && i.Extension == ".ini")) reason = Tr("里面只有 ReShade 的设置，没有预设和着色器");
        else if (Any(i => i.Kind == FileKind.Injector)) reason = Tr("它要放在游戏程序旁边，但压缩包里没有写明是哪个文件夹（要在 ReadyOrNot\\Binaries\\Win64 里才认得出），需要手动安装");
        else if (Any(i => i.LowerName == "ronbank.exe")) reason = Trf($"里面的 ronbank.exe 是给 Mod 作者用的转换工具，这里用不着。要让声音 Mod 有声音，需要的是 {RonbankPaths.DownloadName}，不用解压，直接拖进来");
        else if (Any(i => i.Kind == FileKind.Config)) reason = Tr("里面只有配置文件，没有写明放在游戏的 ReadyOrNot\\Config 文件夹里，本程序不改动其他游戏设置");
        else if (Any(i => i.Kind == FileKind.Executable)) reason = Tr("它是一个独立的工具程序，不是放进游戏的文件");
        else if (Any(i => (i.Notes & Note.ProjectAsset) != 0)) reason = Tr("里面是没有打包的制作素材，游戏不能直接使用");
        else if (Any(i => i.Kind == FileKind.Unknown)) reason = Tr("里面的文件认不出用途");
        else reason = Tr("里面只有说明、图片一类的文件");
        return Trf($"这个压缩包里没有本程序能安装的内容：{reason}。没有文件会被放进游戏。");
    }
}
