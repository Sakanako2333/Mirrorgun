using RonMods.Contracts;

namespace RonMods.Analysis;

/// <summary>Decides, file by file, what the content of a mod archive is and where it goes. Reads nothing from disk.</summary>
public sealed class PackageAnalyzer : IPackageAnalyzer
{
    public PackageAnalysis Analyze(PackageListing listing)
    {
        ArgumentNullException.ThrowIfNull(listing);
        var (name, version, source) = SourceNames.Parse(listing.SourceName);
        var items = Classifier.Classify(listing, name, out var scripts, out var namedFolder);

        var questions = VoiceQuestions(items, name);
        var variants = Variants.Build(items, out var collidingPaths, out var doubtfulPaths);
        variants.AddRange(Variants.Originals(items, variants.Count));

        var installable = items.Any(i => i.Target is not null || i.LooseVoiceFolder is not null);
        var wrongPackage = installable ? null : ScriptScan.WrongPackage(items, listing.SourceName);
        var loader = wrongPackage is null ? scripts.Loader(items) : null;
        var loaderOnly = !installable && loader is { Complete: true };
        // A build newer than this program is not in its list, but the official file has the number in its name.
        if (loaderOnly && loader!.Version is null) loader = loader with { Version = Ue4ssPaths.VersionOfFile(listing.SourceName) };
        var bankLoader = BankLoader(items);
        var bankLoaderOnly = !installable && !loaderOnly && wrongPackage is null && bankLoader is not null;
        if (bankLoaderOnly) name = "ronbank";
        var reShade = items.FirstOrDefault(i => i.Kind == FileKind.ReShadeCore && i.Path == listing.ReShadeDll) is { } dll
            ? new BundledReShade(new PlannedFile(dll.Path, dll.Entry.Size, FileKind.ReShadeCore, InstallTarget.Create(TargetRoot.Game, ReShadePaths.Dll))) : null;
        // With add-ons the archive is about them, and it brings the build that is not meant for playing with others.
        var reShadeOnly = !installable && !loaderOnly && !bankLoaderOnly && wrongPackage is null && reShade is not null && !items.Any(Classifier.IsReShadeAddOn);
        if (reShadeOnly) name = "ReShade";
        var modsTxt = scripts.ModsTxt(items);
        // Only with something to install: UE4SS on its own has settings as well, and those are its own.
        var settings = installable ? Ue4ssSettings.Find(items.Where(i => i.Kind == FileKind.Ue4ssCore || i.Path == ModDocuments.OwnGuideName).Select(i => i.Path)) : new Dictionary<string, Ue4ssLayout>();
        var issues = Issues.Build(items, listing.Rejected ?? [], collidingPaths, doubtfulPaths,
            new Issues.Ue4ssFacts(loader, loaderOnly, wrongPackage, modsTxt, scripts.HasGameProgram, namedFolder) { Settings = settings }, bankLoaderOnly, reShadeOnly);

        var files = items.Select(i => new PlannedFile(i.Path, i.Entry.Size, i.Kind, i.Target ?? i.OriginalTarget) { LooksOriginal = i.LooksOriginal, Crc = i.Entry.Crc, BundledScript = i.BundledScript, Refused = i.Refused, AskedPlace = i.AskedPlace, BesideRefused = i.BesideRefused, SettingsFor = settings.TryGetValue(i.Path, out var layout) ? layout : null }).ToList();
        return new PackageAnalysis(name, version, source, files, variants, questions, issues)
        {
            Loader = loader,
            IsLoaderOnly = loaderOnly,
            BankLoader = bankLoader,
            IsBankLoaderOnly = bankLoaderOnly,
            ReShade = reShade,
            IsReShadeOnly = reShadeOnly,
            ModsTxtPath = modsTxt,
            NamedScriptFolder = namedFolder,
            NamedScriptFolderInFull = FolderlessScript.FullName(listing.SourceName, namedFolder),
        };
    }

    public IReadOnlyList<ModFile> Resolve(PackageAnalysis analysis, ImportChoices choices)
    {
        ArgumentNullException.ThrowIfNull(analysis);
        ArgumentNullException.ThrowIfNull(choices);
        var selectedOptions = choices.SelectedOptions ?? new Dictionary<string, IReadOnlySet<string>>();
        var voiceFolders = choices.VoiceFolders ?? new Dictionary<string, string>();

        foreach (var key in selectedOptions.Keys)
            if (analysis.Variants.All(v => v.Id != key)) throw new ImportChoiceException(Trf($"选择里有这个 mod 没有的选项组“{key}”。请重新打开导入窗口再选一次。"));
        foreach (var key in voiceFolders.Keys)
            if (analysis.VoiceQuestions.All(q => q.Id != key)) throw new ImportChoiceException(Trf($"选择里有这个 mod 没有的语音问题“{key}”。请重新打开导入窗口再选一次。"));

        // A file is left out as soon as one group lists it and none of the ticked options of that group contains it.
        var excluded = new HashSet<string>(StringComparer.Ordinal);
        var languages = new Dictionary<string, FileLanguage>(StringComparer.Ordinal);
        foreach (var group in analysis.Variants)
        {
            if (!selectedOptions.TryGetValue(group.Id, out var picked) || picked is null)
                throw new ImportChoiceException(Trf($"还没有为“{group.Title}”做出选择。"));
            foreach (var id in picked)
                if (group.Options.All(o => o.Id != id)) throw new ImportChoiceException(Trf($"“{group.Title}”里没有选项“{id}”。请重新选择。"));
            if (group.Mode == SelectionMode.ExactlyOne && picked.Count != 1)
                throw new ImportChoiceException(picked.Count == 0 ? Trf($"“{group.Title}”需要选一个。") : Trf($"“{group.Title}”只能选一个。"));

            var kept = new HashSet<string>(StringComparer.Ordinal);
            foreach (var option in group.Options)
                if (picked.Contains(option.Id)) kept.UnionWith(option.SourcePaths);
            foreach (var option in group.Options)
                foreach (var path in option.SourcePaths)
                    if (!kept.Contains(path)) excluded.Add(path);
            if (group.Options.Any(o => o.FollowsLanguage && picked.Contains(o.Id)))
                foreach (var option in group.Options.Where(o => o.Language is not null))
                    foreach (var path in option.SourcePaths) languages[path] = new FileLanguage(group.Id, option.Language!);
        }

        var voiceTargets = new Dictionary<string, InstallTarget>(StringComparer.Ordinal);
        foreach (var question in analysis.VoiceQuestions)
        {
            // Without an answer they only go into the library. It can be given any time later, see VoiceGroup.
            if (!voiceFolders.TryGetValue(question.Id, out var folder) || string.IsNullOrWhiteSpace(folder)) continue;
            if (VoiceGroups.CleanFolder(folder) is not { } safeFolder)
                throw new ImportChoiceException(Trf($"“{folder.Trim()}”不能用作角色文件夹的名字。请只填文件夹名，不要带路径或特殊符号。"));
            safeFolder = CharacterFolder(safeFolder);
            foreach (var path in question.SourcePaths) voiceTargets[path] = VoiceGroups.PlaceOf(safeFolder, path);
        }

        // The same shader twice, in the parts that were picked: one is enough.
        excluded.UnionWith(analysis.Files.Where(f => f is { Kind: FileKind.ReShadeShader, Target: not null } && !excluded.Contains(f.SourcePath))
            .GroupBy(f => f.Target!.Key).Where(g => g.Count() > 1 && Variants.IsSameContent(g.Select(f => (f.Size, f.Crc)))).SelectMany(g => g.OrderBy(f => f.SourcePath, StringComparer.Ordinal).Skip(1)).Select(f => f.SourcePath).ToList());

        var result = new List<ModFile>(analysis.Files.Count);
        var taken = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var file in analysis.Files)
        {
            var target = file.Target ?? voiceTargets.GetValueOrDefault(file.SourcePath);
            // A copy of a game file, UE4SS itself, ronbank and ReShade keep their kind but have no place to go: never part of the install.
            var selected = !excluded.Contains(file.SourcePath) && !(target is null && file.Kind.CanDeploy());
            var language = languages.GetValueOrDefault(file.SourcePath);
            // Only one language is in the game at a time.
            if (selected && target is not null && !taken.TryAdd(target.Key + language?.Language, file.SourcePath))
                throw new ImportChoiceException(Trf($"“{file.SourcePath}”和“{taken[target.Key + language?.Language]}”会装到游戏里的同一个位置（{target.RelativePath}）。请只保留其中一个。"));
            result.Add(new ModFile(file.SourcePath, file.Kind, target, file.Size, selected && file.Refused is null) { LooksOriginal = file.LooksOriginal, Language = selected ? language : null, Refused = file.Refused, AskedPlace = file.AskedPlace, KindUnplaced = file.AskedPlace is null ? default : file.Kind, BesideRefused = file.BesideRefused, SettingsFor = excluded.Contains(file.SourcePath) ? null : file.SettingsFor });
        }
        return result;
    }

    public string CharacterFolder(string name) => VoiceCharacters.TryGet(name, out var stock) ? stock : name;

    private static BundledBankLoader? BankLoader(List<Item> items)
    {
        PlannedFile? File(string name, string target) => items.FirstOrDefault(i => i.Kind == FileKind.BankLoader && i.LowerName == name) is { } item
            ? new PlannedFile(item.Path, item.Entry.Size, FileKind.BankLoader, InstallTarget.Create(TargetRoot.Game, target)) : null;
        if (File(RonbankPaths.DllName, RonbankPaths.Dll) is not { } dll) return null;
        return new BundledBankLoader(File(RonbankPaths.SettingsName, RonbankPaths.Settings) is { } settings ? [dll, settings] : [dll]);
    }

    private static List<VoiceFolderQuestion> VoiceQuestions(List<Item> items, string modName)
    {
        var questions = new List<VoiceFolderQuestion>();
        foreach (var folder in items.Where(i => (i.LooseVoiceFolder ?? i.OriginalVoiceFolder) is not null).GroupBy(i => (i.LooseVoiceFolder ?? i.OriginalVoiceFolder)!, StringComparer.OrdinalIgnoreCase)
                     .OrderBy(g => g.All(i => i.LooksOriginal)).ThenBy(g => g.Key, NaturalComparer.Instance))
        {
            questions.Add(new VoiceFolderQuestion(
                $"q{questions.Count + 1}",
                folder.Key,
                folder.Select(i => i.Path).ToList(),
                SuggestCharacters(folder.Key + "/" + modName)));
        }
        return questions;
    }

    /// <summary>Stock character names that appear in the folder or mod name as whole words, longest first.</summary>
    private static List<string> SuggestCharacters(string text)
    {
        var found = new List<(string Name, int Position)>();
        foreach (var name in VoiceCharacters.All)
        {
            var from = 0;
            while (from < text.Length)
            {
                var at = text.IndexOf(name, from, StringComparison.OrdinalIgnoreCase);
                if (at < 0) break;
                var end = at + name.Length;
                if ((at == 0 || !char.IsLetterOrDigit(text[at - 1])) && (end == text.Length || !char.IsLetterOrDigit(text[end])))
                {
                    found.Add((name, at));
                    break;
                }
                from = at + 1;
            }
        }
        var result = found.OrderByDescending(f => f.Name.Length).ThenBy(f => f.Position).Select(f => f.Name).ToList();
        if (!result.Contains("SWATJudge") && text.Contains("judge", StringComparison.OrdinalIgnoreCase)) result.Add("SWATJudge");
        return result.Take(5).ToList();
    }
}
