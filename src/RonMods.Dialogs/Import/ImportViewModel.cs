using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using RonMods.Contracts;
using RonMods.Dialogs.Shell;
using RonMods.Ui;

namespace RonMods.Dialogs.Import;

public enum ImportMode
{
    /// <summary>Can be imported, possibly after answering the open questions.</summary>
    Normal,
    /// <summary>A blocking issue: the questions are pointless and the button stays disabled.</summary>
    Blocked,
    /// <summary>Nothing in the archive can be installed: an explanation and 关闭 only.</summary>
    NothingInstallable,
    /// <summary>The archive is UE4SS, ronbank or ReShade itself: a short question whether to keep or replace it, nothing about mods.</summary>
    Loader,
}

/// <summary>State and rules of the import dialog. Has no reference to any window.</summary>
public sealed partial class ImportViewModel : ObservableObject
{
    private static string NothingInstallableDefault =>
        Tr("里面的文件都不是本工具能安装的类型（pak、脚本、音频、语音、视频、地图缓存）。");

    private readonly PackageAnalysis _analysis;
    /// <summary>The same with the questions of a patch.</summary>
    private readonly PackageAnalysis _patchAnalysis;
    private readonly Func<ModPackage?> _findExisting;
    private ModPackage? _existing;
    private ExistingRelation _relation;
    private readonly bool _looksLikePatch;
    private readonly IReadOnlyDictionary<string, PatchedMod> _patchFor;
    private bool _asPatch;
    /// <summary>The name as it was before "(patch)" was put behind it.</summary>
    private string? _nameWithoutPatch;
    /// <summary>
    /// Another mod was recognised while the player was reading. The old answer is not taken over, and none is ticked for them: the key press that
    /// found it must not replace a mod that nobody has read about.
    /// </summary>
    private bool _mustChoose;
    /// <summary>For every listed file one entry per group that lists it, with the options of that group that contain it.</summary>
    private Dictionary<string, List<List<VariantOptionViewModel>>> _optionsByPath;
    private readonly (IReadOnlyList<VariantGroupViewModel> Groups, Dictionary<string, List<List<VariantOptionViewModel>>> ByPath) _plain, _patch;
    private readonly HashSet<string> _gameFiles;
    private readonly Dictionary<string, VoiceQuestionViewModel> _questionByPath = new(StringComparer.Ordinal);
    private bool _nameEdited;
    /// <summary>There is nothing in it that could go into the game. It is kept in the library.</summary>
    private readonly bool _keepsOnly;
    /// <summary>A file that the mod needs cannot be installed, so none of it goes into the game.</summary>
    /// <summary>Has a dll of which only the player can say where it goes; that is asked before the mod is enabled.</summary>
    private readonly bool _asksLater;
    /// <summary>It is about where a dll goes, not whether the files are wanted.</summary>
    private readonly bool _asksForPlace;

    public ImportViewModel(IImportSession session)
        : this(session.Analysis, session.ExistingMod, session.SourcePaths, session.CurrentLoader, session.CanUseBundledLoader, () => session.ExistingMod, session.Relation, session.PatchFor,
            session.Ronbank, session.CurrentBankLoader, session.ReShade, session.CurrentReShade, session.PatchVariants, () => session.ChangedSettings,
            session.UpdateCandidates, session.VariantsFor, session.ChangedSettingsOf, session.Library, session.NameAfterUpdate, session.AddsOnly)
    {
    }

    /// <param name="patchVariants">See <see cref="IImportSession.PatchVariants"/>.</param>
    /// <param name="findExisting">Asked again on confirming: the exact match for a big archive may be found late.</param>
    public ImportViewModel(PackageAnalysis analysis, ModPackage? existingMod = null, IReadOnlyList<string>? sourcePaths = null,
        ModPackage? currentLoader = null, bool canUseBundledLoader = false, Func<ModPackage?>? findExisting = null,
        ExistingRelation relation = ExistingRelation.SameMod, IReadOnlyDictionary<string, PatchedMod>? patchFor = null,
        RonbankCheck? ronbank = null, ModPackage? currentBankLoader = null, ReShadeCheck? reShade = null, ModPackage? currentReShade = null,
        IReadOnlyList<VariantGroup>? patchVariants = null, Func<IReadOnlyList<string>>? changedSettings = null,
        IReadOnlyList<ModPackage>? candidates = null, Func<ModPackage, IReadOnlyList<VariantGroup>>? variantsFor = null, Func<ModPackage, IReadOnlyList<string>>? changedSettingsOf = null,
        IReadOnlyList<ModPackage>? library = null, Func<ModPackage, string>? nameAfterUpdate = null, bool addsOnly = false)
    {
        _addsOnly = addsOnly;
        _nameAfterUpdate = nameAfterUpdate;
        _variantsFor = variantsFor;
        _changedSettingsOf = changedSettingsOf;
        _changedSettings = changedSettings;
        _analysis = analysis;
        _patchAnalysis = patchVariants is { Count: > 0 } ? analysis with { Variants = patchVariants } : analysis;
        var toolOnly = analysis.IsLoaderOnly || analysis.IsBankLoaderOnly || analysis.IsReShadeOnly;
        if (toolOnly) existingMod = null;
        _existing = existingMod;
        _findExisting = toolOnly || findExisting is null ? () => _existing : findExisting;
        _name = analysis.SuggestedName ?? string.Empty;
        _relation = relation;
        // What looks like the same mod starts as an update of it, on the player's word (2026-12-30).
        _replaceExisting = !addsOnly && existingMod is not null && relation == ExistingRelation.SameMod;
        _patchFor = patchFor ?? new Dictionary<string, PatchedMod>();
        _looksLikePatch = _patchFor.Count > 0 || (existingMod is not null && relation == ExistingRelation.PatchedByThis);
        _asPatch = _looksLikePatch && !_replaceExisting;
        var found = toolOnly ? [] : new[] { existingMod }.OfType<ModPackage>().Concat(candidates ?? []).Concat(_patchFor.Values.Select(p => p.Mod)).DistinctBy(m => m.Id).ToList();
        _library = toolOnly ? [] : [.. (library ?? []).OrderBy(m => m.Name, StringComparer.CurrentCulture)];
        // What was recognised comes first. The rest is there because nobody can recognise everything.
        UpdateTargets = [.. found.Concat(_library).DistinctBy(m => m.Id).Select(m => new UpdateTarget(m))];
        _updateTarget = found.Count > 0 ? UpdateTargets[0] : null;
        _recognised = found.Select(m => m.Id).ToHashSet();
        PatchTargets = [.. UpdateTargets.Select(t => new PatchTargetViewModel(t.Mod, OnPatchTargetPicked))];

        var files = new Dictionary<string, PlannedFile>(StringComparer.Ordinal);
        foreach (var file in analysis.Files) files.TryAdd(file.SourcePath, file);

        var inQuestion = analysis.VoiceQuestions.SelectMany(q => q.SourcePaths).ToHashSet(StringComparer.Ordinal);

        string Describe(VariantOption option)
        {
            // "None of these": the title says it all.
            if (option.SourcePaths.Count == 0) return string.Empty;
            var installable = option.SourcePaths
                .Select(path => files.GetValueOrDefault(path))
                .Where(file => file is not null && IsModFile(file) && (file.Target is not null || inQuestion.Contains(file.SourcePath)))
                .Select(file => file!)
                .ToList();
            return installable.Count == 0
                ? Tr("没有可安装的文件")
                : $"{Format.Kinds(installable)} · {Format.Size(installable.Sum(f => f.Size))}";
        }

        _gameFiles = analysis.Issues.Where(i => i.Code == IssueCode.ContainsGameFiles).SelectMany(i => i.Paths).ToHashSet(StringComparer.Ordinal);

        _plain = Index(analysis.Variants.Select(NewGroup).ToList());
        // Only the questions about the language are others. What was answered in the rest stays, because it is the same question.
        _patch = ReferenceEquals(_patchAnalysis, analysis) ? _plain
            : Index(_patchAnalysis.Variants.Select((group, i) => i < analysis.Variants.Count && ReferenceEquals(group, analysis.Variants[i]) ? _plain.Groups[i] : NewGroup(group)).ToList());
        foreach (var plain in _plain.Groups.OfType<SingleChoiceGroupViewModel>())
            if (_patch.Groups.FirstOrDefault(g => g.Id == plain.Id) is SingleChoiceGroupViewModel other && other != plain) SingleChoiceGroupViewModel.Join(plain, other);
        foreach (var group in _plain.Groups.Union(_patch.Groups)) group.Changed += Recompute;
        (Groups, _optionsByPath) = AsksAsPatch ? _patch : _plain;

        VariantGroupViewModel NewGroup(VariantGroup group)
        {
            VariantGroupViewModel made = group.Mode == SelectionMode.ExactlyOne ? new SingleChoiceGroupViewModel(group, Describe) : new MultiChoiceGroupViewModel(group, Describe);
            foreach (var option in made.Options) option.Remark = Refusals.Remark(option.SourcePaths.Select(files.GetValueOrDefault).OfType<PlannedFile>().Select(f => (f.BesideRefused, f.LooksOriginal)));
            if (group.LooksExclusive) made.Notices.Add(new NoticeViewModel(Tone.Warning, Tr("注意："), ModChoices.LooksExclusiveNote, []));
            return made;
        }

        static (IReadOnlyList<VariantGroupViewModel>, Dictionary<string, List<List<VariantOptionViewModel>>>) Index(IReadOnlyList<VariantGroupViewModel> groups)
        {
            var byPath = new Dictionary<string, List<List<VariantOptionViewModel>>>(StringComparer.Ordinal);
            foreach (var group in groups)
            {
                var owners = group.Options
                    .SelectMany(option => option.SourcePaths.Distinct(StringComparer.Ordinal), (option, path) => (option, path))
                    .GroupBy(x => x.path, x => x.option, StringComparer.Ordinal);
                foreach (var listed in owners)
                {
                    if (!byPath.TryGetValue(listed.Key, out var perGroup)) byPath[listed.Key] = perGroup = [];
                    perGroup.Add([.. listed]);
                }
            }
            return (groups, byPath);
        }

        VoiceQuestions = analysis.VoiceQuestions.Select(question => new VoiceQuestionViewModel(question)).ToList();
        foreach (var question in VoiceQuestions)
        {
            question.Changed += Recompute;
            foreach (var path in question.SourcePaths) _questionByPath.TryAdd(path, question);
        }

        var nothing = analysis.Issues.FirstOrDefault(i => i.Code == IssueCode.NothingInstallable);
        var wrongPackage = analysis.Issues.FirstOrDefault(i => i.Code == IssueCode.WrongUe4ssPackage);
        if (toolOnly && analysis.Issues.All(i => i.Severity != IssueSeverity.Blocking)) Mode = ImportMode.Loader;
        else if (nothing is { Severity: IssueSeverity.Blocking } || analysis.Files.Count == 0 || (wrongPackage is not null && !analysis.Files.Any(IsModFile))) Mode = ImportMode.NothingInstallable;
        else if (analysis.Issues.Any(i => i.Severity == IssueSeverity.Blocking)) Mode = ImportMode.Blocked;
        else Mode = ImportMode.Normal;

        // The message about a wrong UE4SS download already says which one is right.
        if (IsNothingInstallable) nothing ??= wrongPackage;
        // Imported all the same, so this is one of the remarks. There is always one: nobody should wonder later why nothing happens.
        else if (IsNormal && !analysis.Files.Any(f => (IsModFile(f) && !f.LooksOriginal && (f.Target is not null || _questionByPath.ContainsKey(f.SourcePath))) || f.AskedPlace is not null))
        {
            _keepsOnly = true;
            if (nothing is null) analysis = analysis with { Issues = [new AnalysisIssue(IssueSeverity.Warning, IssueCode.NothingInstallable, NothingInstallableDefault, []), .. analysis.Issues] };
            nothing = null;
        }
        else nothing = null;
        _asksLater = analysis.Files.Any(f => f.AskedPlace is not null);
        _asksForPlace = _asksLater && !analysis.Files.Any(f => f.Refused is { Reason: RefusalReason.WithTheGame });
        // Somebody dropped an installer. Only the one of ReShade can be read, and that one is no longer an .exe here.
        var program = analysis.Files is [{ Kind: FileKind.Executable }] && Path.GetExtension(analysis.Source.OriginalFileName ?? analysis.Files[0].SourcePath).Equals(".exe", StringComparison.OrdinalIgnoreCase);
        NothingInstallableTitle = wrongPackage is not null ? Tr("下载的不是要用的那个 UE4SS") : program ? Tr("这是程序，不能导入") : Tr("这个压缩包里没有可以安装的内容");
        NothingInstallableAdvice = wrongPackage is not null && IsNothingInstallable
            ? Tr("没有文件被导入，游戏也没有被改动。")
            : program ? Tr("没有文件被导入，这个程序也没有被运行。能直接拖进来的程序只有 ReShade 的安装包，名字像 ReShade_Setup_6.9.1.exe。")
            : Tr("没有文件被导入，游戏也没有被改动。可以关闭这个窗口，按 Mod 页面上的说明手动安装。");
        NothingInstallableText = string.IsNullOrWhiteSpace(nothing?.Message) ? NothingInstallableDefault : nothing!.Message;

        // This warning is about a choice, so it stands beside that choice instead of among the general remarks.
        var besideChoices = new List<AnalysisIssue>();
        if (IsNormal)
        {
            foreach (var issue in analysis.Issues.Where(i => i.Code == IssueCode.PossiblyExclusive))
            {
                var paths = issue.Paths.ToHashSet(StringComparer.Ordinal);
                var group = Groups.FirstOrDefault(g => g.Options.Any(o => o.SourcePaths.Any(paths.Contains)))
                    ?? Groups.FirstOrDefault(g => g is MultiChoiceGroupViewModel) ?? Groups.FirstOrDefault();
                if (group is null) continue;
                foreach (var same in _plain.Groups.Union(_patch.Groups).Where(g => g.Id == group.Id)) same.Notices.Add(new IssueViewModel(issue with { Paths = [] }));
                besideChoices.Add(issue);
            }
        }
        CanUseBundledLoader = IsNormal && canUseBundledLoader && analysis.Loader is { Complete: true };
        // Off: the official one is preferred, and the player can download it with one click afterwards.
        BundledLoaderText = !CanUseBundledLoader ? string.Empty
            : analysis.Loader!.Version is { } bundled ? Trf($"版本 {bundled}。你现在还没有 UE4SS，脚本要靠它运行。建议不勾，导入后点“下载 UE4SS”用官方的；连不上网时再用这份。")
            : Tr("版本不明。你现在还没有 UE4SS，脚本要靠它运行。建议不勾，导入后点“下载 UE4SS”用官方的；连不上网时再用这份。");
        LoaderName = analysis.IsBankLoaderOnly ? Ronbank : analysis.IsReShadeOnly ? ReShade : "UE4SS";
        _asksForTool = IsLoader && (LoaderName == Ronbank && ronbank is not { IsKnown: true } || LoaderName == ReShade && reShade is not { IsKnown: true });
        TrustLabel = IsLoader ? Tr("我信任它的来源，仍然保存") : Tr("我信任它的来源");
        TrustText = !IsLoader ? Tr("它的代码会随游戏一起运行，管理器没有核对过。只有确定是从作者的页面下载的，才建议勾选。不勾也能导入，先不启用，启用时再问。")
            : LoaderName == ReShade ? Tr("只有从 reshade.me 下载的才建议勾选。不确定的话点“取消”，在设置里点“下载 ReShade”。")
            : Tr("只有从 ronbank 的 Nexus 或 GitHub 页面下载的才建议勾选。不确定的话点“取消”，在主窗口点“下载 ronbank”。");
        var current = LoaderName switch { Ronbank => currentBankLoader, ReShade => currentReShade, _ => currentLoader };
        (LoaderTitle, LoaderText) = !IsLoader ? (string.Empty, string.Empty) : LoaderName switch
        {
            Ronbank => DescribeTool(Ronbank, Tr("ronbank 让游戏加载 Mod 新增的声音，本身不是 Mod，不会出现在列表里。有启用的 Mod 需要它时，应用后会一起装进游戏。"), RonbankPaths.SettingsName, ronbank?.Version, current),
            ReShade => DescribeTool(ReShade, Tr("ReShade 用来改变游戏画面，本身不是 Mod，不会出现在列表里。有启用的 Mod 需要它时，应用后会一起装进游戏。"), ReShadePaths.SettingsName, reShade?.Version, current),
            _ => DescribeLoader(analysis.Loader?.Version, current),
        };
        _replacesLoader = current is not null;

        Issues = BuildIssues(analysis with { Issues = analysis.Issues.Except(besideChoices).ToList() }, nothing);

        SourceLine = BuildSourceLine(analysis, sourcePaths);
        FileListLabel = Trf($"查看文件清单（{Format.Files(analysis.Files.Count)}）");
        Recompute();
    }

    public ImportMode Mode { get; }
    public bool IsNormal => Mode == ImportMode.Normal;
    public bool IsBlocked => Mode == ImportMode.Blocked;
    public bool IsNothingInstallable => Mode == ImportMode.NothingInstallable;

    /// <summary>The form (name, questions) is only shown when importing is possible at all.</summary>
    public bool ShowForm => IsNormal;

    public string NothingInstallableText { get; }
    public string NothingInstallableTitle { get; }
    public string NothingInstallableAdvice { get; }

    // ---- UE4SS, ronbank and ReShade ----

    private const string Ronbank = "ronbank";
    private const string ReShade = "ReShade";

    private readonly bool _replacesLoader;
    public bool IsLoader => Mode == ImportMode.Loader;
    public string LoaderName { get; }

    private readonly bool _asksForTool;

    /// <summary>
    /// A build of ronbank or ReShade that nobody looked at is kept only when the player says so, and so is a mod that puts a dll
    /// beside the game's exe, unless the part with the dll is not picked. It starts off. The mod can be imported without; then it is asked again
    /// before it is switched on.
    /// </summary>
    public bool AsksForTrust => _asksForTool || InstallsDll;
    private bool InstallsDll => IsNormal && _analysis.Files.Any(f => f.Kind == FileKind.GameDll && WillInstall(f));
    public string TrustLabel { get; }
    public string TrustText { get; }

    [ObservableProperty]
    private bool _trust;

    partial void OnTrustChanged(bool value) => Recompute();

    public string LoaderTitle { get; }
    public string LoaderText { get; }

    /// <summary>The mod brings a UE4SS that could be kept for all mods, because there is none yet.</summary>
    public bool CanUseBundledLoader { get; }
    public string BundledLoaderText { get; }

    [ObservableProperty]
    private bool _useBundledLoader;

    /// <summary>What ends up in the game as part of the mod. The files of the tools never do.</summary>
    private static bool IsModFile(PlannedFile file) => file.Kind.CanDeploy() && file.Kind is not (FileKind.Ue4ssCore or FileKind.BankLoader or FileKind.ReShadeCore);

    private static (string Title, string Text) DescribeLoader(string? version, ModPackage? current)
    {
        var what = Tr("UE4SS 是运行脚本 Mod 的工具，本身不是 Mod，不会出现在列表里。有启用的 Mod 需要它时，应用后会一起装进游戏。");
        var unknown = string.IsNullOrWhiteSpace(version) ? Tr("\n认不出这是哪个版本，建议用 GitHub 最新的官方版。") : string.Empty;
        var name = string.IsNullOrWhiteSpace(version) ? Tr("UE4SS（版本不明）") : $"UE4SS {version}";
        if (current is null) return (Trf($"保存 {name}"), what + unknown);
        if (!string.IsNullOrWhiteSpace(version) && version == current.Version)
            return (Trf($"重新保存 {name}"), Tr("现在用的就是这个版本。它的文件坏了或不见了时，可以重新保存一份。"));
        return (Trf($"把 UE4SS 从 {Format.Ue4ssVersion(current.Version)} 换成{(unknown.Length > 0 ? Tr("另一个版本（版本不明）") : " " + version)}"),
            Trf($"同一时间只能用一个版本，换好后所有脚本 Mod 都用新的。旧脚本不一定适合新版本，有问题时可以再换回来。\n你改过的 UE4SS-settings.ini 不会沿用，旧的会单独保管。{unknown}"));
    }

    /// <param name="what">What it is good for.</param>
    /// <param name="settings">Its file that players change.</param>
    private static (string Title, string Text) DescribeTool(string tool, string what, string settings, string? version, ModPackage? current)
    {
        var name = version is null ? Trf($"{tool}（没有核对过的版本）") : $"{tool} {version}";
        if (current is null)
            return (Trf($"保存 {name}"), what);
        if (version is not null && version == current.Version)
            return (Trf($"重新保存 {name}"), Tr("现在用的就是这个版本。它的文件坏了或不见了时，可以重新保存一份。"));
        return (Trf($"换成 {name}"), Trf($"Mod 库里已经有 {tool}（{Format.Ue4ssVersion(current.Version)}），会换成这一份。同一时间只能用一个版本。\n你改过的 {settings} 会保留。"));
    }

    public string SourceLine { get; }
    public bool HasSourceLine => SourceLine.Length > 0;

    // ---- name ----

    [ObservableProperty]
    private string _name;

    public string? NameError => _nameEdited && IsNameEditable && string.IsNullOrWhiteSpace(Name) ? Tr("名称不能为空。") : null;
    public bool HasNameError => NameError is not null;

    /// <summary>An update keeps the name the mod already has in the library.</summary>
    public bool IsNameEditable => !UpdatesExisting;

    // ---- existing mod ----

    /// <summary>One mod was recognised, and the window says so.</summary>
    public bool HasExisting => _existing is not null;
    /// <summary>What the files are: an update, a patch, or a mod of their own. Asked only when there is something in the library to compare with.</summary>
    public bool HasImportKinds => IsRecognised || (ShowsMore && CanShowMore);

    /// <summary>Nothing was recognised: most likely it is just another mod, and the questions wait behind a link.</summary>
    private bool CanShowMore => IsNormal && _library.Count > 0;
    public bool HasMore => CanShowMore && !IsRecognised && !ShowsMore;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasMore), nameof(HasImportKinds))]
    private bool _showsMore;

    [RelayCommand]
    private void ShowMore() => ShowsMore = true;

    /// <summary>One of the answers has something to go by. Otherwise it is most likely just another mod.</summary>
    public bool IsRecognised => HasExisting || (_looksLikePatch && IsNormal);
    private readonly Func<ModPackage, string>? _nameAfterUpdate;
    /// <summary>What the mod is called once it is updated.</summary>
    public string UpdatedName => _updateTarget is { } target ? _nameAfterUpdate?.Invoke(target.Mod) ?? target.Mod.Name : string.Empty;
    public string ExistingName => _updateTarget?.Mod.Name ?? string.Empty;
    public string ExistingText => _existing is null ? string.Empty : _relation switch
    {
        ExistingRelation.PatchedByThis => _patchFor.Values.Any(p => p.Mod.Id == _existing.Id)
            ? Trf($"Mod 库里已经有“{_existing.Name}”{ExistingVersion}，这次有一部分文件和它同名。")
            : Trf($"Mod 库里已经有“{_existing.Name}”{ExistingVersion}，从名字看，这是它的补丁。"),
        ExistingRelation.OtherFileOfPage => Trf($"Mod 库里的“{_existing.Name}”{ExistingVersion}和这次的文件来自同一个页面，或者名字相同，但文件对不上。"),
        _ => Trf($"Mod 库里已经有“{_existing.Name}”{ExistingVersion}，这个压缩包看起来是同一个 Mod。")
            + (_existingChanged ? Tr("这是刚刚才认出来的，和前面显示的不一样，请重新选一次。") : string.Empty),
    };
    private string ExistingVersion => string.IsNullOrWhiteSpace(_existing?.Version) ? string.Empty : Trf($"（版本 {_existing.Version}）");

    // The three answers only say what they do. What the program holds for likely shows in the answer that is ticked and in the order, never in words
    // such as "recommended": it can be wrong, and the player decides.

    /// <summary>The likeliest answer is at the top. Fixed by what was found, so nothing moves when one is ticked.</summary>
    private (int Update, int Patch, int Add) Order =>
        _existing is not null && _relation == ExistingRelation.SameMod ? (0, 1, 2) : _looksLikePatch ? (2, 0, 1) : (2, 1, 0);
    public int UpdateRow => Order.Update;
    public int PatchRow => Order.Patch;
    public int AddRow => Order.Add;

    // ---- which mod an update replaces ----

    private readonly Func<ModPackage, IReadOnlyList<VariantGroup>>? _variantsFor;
    private readonly Func<ModPackage, IReadOnlyList<string>>? _changedSettingsOf;
    private UpdateTarget? _updateTarget;

    public IReadOnlyList<UpdateTarget> UpdateTargets { get; private set; }
    public bool CanUpdate => !_addsOnly && UpdateTargets.Count > 0;
    /// <summary>See <see cref="IImportSession.AddsOnly"/>.</summary>
    private readonly bool _addsOnly;
    public bool HasUpdateChoice => UpdateTargets.Count > 1 || (_updateTarget is null && CanUpdate);

    /// <summary>The likeliest one to start with. Picking another one is no answer to whether it is an update at all.</summary>
    public UpdateTarget? UpdateTarget
    {
        get => _updateTarget;
        set
        {
            // The list says null while its items are exchanged.
            if (value is null || value == _updateTarget) return;
            _updateTarget = value;
            // Every mod has its own answers from last time.
            if (_variantsFor?.Invoke(value.Mod) is { } groups)
                foreach (var group in groups) _plain.Groups.FirstOrDefault(g => g.Id == group.Id)?.StartWith(group.Options.Where(o => o.SelectedByDefault).Select(o => o.Id).ToHashSet());
            OnPropertyChanged();
            ShowTarget();
            Recompute();
        }
    }

    private void ShowTarget()
    {
        OnPropertyChanged(nameof(CanUpdate));
        OnPropertyChanged(nameof(HasUpdateChoice));
        OnPropertyChanged(nameof(ExistingName));
        OnPropertyChanged(nameof(UpdatedName));
        OnPropertyChanged(nameof(UpdateTitle));
        OnPropertyChanged(nameof(UpdateHint));
    }

    public string UpdateTitle => _updateTarget is { } target ? Trf($"更新“{target.Title}”") : Tr("更新现有的 Mod");

    /// <summary>What an update does, beside its button. The same words whatever was found.</summary>
    public string UpdateHint => _updateTarget is not { } target ? Tr("还没有选要更新哪个 Mod。")
        : Trf($"“{target.Mod.Name}”会换成这次的文件，它原来的文件从 Mod 库删除，不能恢复。启用状态和加载顺序不变。")
        + (ChangedSettings(target.Mod) is { Count: > 0 } changed
        ? "\n" + Trf($"更新后会换成作者新版的设置，你改过的会删掉：{string.Join(Tr("、"), changed.Take(MaxChangedSettings).Select(f => Format.KeptFolder(f).Replace('/', '\\')))}{(changed.Count > MaxChangedSettings ? Trf($" 等 {changed.Count} 个文件") : string.Empty)}。") : string.Empty);

    private const int MaxChangedSettings = 8;
    private readonly Func<IReadOnlyList<string>>? _changedSettings;
    private IReadOnlyList<string>? ChangedSettings(ModPackage mod) => mod.Id == _existing?.Id ? _changedSettings?.Invoke() : _changedSettingsOf?.Invoke(mod);

    // ---- which mods a patch is for ----

    /// <summary>The player changed the ticks, so the patch is for these and no others.</summary>
    private bool _pickedPatchTargets;

    public IReadOnlyList<PatchTargetViewModel> PatchTargets { get; private set; }
    /// <summary>
    /// What was recognised is there from the start, ticked, so that a wrong guess is seen. The whole library opens with the answer it is for.
    /// </summary>
    public bool ShowsPatchTargets => VisiblePatchTargets.Count > 0 || SearchesPatchTargets;
    public bool SearchesPatchTargets => AddAsPatch && PatchTargets.Count > 0;
    private IReadOnlySet<Guid> _recognised = new HashSet<Guid>();

    private readonly IReadOnlyList<ModPackage> _library;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(VisiblePatchTargets), nameof(FindsNoPatchTarget))]
    private string? _patchSearch;

    /// <summary>What is ticked stays in sight, or it would be forgotten.</summary>
    public IReadOnlyList<PatchTargetViewModel> VisiblePatchTargets => !AddAsPatch ? [.. PatchTargets.Where(t => t.IsPicked || _recognised.Contains(t.Mod.Id))] : PatchSearch?.Trim() is { Length: > 0 } search
        ? [.. PatchTargets.Where(t => t.IsPicked || t.Title.Contains(search, StringComparison.CurrentCultureIgnoreCase))] : PatchTargets;
    public bool FindsNoPatchTarget => AddAsPatch && VisiblePatchTargets.Count == 0;

    private void ShowPatchTargets()
    {
        OnPropertyChanged(nameof(VisiblePatchTargets));
        OnPropertyChanged(nameof(ShowsPatchTargets));
        OnPropertyChanged(nameof(SearchesPatchTargets));
        OnPropertyChanged(nameof(FindsNoPatchTarget));
    }

    private void OnPatchTargetPicked(PatchTargetViewModel target)
    {
        _pickedPatchTargets = true;
        Recompute();
        ShowPatch();
    }

    private void ShowPatch()
    {
        OnPropertyChanged(nameof(PatchTitle));
        OnPropertyChanged(nameof(PatchHint));
    }

    /// <summary>The files that a mod has as well, with that mod. With the Japanese voices the patch is not for the Chinese ones.</summary>
    private List<KeyValuePair<string, PatchedMod>> SharedFiles() => [.. _patchFor.Where(p => IsIncluded(p.Key) && (p.Value.Enabled || !FollowsLanguage(p.Key)))];

    private void FollowAnswers()
    {
        if (_pickedPatchTargets) return;
        var shared = SharedFiles().Select(p => p.Value.Mod.Id).ToHashSet();
        if (shared.Count == 0 && _patchFor.Count == 0 && _existing is not null) shared.Add(_existing.Id);
        foreach (var target in PatchTargets) target.Follow(shared.Contains(target.Mod.Id));
    }

    private List<ModPackage> PatchedMods => [.. PatchTargets.Where(t => t.IsPicked).Select(t => t.Mod)];

    public string PatchTitle => PatchedMods is { Count: > 0 } mods ? Trf($"作为{Names(mods)}的补丁导入") : Tr("作为补丁导入");

    /// <summary>What it means for the mods it is for. How many files that concerns comes last.</summary>
    public string PatchHint
    {
        get
        {
            var mods = PatchedMods;
            if (mods.Count == 0) return NeedsPatchTarget ? Tr("还没有选是哪个 Mod 的补丁。") : Tr("现在选中的内容和 Mod 库里的 Mod 没有同名的文件。");
            var text = Trf($"{Names(mods)}保留不变。和补丁一起启用时，两个都改到的内容用优先级高的，新导入的优先级最高；停用补丁就换回原来的。");
            var shared = SharedFiles().Where(p => mods.Any(m => m.Id == p.Value.Mod.Id)).ToList();
            var off = shared.Where(p => !p.Value.Enabled).Select(p => p.Value.Mod).DistinctBy(m => m.Id).ToList();
            if (off.Count > 0) text = Append(text, Trf($"{Names(off)}现在没有启用。"));
            return shared.Count == 0 ? text : Append(text, Trf($"同名的文件有 {shared.Count} 个。"));
        }
    }

    /// <summary>What was found goes together with the other answers and may be nothing for now. Otherwise only the player can say.</summary>
    private bool NeedsPatchTarget => PatchedMods.Count == 0 && (_pickedPatchTargets || _patchFor.Count == 0);

    private static string Names(IEnumerable<ModPackage> mods) => string.Join(Tr("、"), mods.OrderBy(m => m.Name, StringComparer.CurrentCulture).Select(m => Trf($"“{m.Name}”")));

    private ImportChoices WithPatchTargets(ImportChoices choices)
    {
        var mods = PatchedMods.Select(m => m.Id).ToList();
        // The one the window is about stands for its whole page, as long as the player did not pick.
        var first = _pickedPatchTargets ? mods.FirstOrDefault() : _existing is not null && mods.Contains(_existing.Id) ? _existing.Id : Guid.Empty;
        return choices with { PatchOf = first == Guid.Empty ? null : first, AlsoPatchOf = [.. mods.Where(m => m != first)], PatchOfOnly = _pickedPatchTargets };
    }

    private bool _existingChanged;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(AddAsNew), nameof(AddAsPatch), nameof(UpdatesExisting), nameof(IsNameEditable), nameof(ImportText), nameof(NameError), nameof(HasNameError))]
    private bool _replaceExisting;

    /// <summary>A mod of its own that has nothing to do with the one in the library.</summary>
    public bool AddAsNew
    {
        get => !ReplaceExisting && !_mustChoose && !_asPatch;
        set => Choose(value, AddAsNew, patch: false);
    }

    /// <summary>Also a mod of its own, but one that belongs behind the others and says so in its name.</summary>
    public bool AddAsPatch
    {
        get => !ReplaceExisting && !_mustChoose && _asPatch;
        set => Choose(value, AddAsPatch, patch: true);
    }

    /// <summary>Radio buttons also report being switched off; the one that is switched on says all there is to know.</summary>
    private void Choose(bool value, bool now, bool patch)
    {
        if (!value || now) return;
        _mustChoose = false;
        _asPatch = patch;
        NameAsPatch(patch);
        if (ReplaceExisting) ReplaceExisting = false;
        ShowChoice();
    }

    /// <summary>Two entries of one name could not be told apart in the list. A name the player typed is left alone.</summary>
    private void NameAsPatch(bool patch)
    {
        if (!patch && _nameWithoutPatch is { } before && Name == Trf($"{before}（补丁）")) Name = before;
        if (patch && _existing is not null && string.Equals(Name.Trim(), _existing.Name.Trim(), StringComparison.OrdinalIgnoreCase))
        {
            _nameWithoutPatch = Name.Trim();
            Name = Trf($"{_nameWithoutPatch}（补丁）");
        }
    }

    public bool UpdatesExisting => _updateTarget is not null && ReplaceExisting;

    // ---- content ----

    public IReadOnlyList<NoticeViewModel> Issues { get; }
    public bool HasIssues => Issues.Count > 0;
    /// <summary>Also for the update of a patch that follows the voices, when the archive was recognised as that one only now.</summary>
    private bool AsksAsPatch => AddAsPatch || (UpdatesExisting && _updateTarget!.Mod.FollowsLanguage);

    /// <summary>Others for a patch, see <see cref="IImportSession.PatchVariants"/>.</summary>
    public IReadOnlyList<VariantGroupViewModel> Groups { get; private set; }
    public bool HasGroups => ShowForm && Groups.Count > 0;
    public IReadOnlyList<VoiceQuestionViewModel> VoiceQuestions { get; }
    public bool HasVoiceQuestions => ShowForm && VoiceQuestions.Count > 0;

    /// <summary>What will be imported, in plain words.</summary>
    public string Summary { get; private set; } = string.Empty;

    /// <summary>Number of files that end up in the game with the current answers.</summary>
    public int InstallCount { get; private set; }

    public string FileListLabel { get; }
    public bool HasFiles => _analysis.Files.Count > 0;

    // ---- buttons ----

    /// <summary>Why the import button is disabled; null when everything is answered.</summary>
    public string? BlockReason { get; private set; }

    public bool HasBlockReason => BlockReason is not null && !IsNothingInstallable;
    public Tone BlockTone => IsBlocked ? Tone.Danger : Tone.Warning;
    public bool CanImport => BlockReason is null;
    public string ImportText => IsLoader ? _replacesLoader ? Tr("替换") : Tr("保存") : UpdatesExisting ? Tr("更新") : Tr("导入");
    public string CancelText => IsNothingInstallable ? Tr("关闭") : Tr("取消");

    /// <summary>Null = cancelled.</summary>
    public event Action<ImportDecision?>? CloseRequested;

    [RelayCommand(CanExecute = nameof(CanImport))]
    private void Import()
    {
        if (CheckExisting()) CloseRequested?.Invoke(BuildDecision());
    }

    /// <summary>False when the archive belongs to another mod than the one shown; that one is shown now, and nothing is imported yet.</summary>
    private bool CheckExisting()
    {
        var found = _findExisting();
        if (found?.Id == _existing?.Id) return true;
        _existing = found;
        // Only the hash can find another one this late, and that means the very same archive.
        _relation = ExistingRelation.SameMod;
        _existingChanged = found is not null;
        // No preselected answer: a double click on the button must not confirm what nobody has read.
        _mustChoose = found is not null;
        ReplaceExisting = false;
        OnPropertyChanged(nameof(HasExisting));
        OnPropertyChanged(nameof(ExistingText));
        if (found is not null)
        {
            var target = new UpdateTarget(found);
            UpdateTargets = [target, .. UpdateTargets.Where(t => t.Mod.Id != found.Id)];
            _updateTarget = target;
            PatchTargets = [.. UpdateTargets.Select(t => PatchTargets.FirstOrDefault(p => p.Mod.Id == t.Mod.Id) ?? new PatchTargetViewModel(t.Mod, OnPatchTargetPicked))];
            _pickedPatchTargets = false;
            OnPropertyChanged(nameof(UpdateTargets));
            // The list on screen has kept the old one, and may have said so.
            _updateTarget = target;
            OnPropertyChanged(nameof(UpdateTarget));
            OnPropertyChanged(nameof(PatchTargets));
            _recognised = _recognised.Append(found.Id).ToHashSet();
            ShowPatchTargets();
        }
        ShowTarget();
        OnPropertyChanged(nameof(UpdateRow));
        OnPropertyChanged(nameof(PatchRow));
        OnPropertyChanged(nameof(AddRow));
        ShowChoice();
        return false;
    }

    private void ShowChoice()
    {
        OnPropertyChanged(nameof(AddAsNew));
        OnPropertyChanged(nameof(AddAsPatch));
        ShowPatchTargets();
        OnPropertyChanged(nameof(HasImportKinds));
        OnPropertyChanged(nameof(HasMore));
        OnPropertyChanged(nameof(UpdatesExisting));
        OnPropertyChanged(nameof(IsNameEditable));
        OnPropertyChanged(nameof(ImportText));
        Recompute();
    }

    [RelayCommand]
    private void Cancel() => CloseRequested?.Invoke(null);

    /// <summary>The answers as the manager needs them. Only meaningful while <see cref="CanImport"/> is true.</summary>
    public ImportDecision BuildDecision()
    {
        // For the tools themselves there is nothing to choose.
        if (IsLoader)
        {
            var trusted = AsksForTrust && Trust;
            var choices = ImportChoices.Defaults(_analysis);
            return new ImportDecision(LoaderName switch
            {
                Ronbank => choices with { TrustBankLoader = trusted },
                ReShade => choices with { TrustReShade = trusted },
                _ => choices with { UseBundledLoader = true },
            }, null);
        }
        var name = UpdatesExisting ? UpdatedName : Name.Trim();
        var answers = AddAsPatch ? WithPatchTargets(Answers(name)) : Answers(name);
        return new ImportDecision(answers with { TrustGameDll = InstallsDll && Trust, UseBundledLoader = CanUseBundledLoader && UseBundledLoader, AsPatch = UpdatesExisting ? null : AddAsPatch ? true : _looksLikePatch ? false : null }, UpdatesExisting ? _updateTarget!.Mod.Id : null);
    }

    private ImportChoices Answers(string name) => new(name,
        Groups.ToDictionary(g => g.Id, g => (IReadOnlySet<string>)g.SelectedIds.ToHashSet()),
        VoiceQuestions.Where(q => q.Error is null && !q.IsEmpty).ToDictionary(q => q.Id, q => q.NormalizedFolder));

    // ---- the answers that are not picked ----

    /// <summary>What every profile can switch to later.</summary>
    private KeepPlan _keep = KeepPlan.Nothing;

    /// <summary>Source and destination of every file with the answers given so far.</summary>
    public FileListViewModel CreateFileList()
    {
        var installed = new List<FileListRow>();
        var skipped = new List<FileListRow>();
        var hasPak = false;
        IReadOnlyList<PlannedFile>? toolFiles = LoaderName switch { Ronbank => _analysis.BankLoader?.Files, ReShade => _analysis.ReShade is { } found ? [found.Dll] : null, _ => _analysis.Loader?.Files };
        var loaderTargets = IsLoader ? toolFiles?.Where(f => f.Target is not null).DistinctBy(f => f.SourcePath).ToDictionary(f => f.SourcePath, f => f.Target!, StringComparer.Ordinal) : null;
        foreach (var file in _analysis.Files)
        {
            var source = Format.ArchivePath(file.SourcePath);
            var size = Format.Size(file.Size);
            if (loaderTargets is not null && loaderTargets.TryGetValue(file.SourcePath, out var loaderTarget))
            {
                installed.Add(new FileListRow(source, Format.TargetPath(loaderTarget), true, size));
            }
            else if (file.SettingsFor is not null)
            {
                skipped.Add(new FileListRow(source, Tr("启用这个 Mod 时，UE4SS 用这份设置"), false, size));
            }
            else if (file.AskedPlace is not null && !IsIncluded(file.SourcePath))
            {
                skipped.Add(new FileListRow(source, Tr("不安装：没有选中，以后可以换"), false, size));
            }
            else if (file.AskedPlace is not null)
            {
                skipped.Add(new FileListRow(source, _asksForPlace ? Tr("启用这个 Mod 时问你放哪里") : Tr("启用这个 Mod 时再问你装不装"), false, size));
            }
            else if (!IsModFile(file))
            {
                skipped.Add(new FileListRow(source, WhyNot(file, source), false, size));
            }
            else if (!IsIncluded(file.SourcePath))
            {
                skipped.Add(new FileListRow(source, _keep.InLibrary.Contains(file.SourcePath) ? Tr("不安装：没有选中，以后可以换") : Tr("不安装：没有选中"), false, size));
            }
            else if (_questionByPath.TryGetValue(file.SourcePath, out var question))
            {
                if (question.IsEmpty)
                    skipped.Add(new FileListRow(source, VoiceGroups.NotYet.TrimEnd('。', '.'), false, size));
                else if (question.Error is null)
                    installed.Add(new FileListRow(source, VoiceTarget(file, question), true, size));
                else
                    skipped.Add(new FileListRow(source, Tr("位置未定：还没有填好角色文件夹"), false, size));
            }
            else if (file.Target is null)
            {
                skipped.Add(new FileListRow(source, WhyNot(file, source), false, size));
            }
            else
            {
                hasPak |= file.Kind == FileKind.Pak;
                installed.Add(new FileListRow(source, DisplayTarget(file), true, size));
            }
        }

        installed.Sort((a, b) => string.Compare(a.Outcome, b.Outcome, StringComparison.OrdinalIgnoreCase));
        skipped.Sort((a, b) => string.Compare(a.Source, b.Source, StringComparison.OrdinalIgnoreCase));
        var summary = IsLoader ? Trf($"共 {Format.Files(installed.Count + skipped.Count)}。有启用的 Mod 需要 {LoaderName} 时，{Format.Count(installed.Count)} 个会放进游戏。")
            : skipped.Count == 0
            ? Trf($"共 {Format.Files(installed.Count)}，启用并应用后都会放进游戏。")
            : Trf($"共 {Format.Files(installed.Count + skipped.Count)}：{Format.Count(installed.Count)} 个在启用并应用后放进游戏，{Format.Count(skipped.Count)} 个不会。");
        var note = hasPak ? Tr("路径里的“…”是按加载顺序自动编号的文件夹，启用后才确定。") : null;
        return new FileListViewModel(summary, note, [.. installed, .. skipped]);
    }

    partial void OnNameChanged(string value)
    {
        _nameEdited = true;
        OnPropertyChanged(nameof(NameError));
        OnPropertyChanged(nameof(HasNameError));
        Recompute();
    }

    partial void OnReplaceExistingChanged(bool value)
    {
        if (value) _mustChoose = false;
        ShowPatchTargets();
        Recompute();
    }

    /// <summary>The same rule the analyzer applies: every group that lists the file must have an option with it selected.</summary>
    private bool IsIncluded(string path) => !_optionsByPath.TryGetValue(path, out var groups) || groups.All(options => options.Any(o => o.IsSelected));

    /// <summary>Kept for a voice pack that may be off now, which is as it should be.</summary>
    private bool FollowsLanguage(string path) => _optionsByPath.TryGetValue(path, out var groups) && groups.Any(options => options.Any(o => o is { IsSelected: true, FollowsLanguage: true }));

    private string WhyNot(PlannedFile file, string source) =>
        Tr("不安装：") + (_gameFiles.Contains(file.SourcePath) ? Tr("游戏自带文件的副本")
            : file.Refused is { } refused ? Refusals.Why([(file.SourcePath, refused)], refused.OnlyAPart) : Format.NotInstalledReason(source, file.Kind));

    private bool WillInstall(PlannedFile file) =>
        IsModFile(file) && IsIncluded(file.SourcePath) && (file.Target is not null || (_questionByPath.TryGetValue(file.SourcePath, out var question) && !question.IsEmpty));

    /// <summary>Voices that would go into the game if somebody said whose they are. They are worth importing without.</summary>
    private bool HasOpenVoices => VoiceQuestions.Any(q => q is { IsApplicable: true, IsEmpty: true });

    private void Recompute()
    {
        var shown = AsksAsPatch ? _patch : _plain;
        if (!ReferenceEquals(Groups, shown.Groups))
        {
            (Groups, _optionsByPath) = shown;
            OnPropertyChanged(nameof(Groups));
        }
        foreach (var question in VoiceQuestions) question.IsApplicable = question.SourcePaths.Any(IsIncluded);
        FollowAnswers();
        OnPropertyChanged(nameof(PatchTitle));

        var installed = _analysis.Files.Where(WillInstall).ToList();
        InstallCount = installed.Count;
        Summary = _keepsOnly && installed.Count == 0 ? Tr("会存进 Mod 库，但里面没有能装进游戏的文件，启用后也不会有效果。") : _asksLater && installed.Count == 0
            ? Tr("会存进 Mod 库。里面有要先问你的文件，启用时会问。") : HasOpenVoices && installed.Count == 0
            ? Tr("会存进 Mod 库。语音还没选角色，暂时不会装进游戏。") : installed.Count == 0
            ? Tr("现在没有选中任何可以安装的内容。")
            : Trf($"{(UpdatesExisting ? Tr("更新后包含") : Tr("将导入"))} {Format.Kinds(installed)}，共 {Format.Size(installed.Sum(f => f.Size))}。");
        BlockReason = FindBlockReason();
        _keep = HasGroups ? ModChoices.Plan(AsksAsPatch ? _patchAnalysis : _analysis, Answers(Name)) : KeepPlan.Nothing;

        OnPropertyChanged(nameof(InstallCount));
        OnPropertyChanged(nameof(Summary));
        OnPropertyChanged(nameof(BlockReason));
        OnPropertyChanged(nameof(HasBlockReason));
        OnPropertyChanged(nameof(CanImport));
        OnPropertyChanged(nameof(PatchHint));
        OnPropertyChanged(nameof(AsksForTrust));
        ImportCommand.NotifyCanExecuteChanged();
    }

    private string? FindBlockReason()
    {
        if (IsLoader) return AsksForTrust && !Trust ? Tr("要保存的话，先勾选上面那一项。") : null;
        if (IsNothingInstallable) return Tr("这个压缩包里没有可以安装的内容。");
        if (IsBlocked) return Tr("有问题需要先解决，原因见上面标着“无法导入”的说明。");
        if (_mustChoose) return Trf($"请选择更新“{ExistingName}”，还是作为补丁包或另一个 Mod 添加。");
        if (ReplaceExisting && _updateTarget is null) return Tr("请选要更新哪个 Mod。");
        if (AddAsPatch && NeedsPatchTarget) return Tr("请选这是哪个 Mod 的补丁。");
        if (IsNameEditable && string.IsNullOrWhiteSpace(Name)) return Tr("请填写名称。");
        foreach (var group in Groups)
            if (group.IsMissing) return Trf($"请先在“{group.Title}”里选一项。");
        foreach (var question in VoiceQuestions)
        {
            if (!question.IsApplicable || question.Error is null) continue;
            return Tr("角色文件夹的名称不能用，请修改。");
        }
        if (InstallCount == 0 && !_keepsOnly && !_asksLater && !HasOpenVoices) return Tr("请至少选中一项要安装的内容。");
        return null;
    }

    /// <summary>
    /// Most important first. Inside one severity the voice warning leads, because it changes what the player hears and
    /// nothing in the game explains it; otherwise the order the analysis gave is kept (OrderBy is stable).
    /// </summary>
    private List<NoticeViewModel> BuildIssues(PackageAnalysis analysis, AnalysisIssue? nothing)
    {
        // The check box says more than the remark that UE4SS is included. About code there is one sentence, once.
        var code = analysis.Issues.FirstOrDefault(i => i.Code == IssueCode.ContainsCode);
        var issues = analysis.Issues.Where(issue => !ReferenceEquals(issue, nothing)
            && !(CanUseBundledLoader && issue.Code == IssueCode.BundledUe4ss)
            && (issue.Code != IssueCode.ContainsCode || ReferenceEquals(issue, code))).ToList();
        if (IsNormal && code is null && analysis.Files.Any(f => f.Kind == FileKind.Ue4ssMod && f.Target is not null))
            issues.Add(new AnalysisIssue(IssueSeverity.Info, IssueCode.ContainsCode, Tr("这个 Mod 含有会在你电脑上运行的代码，请只使用你信任的来源。"), []));
        if (IsNormal && issues.All(i => i.Code != IssueCode.VoiceReplacesCharacter)
            && analysis.Files.Any(f => f.Kind == FileKind.VoiceOver && (f.Target is not null || _questionByPath.ContainsKey(f.SourcePath))))
        {
            issues.Add(new AnalysisIssue(IssueSeverity.Warning, IssueCode.VoiceReplacesCharacter,
                Tr("这个语音包里没有的台词，在游戏里不会有声音，不会用原版语音代替。"), []));
        }

        if (_asksForTool)
            issues.Add(new AnalysisIssue(IssueSeverity.Warning, IssueCode.ContainsCode, Tr("没有核对过这个版本，它会在游戏里运行代码。"), []));

        var result = issues
            .OrderByDescending(issue => issue.Severity)
            .ThenByDescending(issue => issue.Code == IssueCode.VoiceReplacesCharacter)
            .Select(issue => (NoticeViewModel)new IssueViewModel(issue))
            .ToList();
        if (IsNormal && analysis.Files.Any(f => f.Kind == FileKind.WorldGenSave && f.Target is not null))
            result.Add(new NoticeViewModel(Tone.Info, Tr("说明："), Tr("里面有地图缓存，不是你的游戏进度；它要和地图版本一致，否则地图可能出问题。"), []));
        return result;
    }

    private static string VoiceTarget(PlannedFile file, VoiceQuestionViewModel question)
    {
        var source = Format.ArchivePath(file.SourcePath);
        var prefix = question.SourceFolder.Length == 0 ? string.Empty : question.SourceFolder + "/";
        // Sub folders below the question's folder are kept; a file from elsewhere keeps only its name.
        var relative = prefix.Length > 0 && source.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
            ? source[prefix.Length..]
            : prefix.Length == 0 ? source : source[(source.LastIndexOf('/') + 1)..];
        return Format.TargetPath(TargetRoot.Game, $"{GameFolders.VoiceMod}/{question.NormalizedFolder}/{relative}");
    }

    private static string DisplayTarget(PlannedFile file)
    {
        var target = file.Target!;
        var path = target.RelativePath;
        const string managed = GameFolders.ManagedPaks + "/";
        // The ordered folder (0001-Name) does not exist before the mod is enabled.
        if (file.Kind == FileKind.Pak && target.Root == TargetRoot.Game && path.StartsWith(managed, StringComparison.OrdinalIgnoreCase))
            path = managed + "…/" + path[managed.Length..];
        return Format.TargetPath(target.Root, path);
    }

    private static string BuildSourceLine(PackageAnalysis analysis, IReadOnlyList<string>? sourcePaths)
    {
        var file = analysis.Source.OriginalFileName;
        if (string.IsNullOrWhiteSpace(file) && sourcePaths is { Count: > 0 })
        {
            var first = FileName(sourcePaths[0]);
            file = sourcePaths.Count == 1 ? first : Trf($"{first} 等 {Format.Count(sourcePaths.Count)} 项");
        }
        var version = string.IsNullOrWhiteSpace(analysis.SuggestedVersion) ? analysis.Source.NexusVersion : analysis.SuggestedVersion;
        var parts = new List<string>();
        if (!string.IsNullOrWhiteSpace(file)) parts.Add(Tr("来自 ") + file);
        if (!string.IsNullOrWhiteSpace(version)) parts.Add(Tr("版本 ") + version);
        return string.Join(" · ", parts);
    }

    // Path.GetFileName only knows the separators of the machine it runs on; these paths come from Windows.
    private static string FileName(string path)
    {
        var trimmed = path.TrimEnd('/', '\\');
        return trimmed[(trimmed.LastIndexOfAny(['/', '\\']) + 1)..];
    }
}
