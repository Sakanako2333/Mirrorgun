using System.Text.RegularExpressions;
using RonMods.Contracts;

namespace RonMods.Analysis;

/// <summary>
/// Finds the choices in an archive. A file is installed only when, in every group that lists it, an option
/// that contains it is selected; that lets independent questions (which folder, which strength) combine.
/// </summary>
internal static partial class Variants
{
    private sealed record Option(string Title, List<Item> Files, bool OffByDefault = false, string? Language = null);

    private sealed class Group
    {
        public required string Title { get; init; }
        public required SelectionMode Mode { get; init; }
        public List<Option> Options { get; } = [];
        public int DefaultIndex { get; set; }
        /// <summary>The options may exclude each other, but that could not be told for sure.</summary>
        public bool Doubtful { get; init; }
        /// <summary>
        /// Only their names look like versions of one thing; nothing keeps them from being in the game together. So one of them is ticked to
        /// start with, like for a real choice, and the player may tick more.
        /// </summary>
        public bool Guessed { get; init; }
    }

    /// <summary>Where a file sits relative to the "pick one folder" choice it belongs to.</summary>
    private sealed class Placement
    {
        public string Base = "";
        public string Root = "";
        /// <summary>The choice this file belongs to already offers "none of these".</summary>
        public bool CanBeLeftOut;
    }

    private sealed record Slot(string Name, string Stem, string Dir, List<Item> Files);

    [GeneratedRegex(@"(choose|pick|select|use|install)\s*(only\s*)?(one|1)\b|only\s*(one|1)\b|\bone\s*only\b|[选選]一|只能?[装用选選裝]一", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    public static partial Regex ChooseOneNote();

    [GeneratedRegex(@"^\W*(optional|options?|add-?ons?|extras?|可选|可選)(?![a-z])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    public static partial Regex OptionalFolder();

    [GeneratedRegex(@"^(core|main|base|required|必装|必选)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex RequiredName();

    // "[Main File] MultiCam Armory", "Core", "Required files".
    [GeneratedRegex(@"^\W*(core|main|base|required|必装|必选)(?![a-z])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex RequiredFolder();

    public static string NoneTitle => Tr("都不装");

    [GeneratedRegex(@"\b(default|normal|standard|recommended|main)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex DefaultTitle();

    [GeneratedRegex(@"original|vanilla|unmodded|stock|backup|原版|备份", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex StockCopyTitle();

    public static List<VariantGroup> Build(List<Item> items, out List<string> collidingPaths, out List<string> doubtfulPaths)
    {
        collidingPaths = [];
        doubtfulPaths = [];
        var groups = new List<Group>();
        // One language is always on. What may do nothing without its dll must start off, so it is offered with the optional parts.
        var sets = LanguageFolders.Find([.. items.Where(i => i.BesideRefused is null)]);
        var spoken = sets.SelectMany(s => s.Choices).SelectMany(c => c.Files).ToHashSet();
        var others = items.Where(i => !spoken.Contains(i)).ToList();
        foreach (var set in sets)
        {
            var group = new Group { Title = set.What.Length > 0 ? Trf($"选择一种语言：{set.What}") : Tr("选择一种语言"), Mode = SelectionMode.ExactlyOne };
            foreach (var choice in set.Choices)
            {
                var language = ModLanguage.DisplayName(choice.Language);
                group.Options.Add(new Option(choice.Name.Length > 0 ? Trf($"{language}（{choice.Name}）") : language, choice.Files, Language: choice.Language));
            }
            if (sets.Count > 1 || others.Any(i => i.Target is not null || i.LooseVoiceFolder is not null)) group.Options.Add(new Option(NoneTitle, []));
            groups.Add(group);
        }
        groups.AddRange(Choices(others, collidingPaths, doubtfulPaths));
        // What is left to choose inside one language. A list where everything is ticked anyway would only be noise.
        foreach (var choice in sets.SelectMany(s => s.Choices))
            groups.AddRange(Choices(choice.Files, collidingPaths, doubtfulPaths).Where(g => g.Mode == SelectionMode.ExactlyOne || g.Guessed || g.Options.Any(o => o.OffByDefault)));

        var result = new List<VariantGroup>();
        foreach (var group in groups)
        {
            var id = $"g{result.Count + 1}";
            var options = group.Options.Select((o, index) => new VariantOption(
                $"{id}.o{index + 1}",
                o.Title,
                o.Files.Select(f => f.Path).ToList(),
                group.Mode == SelectionMode.ExactlyOne || group.Guessed ? index == group.DefaultIndex : !o.OffByDefault) { Language = o.Language }).ToList();
            result.Add(new VariantGroup(id, group.Title, group.Mode, options) { LooksExclusive = group.Guessed });
        }
        return result;
    }

    // ---- copies of the game's files that the author keeps ----

    /// <summary>
    /// What <see cref="Item.LooksOriginal"/>: by its name it is no part of the mod, but a name can deceive. Off at first; where the mod has a file
    /// for the same place, one of the two. Made after all other questions, which know nothing of these files.
    /// </summary>
    public static IEnumerable<VariantGroup> Originals(List<Item> items, int before)
    {
        var originals = items.Where(i => i.LooksOriginal).ToList();
        if (originals.Count == 0) yield break;

        static string PartOf(Item item) => Classifier.OriginalFolderDepth(item) is > 0 and var depth && item.Kind != FileKind.Pak ? string.Join('/', item.Lower, 0, depth) + "/" : LowerPath(item);
        static bool HasTwice(IEnumerable<Item> files) => files.Where(i => i.OriginalTarget is not null).GroupBy(i => i.OriginalTarget!.Key).Any(g => g.Count() > 1);
        // One folder can hold several copies for the same place, one per version of the game.
        var parts = originals.GroupBy(PartOf, StringComparer.Ordinal)
            .SelectMany(p => HasTwice(p) ? p.GroupBy(i => string.Join('/', i.Lower, 0, i.Lower.Length - 1) + "/", StringComparer.Ordinal) : [p])
            .SelectMany(p => HasTwice(p) ? p.GroupBy(i => i.Path, StringComparer.Ordinal) : [p])
            .Select(p => (p.Key, Files: p.OrderBy(i => i.Path, StringComparer.Ordinal).ToList())).OrderBy(p => p.Key, NaturalComparer.Instance).ToList();
        var ownByPlace = items.Where(i => i.Target is not null).ToLookup(i => i.Target!.Key, StringComparer.Ordinal);

        // Parts that want a common place belong to one question.
        var questions = new List<(List<(string Key, List<Item> Files)> Parts, HashSet<string> Places)>();
        foreach (var part in parts)
        {
            var places = part.Files.Select(i => i.OriginalTarget?.Key).OfType<string>().ToHashSet(StringComparer.Ordinal);
            var same = questions.Where(q => q.Places.Overlaps(places)).ToList();
            foreach (var question in same) places.UnionWith(question.Places);
            questions.RemoveAll(same.Contains);
            questions.Add(([.. same.SelectMany(q => q.Parts), part], places));
        }

        var titles = parts.ToDictionary(p => p.Key, p => p.Key.EndsWith('/') ? string.Join('/', p.Files[0].Segments, 0, p.Key.Count(c => c == '/')) : string.Join('/', p.Files[0].Segments), StringComparer.Ordinal);
        var free = new List<(string Key, List<Item> Files)>();
        foreach (var question in questions)
        {
            var own = question.Places.SelectMany(p => ownByPlace[p]).Distinct().OrderBy(i => i.Path, StringComparer.Ordinal).ToList();
            if (own.Count == 0 && question.Parts.Count == 1)
            {
                free.Add(question.Parts[0]);
                continue;
            }
            var id = $"g{++before}";
            List<VariantOption> options = [new($"{id}.o1", own.Count > 0 ? Tr("用 mod 自己的文件") : NoneTitle, [.. own.Select(i => i.Path)], true)];
            options.AddRange(question.Parts.Select((p, n) => new VariantOption($"{id}.o{n + 2}", titles[p.Key], [.. p.Files.Select(i => i.Path)], false)));
            yield return new VariantGroup(id, Tr("和原版备份二选一"), SelectionMode.ExactlyOne, options);
        }
        if (free.Count == 0) yield break;
        var rest = $"g{++before}";
        yield return new VariantGroup(rest, Tr("看起来是原版备份的文件"), SelectionMode.AnyNumber,
            [.. free.OrderBy(p => p.Key, NaturalComparer.Instance).Select((p, n) => new VariantOption($"{rest}.o{n + 1}", titles[p.Key], [.. p.Files.Select(i => i.Path)], false))]);
    }

    private static List<Group> Choices(List<Item> items, List<string> collidingPaths, List<string> doubtfulPaths)
    {
        var candidates = items.Where(i => i.Target is not null || i.LooseVoiceFolder is not null).ToList();
        var placement = new Dictionary<Item, Placement>();
        // Dlls that the player is asked about are versions as well when they would go to one place.
        var asked = items.Where(i => i.AskedPlace is not null).ToList();
        var groups = Collisions(asked.GroupBy(i => i.AskedPlace!.Key).Any(g => g.Count() > 1) ? [.. candidates, .. asked] : candidates, placement);
        collidingPaths.AddRange(groups.SelectMany(g => g.Options).SelectMany(o => o.Files).Where(f => (f.Target ?? f.AskedPlace) is not null)
            .GroupBy(PlaceKey).Where(g => g.Select(Source).Distinct(StringComparer.Ordinal).Count() > 1).SelectMany(g => g).Select(f => f.Path).Distinct());

        var optional = OptionalScripts(candidates, placement);

        var noteFolders = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in items)
            if (item.Kind is FileKind.Document or FileKind.Unknown && ChooseOneNote().IsMatch(item.Name)) noteFolders.Add(item.Dir);

        var paks = items.Where(i => i.Kind == FileKind.Pak && i.Target is not null).ToList();
        var pakSets = PakSets(paks, placement, noteFolders);
        AddMapCaches(pakSets, paks, items.Where(i => i.Kind == FileKind.WorldGenSave && i.Target is not null).ToList());
        groups.AddRange(pakSets);

        if (optional is not null) groups.Add(optional);

        doubtfulPaths.AddRange(groups.Where(g => g.Doubtful).SelectMany(g => g.Options).SelectMany(o => o.Files).Where(f => f.Kind == FileKind.Pak).Select(f => f.Path).Distinct());
        return groups;
    }

    // ---- files that want the same place in the game ----

    // Two script folders of one name can never be used together, even when they share no file; so a script folder
    // counts as one thing with one place, and its files are never looked at one by one.
    private static string PlaceKey(Item item) => item.ScriptFolder is null ? (item.Target ?? item.AskedPlace)!.Key : "script:" + Ue4ssPaths.ModFolder(item.Target!)!.ToUpperInvariant();

    private static string Source(Item item) => item.ScriptFolder is null ? item.Path : item.ScriptFolder + "/";

    /// <summary>The same shader twice: nothing to choose, one of them is installed. See <see cref="PackageAnalyzer.Resolve"/>.</summary>
    private static bool IsSameShader(IReadOnlyList<Item> files) => files.All(f => f.Kind == FileKind.ReShadeShader) && IsSameContent(files.Select(f => (f.Entry.Size, f.Entry.Crc)));

    /// <summary>False when it is not known, for example in a folder: a preset may look different with the other file.</summary>
    public static bool IsSameContent(IEnumerable<(long Size, uint? Crc)> files) =>
        files.Distinct().ToList() is [var (size, crc)] && (crc is not null || size == 0);

    private static List<Group> Collisions(List<Item> files, Dictionary<Item, Placement> placement)
    {
        var result = new List<Group>();
        var sets = files.Where(f => (f.Target ?? f.AskedPlace) is not null).GroupBy(PlaceKey)
            .Select(g => g.GroupBy(Source, StringComparer.Ordinal).Select(s => s.MinBy(f => f.Path, StringComparer.Ordinal)!).ToList()).Where(g => g.Count > 1 && !IsSameShader(g))
            .Select(g => (Files: g, Depth: CommonFolderDepth(g))).ToList();
        if (sets.Count == 0) return result;
        var collidingScripts = sets.SelectMany(s => s.Files).Select(f => f.ScriptFolder).OfType<string>().ToHashSet(StringComparer.Ordinal);

        var handledRoots = new List<string>();
        foreach (var level in sets.GroupBy(s => (s.Depth, Prefix: LowerPrefix(s.Files[0], s.Depth))).OrderBy(g => g.Key.Depth).ThenBy(g => g.Key.Prefix, StringComparer.Ordinal))
        {
            var depth = level.Key.Depth;
            var prefix = level.Key.Prefix;
            // Sets that lie completely inside an option of a group made earlier are settled inside that option.
            var open = level.Where(s => !handledRoots.Any(root => s.Files.All(f => LowerPath(f).StartsWith(root, StringComparison.Ordinal)))).ToList();
            if (open.Count == 0) continue;

            // Folders are alternatives of each other only when a file collides between them.
            var parent = new Dictionary<string, string>(StringComparer.Ordinal);
            string Find(string key)
            {
                while (parent[key] != key) key = parent[key] = parent[parent[key]];
                return key;
            }
            foreach (var set in open)
            {
                var first = KeyAt(set.Files[0], depth);
                parent.TryAdd(first, first);
                foreach (var file in set.Files)
                {
                    var key = KeyAt(file, depth);
                    parent.TryAdd(key, key);
                    parent[Find(key)] = Find(first);
                }
            }

            // A choice between paks inside a script folder, or between such a pak and another one, leaves the scripts alone.
            bool ScriptsStay(Item f) => f.ScriptFolder is not null && (f.ScriptFolderDepth <= depth || (f.ScriptFolderDepth == depth + 1 && !collidingScripts.Contains(f.ScriptFolder)));
            var below = files.Where(f => f.Lower.Length > depth && LowerPrefix(f, depth) == prefix && !ScriptsStay(f)).ToList();
            foreach (var component in parent.Keys.GroupBy(Find).OrderBy(c => c.Min(StringComparer.Ordinal), StringComparer.Ordinal))
            {
                var title = depth > 0 ? Trf($"选择一个版本：{below[0].Segments[depth - 1]}") : Tr("选择一个版本");
                var group = new Group { Title = title, Mode = SelectionMode.ExactlyOne };
                var nested = new List<Group>();
                var basePath = string.Join('/', below[0].Segments, 0, depth);
                foreach (var key in component.OrderBy(k => k, NaturalComparer.Instance))
                {
                    var optionFiles = below.Where(f => KeyAt(f, depth) == key).ToList();
                    var isFile = key[0] == '\0';
                    var keyTitle = isFile ? FileTitle(optionFiles[0]) : optionFiles[0].Segments[depth];
                    var root = isFile ? basePath : Combine(basePath, optionFiles[0].Segments[depth]);
                    if (!isFile) handledRoots.Add(prefix + key + "/");

                    var inner = isFile ? [] : Collisions(optionFiles, placement);
                    foreach (var file in optionFiles)
                    {
                        if (!placement.TryGetValue(file, out var place)) placement[file] = place = new Placement { Root = root };
                        place.Base = basePath;
                    }
                    if (inner.Count == 1)
                    {
                        // One more level of "pick one" inside this folder: offer the combinations directly.
                        var covered = inner[0].Options.SelectMany(o => o.Files).ToHashSet();
                        var shared = optionFiles.Where(f => !covered.Contains(f)).ToList();
                        foreach (var innerOption in inner[0].Options)
                            group.Options.Add(new Option($"{keyTitle} / {innerOption.Title}", [.. innerOption.Files, .. shared]));
                    }
                    else
                    {
                        group.Options.Add(new Option(keyTitle, optionFiles));
                        nested.AddRange(inner);
                    }
                }
                // Two loose files whose readable names are equal (they differ only in letter case or "_P"): show the real names.
                for (var i = 0; i < group.Options.Count; i++)
                {
                    var option = group.Options[i];
                    if (option.Files.Count == 1 && group.Options.Count(o => string.Equals(o.Title, option.Title, StringComparison.OrdinalIgnoreCase)) > 1)
                        group.Options[i] = option with { Title = option.Files[0].Name };
                }
                group.DefaultIndex = PreferredOption(group.Options);
                if (basePath.Split('/').Any(segment => OptionalFolder().IsMatch(segment)))
                {
                    // The whole set is an optional extra: installing none of it is the starting point.
                    foreach (var file in group.Options.SelectMany(o => o.Files)) placement[file].CanBeLeftOut = true;
                    group.DefaultIndex = group.Options.Count;
                    group.Options.Add(new Option(NoneTitle, []));
                }
                else if (group.Options[group.DefaultIndex].Files.Any(f => f.BesideRefused is not null))
                {
                    // The one beside a dll that cannot be installed may do nothing, so it is never the starting point.
                    var sound = group.Options.Where(o => o.Files.All(f => f.BesideRefused is null)).ToList();
                    if (sound.Count > 0) group.DefaultIndex = group.Options.IndexOf(sound[PreferredOption(sound)]);
                    else
                    {
                        foreach (var file in group.Options.SelectMany(o => o.Files)) placement[file].CanBeLeftOut = true;
                        group.DefaultIndex = group.Options.Count;
                        group.Options.Add(new Option(NoneTitle, []));
                    }
                }
                result.Add(group);
                result.AddRange(nested);
            }
        }
        return result;
    }

    /// <summary>An option called "default" wins; a copy of the unmodified game file is never the pre-selected one.</summary>
    private static int PreferredOption(List<Option> options)
    {
        if (options.Any(o => o.Files.Any(f => f.IsScript)))
        {
            // One that can start by itself before a patch for it, and the main one before an optional one.
            return Enumerable.Range(0, options.Count)
                .OrderBy(i => StockCopyTitle().IsMatch(options[i].Title))
                .ThenBy(i => !options[i].Files.Any(f => f.StartsScript))
                .ThenBy(i => options[i].Files.Any(f => OptionalIndex(f) >= 0))
                .ThenBy(i => !DefaultTitle().IsMatch(options[i].Title))
                .First();
        }
        // A single shader that lies apart is no version of the whole set it collides with.
        if (options.All(o => o.Files.Any(f => f.Kind == FileKind.ReShadeShader)) && !options.Any(o => DefaultTitle().IsMatch(o.Title)))
            return Enumerable.Range(0, options.Count).OrderBy(i => StockCopyTitle().IsMatch(options[i].Title)).ThenByDescending(i => options[i].Files.Count).First();
        var named = options.FindIndex(o => DefaultTitle().IsMatch(o.Title) && !StockCopyTitle().IsMatch(o.Title));
        return named >= 0 ? named : Math.Max(0, options.FindIndex(o => !StockCopyTitle().IsMatch(o.Title)));
    }

    // ---- optional scripts ----

    internal static readonly HashSet<string> GameFolderNames = new(StringComparer.Ordinal)
    {
        "readyornot", "binaries", "win64", "ue4ss", "mods", "content", "paks", "~mods", "logicmods",
    };

    /// <summary>Index of the "optional" folder the file is in, or -1. Folders inside a script folder or in the game's folder of a dll or setting do not count.</summary>
    internal static int OptionalIndex(Item item)
    {
        var limit = item.ScriptFolder is not null ? item.ScriptFolderDepth - 1 : item.GameRootDepth > 0 ? item.GameRootDepth : item.Segments.Length - 1;
        for (var i = 0; i < limit; i++) if (OptionalFolder().IsMatch(item.Segments[i])) return i;
        return -1;
    }

    /// <summary>
    /// Scripts, dlls, settings of the game and LogicMods paks in an "optional" folder: one tick, off at first, for everything that lies together there,
    /// so that a script and the pak beside it are never taken apart. The same for anything beside a dll that cannot be installed: it may do nothing.
    /// </summary>
    private static Group? OptionalScripts(List<Item> files, Dictionary<Item, Placement> placement)
    {
        var free = files.Where(f => !placement.ContainsKey(f)).Select(f => (File: f, At: OptionalIndex(f))).ToList();
        // When everything is in that folder, its name says nothing. A dll beside it that cannot be installed does.
        var isAll = free.All(f => f.At >= 0) && placement.Count == 0;

        static int PartDepth(Item file, int at) => GameFolderNames.Contains(file.Lower[at + 1]) ? at + 1 : at + 2;
        var parts = free.Where(f => f.At >= 0).GroupBy(f => string.Join('/', f.File.Lower, 0, PartDepth(f.File, f.At)), StringComparer.Ordinal)
            .Where(p => p.Any(f => f.File.BesideRefused is not null || (!isAll && (f.File.IsScript || f.File.Kind is FileKind.LogicModPak or FileKind.GameDll or FileKind.GameConfig))))
            .OrderBy(p => p.Key, NaturalComparer.Instance).ToList();
        if (parts.Count == 0) return null;

        var group = new Group { Title = Tr("选择可选的部分"), Mode = SelectionMode.AnyNumber };
        foreach (var part in parts)
        {
            var members = part.Select(f => f.File).OrderBy(f => f.Path, StringComparer.Ordinal).ToList();
            if (members.TrueForAll(f => f.Kind == FileKind.Pak))
            {
                // Only here because of the dll beside them. Paks of an optional folder are picked one by one, they may be alternatives.
                foreach (var pak in members.GroupBy(f => f.Dir + "/" + StemOf(f.Name), StringComparer.OrdinalIgnoreCase))
                {
                    foreach (var file in pak) placement[file] = new Placement { CanBeLeftOut = true };
                    var name = FileTitle(pak.First());
                    // "CN/Voice" and "JP/Voice": the folder tells them apart.
                    var isTwice = members.Any(f => f.Dir != pak.First().Dir && FileTitle(f).Equals(name, StringComparison.OrdinalIgnoreCase));
                    group.Options.Add(new Option(isTwice ? $"{pak.First().Segments[^2]} / {name}" : name, [.. pak], OffByDefault: true));
                }
                continue;
            }
            var depth = PartDepth(members[0], part.First().At);
            var names = members.Where(f => f.ScriptFolder is not null).Select(f => f.Segments[f.ScriptFolderDepth - 1]).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            var title = depth == part.First().At + 2 && depth < members[0].Segments.Length ? members[0].Segments[depth - 1]
                : names.Count > 0 ? string.Join(Tr("、"), names)
                : string.Join(Tr("、"), members.Select(FileTitle).Distinct(StringComparer.OrdinalIgnoreCase));
            foreach (var file in members) placement[file] = new Placement { CanBeLeftOut = true };
            group.Options.Add(new Option(title, members, OffByDefault: true));
        }
        return group;
    }

    private static int CommonFolderDepth(IEnumerable<Item> files)
    {
        Item? first = null;
        var depth = 0;
        foreach (var file in files)
        {
            if (first is null)
            {
                first = file;
                depth = file.Lower.Length - 1;
                continue;
            }
            var limit = Math.Min(depth, file.Lower.Length - 1);
            var i = 0;
            while (i < limit && file.Lower[i] == first.Lower[i]) i++;
            depth = i;
        }
        return depth;
    }

    /// <summary>
    /// What tells alternatives apart below their common folder: the next folder, or the file itself when it
    /// lies directly there. Files are keyed by their exact name so that two names differing only in case stay apart.
    /// </summary>
    // What lies loose beside a dll without a place goes with it, so together they are one version.
    private static string KeyAt(Item item, int depth) => item.AskedPlace is not null && item.Lower.Length == depth + 1 ? "\0" : item.Lower.Length == depth + 1 ? "\0" + item.Name : item.Lower[depth];

    private static string LowerPrefix(Item item, int depth) => depth == 0 ? "" : string.Join('/', item.Lower, 0, depth) + "/";

    private static string LowerPath(Item item) => string.Join('/', item.Lower);

    private static string Combine(string folder, string name) => folder.Length == 0 ? name : folder + "/" + name;

    private static string FileTitle(Item item) => SourceNames.ReadablePakName(StemOf(item.Name));

    private static string StemOf(string fileName)
    {
        var dot = fileName.LastIndexOf('.');
        return dot > 0 ? fileName[..dot] : fileName;
    }

    // ---- several different paks in one archive ----

    private static List<Group> PakSets(List<Item> paks, Dictionary<Item, Placement> placement, HashSet<string> noteFolders)
    {
        var result = new List<Group>();
        // A pak that exists in just one of the alternative folders already follows the choice of that folder,
        // and so does one whose choice can be answered with "none".
        var slots = paks.GroupBy(p => p.Target!.Key)
            .Where(g => !placement.TryGetValue(g.First(), out var place) || (g.Count() > 1 && !place.CanBeLeftOut))
            .Select(g =>
        {
            var first = g.First();
            var dir = first.Dir;
            if (placement.TryGetValue(first, out var place))
            {
                // Inside a "pick one folder" choice the folder itself says nothing about the pak.
                var inside = dir.Length > place.Root.Length ? dir[(place.Root.Length + 1)..] : "";
                dir = Combine(place.Base, inside).TrimEnd('/');
            }
            // "X (1)" beside another "X": two files, not two builds of one, see Classifier.DropSecondDownloads.
            var mark = Classifier.SecondDownloadMark().Match(first.Name.ToLowerInvariant());
            var isSecond = mark.Success && paks.Any(p => p != first && p.Dir.Equals(first.Dir, StringComparison.OrdinalIgnoreCase) && p.LowerName == first.LowerName.Remove(mark.Index, mark.Length));
            return new Slot(first.Name, SourceNames.ReadablePakName(StemOf(first.Name)) + (isSecond ? " " + mark.Value.Trim() : ""), dir, g.ToList());
        }).OrderBy(s => s.Dir, NaturalComparer.Instance).ThenBy(s => s.Name, NaturalComparer.Instance).ToList();
        if (slots.Count < 2 || IsNumberedSeries(slots)) return result;

        var folders = slots.GroupBy(s => s.Dir, StringComparer.OrdinalIgnoreCase).Select(g => g.ToList()).ToList();
        if (folders.Count == 1)
        {
            var marked = folders[0].SelectMany(s => s.Files).Any(file => noteFolders.Contains(file.Dir));
            OneFolder(folders[0], marked, result);
            return result;
        }

        var analyses = folders.Select(f => NameAnalysis.Analyze(
            f.Select(s => s.Stem).ToList(),
            f.Count > 1 && f.SelectMany(s => s.Files).Any(file => noteFolders.Contains(file.Dir)))).ToList();
        var folderTitles = FolderTitles(folders.Select(f => f[0].Dir).ToList());

        // The same set of strengths in every folder ("Red/x_50, Red/x_100, Blue/x_50, Blue/x_100"):
        // one question for the folder and one for the strength.
        var labelSets = analyses.Select(a => string.Join('\n', a.Labels.Select(l => l.ToUpperInvariant()).OrderBy(l => l, StringComparer.Ordinal))).ToList();
        if (analyses.All(a => a.Relation == NameRelation.Alternatives) && labelSets.Distinct().Count() == 1)
        {
            var byFolder = new Group { Title = Tr("选择款式"), Mode = SelectionMode.AnyNumber, Guessed = true };
            for (var i = 0; i < folders.Count; i++) byFolder.Options.Add(new Option(folderTitles[i], folders[i].SelectMany(s => s.Files).ToList()));
            byFolder.DefaultIndex = PreferredOption(byFolder.Options);

            var byLabel = new Group { Title = Tr("选择版本"), Mode = SelectionMode.AnyNumber, Guessed = true, DefaultIndex = analyses[0].DefaultIndex };
            var titles = Titles(analyses[0].Labels, folders[0], true);
            for (var i = 0; i < analyses[0].Labels.Count; i++)
            {
                var label = analyses[0].Labels[i];
                var files = new List<Item>();
                for (var f = 0; f < folders.Count; f++)
                {
                    var index = analyses[f].Labels.ToList().FindIndex(l => string.Equals(l, label, StringComparison.OrdinalIgnoreCase));
                    files.AddRange(folders[f][index].Files);
                }
                byLabel.Options.Add(new Option(titles[i], files));
            }
            result.Add(byFolder);
            result.AddRange([byLabel]);
            return result;
        }

        // One pak per folder and the folder names read like versions of each other ("Easy", "Hard").
        if (folders.All(f => f.Count == 1)
            && NameAnalysis.Analyze(folders.Select(f => LastSegment(f[0].Dir)).ToList(), false) is { Relation: NameRelation.Alternatives } byName)
        {
            var group = new Group { Title = Tr("选择版本"), Mode = SelectionMode.AnyNumber, Guessed = true, DefaultIndex = byName.DefaultIndex };
            for (var i = 0; i < folders.Count; i++) group.Options.Add(new Option(folderTitles[i].Length > 0 ? folderTitles[i] : folders[i][0].Stem, folders[i][0].Files));
            result.Add(group);
            return result;
        }

        // A collection spread over folders. When some folder holds several paks that are not plain parts, the
        // archive is a kit of alternatives (several complete AI mods, each with levels): installing all of it
        // can break the game, so only one pak starts ticked and the user is told to read the author's page.
        var kit = Enumerable.Range(0, folders.Count).Any(f => folders[f].Count > 1 && analyses[f].Relation != NameRelation.Parts);
        var collection = new Group { Title = Tr("选择要安装的文件"), Mode = SelectionMode.AnyNumber, Doubtful = kit };
        var allLabels = NameAnalysis.StripCommon(slots.Select(s => s.Stem).ToList());
        var useLabels = allLabels.All(l => l.Length > 0);
        var position = 0;
        var ticked = false;
        for (var f = 0; f < folders.Count; f++)
        {
            var folderIsRequired = RequiredFolder().IsMatch(LastSegment(folders[f][0].Dir));
            var folderIsOptional = folders[f][0].Dir.Split('/').Any(s => OptionalFolder().IsMatch(s));
            for (var i = 0; i < folders[f].Count; i++, position++)
            {
                var slot = folders[f][i];
                var label = useLabels ? allLabels[position] : slot.Stem;
                if (folderIsRequired || RequiredName().IsMatch(label)) continue;
                var title = folderTitles[f].Length == 0 ? label
                    : folders[f].Count == 1 && folderTitles[f].Contains(label, StringComparison.OrdinalIgnoreCase) ? folderTitles[f]
                    : $"{folderTitles[f]} / {label}";
                var off = folderIsOptional || (kit && (ticked || i != analyses[f].DefaultIndex));
                if (!off) ticked = true;
                collection.Options.Add(new Option(title, slot.Files, off));
            }
        }
        if (collection.Options.Count > 0) result.Add(collection);
        return result;
    }

    /// <summary>
    /// A map cache is only right for its own map, so it follows the option that map is in. Without a clear owner it is
    /// installed with every option.
    /// </summary>
    private static void AddMapCaches(List<Group> groups, List<Item> paks, List<Item> caches)
    {
        if (caches.Count == 0) return;
        const int none = -1, several = -2;
        foreach (var group in groups)
        {
            var optionOf = new Dictionary<Item, int>();
            for (var i = 0; i < group.Options.Count; i++) foreach (var file in group.Options[i].Files) optionOf[file] = i;

            var byFolder = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (var pak in paks)
            {
                var option = optionOf.GetValueOrDefault(pak, none);
                for (var depth = pak.Lower.Length - 1; depth >= 0; depth--)
                {
                    var folder = LowerPrefix(pak, depth);
                    byFolder[folder] = byFolder.TryGetValue(folder, out var known) && known != option ? several : option;
                }
            }

            foreach (var cache in caches)
            {
                // The nearest folder with paks in it decides, unless paks of several options share it.
                var nearest = cache.Lower.Length - 1;
                while (nearest > 0 && !byFolder.ContainsKey(LowerPrefix(cache, nearest))) nearest--;
                var owner = byFolder.GetValueOrDefault(LowerPrefix(cache, nearest), several);
                if (owner == several)
                {
                    var map = LettersOf(cache.LowerName[..cache.LowerName.LastIndexOf("_worldgen_", StringComparison.Ordinal)]);
                    var named = paks.Where(p => LettersOf(StemOf(p.LowerName)).Contains(map, StringComparison.Ordinal)).Select(p => optionOf.GetValueOrDefault(p, none)).Distinct().ToList();
                    owner = named.Count == 1 ? named[0] : none;
                }
                // The lists belong to the pak slots and may be shared with another group.
                if (owner >= 0) group.Options[owner] = group.Options[owner] with { Files = [.. group.Options[owner].Files, cache] };
            }
        }
    }

    private static string LettersOf(string text) => string.Concat(text.Where(char.IsLetterOrDigit));

    /// <summary>
    /// "X_Runtime_110_P, X_Voice_111_P, X_Map_112_P": the author gave every pak its own place in one load order, which only
    /// makes sense when they are used together. Strengths ("x_50_P, x_100_P") have the same name apart from the number.
    /// </summary>
    private static bool IsNumberedSeries(List<Slot> slots)
    {
        if (slots.Count < 4) return false;
        var parts = slots.Select(s => SeriesNumber().Match(StemOf(s.Name))).ToList();
        if (parts.Any(m => !m.Success)) return false;
        var numbers = parts.Select(m => int.Parse(m.Groups["n"].Value, System.Globalization.CultureInfo.InvariantCulture)).ToHashSet();
        return numbers.Count == slots.Count && numbers.Max() - numbers.Min() < 6 * slots.Count
            && parts.Select(m => m.Groups["name"].Value).Distinct(StringComparer.OrdinalIgnoreCase).Count() == slots.Count;
    }

    [GeneratedRegex(@"^(?<name>.+?)_(?<n>\d{2,6})_P$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SeriesNumber();

    /// <summary>Several paks side by side in one folder.</summary>
    private static void OneFolder(List<Slot> slots, bool markedExclusive, List<Group> result)
    {
        var analysis = NameAnalysis.Analyze(slots.Select(s => s.Stem).ToList(), markedExclusive);
        if (analysis.Relation == NameRelation.Parts) return;
        if (analysis.Relation == NameRelation.Alternatives)
        {
            var group = new Group { Title = Tr("选择版本"), Mode = SelectionMode.AnyNumber, Guessed = true, DefaultIndex = analysis.DefaultIndex };
            var titles = Titles(analysis.Labels, slots, true);
            for (var i = 0; i < slots.Count; i++) group.Options.Add(new Option(titles[i], slots[i].Files));
            // Of two builds with the same name the "_P" one is the usual mod form.
            var twin = slots.FindIndex(s => s != slots[group.DefaultIndex] && string.Equals(s.Stem, slots[group.DefaultIndex].Stem, StringComparison.OrdinalIgnoreCase)
                && StemOf(s.Name).EndsWith("_P", StringComparison.OrdinalIgnoreCase));
            if (twin >= 0 && !StemOf(slots[group.DefaultIndex].Name).EndsWith("_P", StringComparison.OrdinalIgnoreCase)) group.DefaultIndex = twin;
            result.Add(group);
            return;
        }

        if (analysis.AllInOneIndex >= 0)
        {
            // "AIO" already contains the single pieces: both together is wrong, the pieces alone may be fine.
            var group = new Group { Title = Tr("选择要安装的文件"), Mode = SelectionMode.AnyNumber, Doubtful = true };
            var titles = Titles(analysis.Labels, slots, false);
            for (var i = 0; i < slots.Count; i++) group.Options.Add(new Option(titles[i], slots[i].Files, OffByDefault: i != analysis.AllInOneIndex));
            result.Add(group);
            return;
        }

        // Part of the paks may be versions of one item ("CrimsonPepperball", "DefaultPepperball") next to others.
        var families = Families(slots, analysis.Labels);
        var rest = slots.Where(s => !families.Any(f => f.Members.Contains(s))).ToList();
        foreach (var family in families)
        {
            var group = new Group { Title = Trf($"选择版本：{family.Word}"), Mode = SelectionMode.AnyNumber, Guessed = true, DefaultIndex = family.Analysis.DefaultIndex };
            var titles = Titles(family.Analysis.Labels, family.Members, true);
            for (var i = 0; i < family.Members.Count; i++) group.Options.Add(new Option(titles[i], family.Members[i].Files));
            result.Add(group);
        }
        if (rest.Count < 2 && families.Count > 0) return;
        if (families.Count > 0)
        {
            OneFolder(rest, false, result);
            return;
        }

        var free = new Group { Title = Tr("选择要安装的文件"), Mode = SelectionMode.AnyNumber };
        var freeTitles = Titles(analysis.Labels, slots, false);
        for (var i = 0; i < slots.Count; i++) free.Options.Add(new Option(freeTitles[i], slots[i].Files));
        result.Add(free);
    }

    private sealed record Family(string Word, List<Slot> Members, NameAnalysis.Result Analysis);

    /// <summary>Groups of names that share their first or last word and, among themselves, read as alternatives.</summary>
    private static List<Family> Families(List<Slot> slots, IReadOnlyList<string> labels)
    {
        var found = new List<Family>();
        if (slots.Count < 3) return found;
        var tokens = labels.Select(NameAnalysis.Tokens).ToList();
        var taken = new HashSet<Slot>();
        foreach (var fromEnd in new[] { true, false })
        {
            var byWord = Enumerable.Range(0, slots.Count)
                .Where(i => tokens[i].Count >= 2 && !taken.Contains(slots[i]))
                .GroupBy(i => fromEnd ? tokens[i][^1] : tokens[i][0])
                .Where(g => g.Key.Length >= 4 && g.Count() >= 2 && g.Count() < slots.Count);
            foreach (var candidate in byWord.ToList())
            {
                var members = candidate.Select(i => slots[i]).ToList();
                if (members.Any(taken.Contains)) continue;
                var analysis = NameAnalysis.Analyze(members.Select(m => m.Stem).ToList(), false);
                if (analysis.Relation != NameRelation.Alternatives) continue;
                taken.UnionWith(members);
                var word = candidate.Select(i => labels[i]).First();
                var cased = System.Text.RegularExpressions.Regex.Match(word, fromEnd ? "[A-Z]?[a-z]+$" : "^[A-Z]?[a-z]+").Value;
                found.Add(new Family(cased.Length > 0 ? cased : candidate.Key, members, analysis));
            }
        }
        return found;
    }

    private static List<string> Titles(IReadOnlyList<string> labels, List<Slot> slots, bool alternatives)
    {
        var titles = new List<string>(labels.Count);
        var usable = labels.Count(l => l.Length == 0) <= 1 && labels.Distinct(StringComparer.OrdinalIgnoreCase).Count() == labels.Count;
        var stemsDiffer = slots.Select(s => s.Stem).Distinct(StringComparer.OrdinalIgnoreCase).Count() == slots.Count;
        for (var i = 0; i < labels.Count; i++)
        {
            if (usable && labels[i].Length > 0) titles.Add(labels[i]);
            else if (usable && alternatives) titles.Add(Tr("标准版"));
            // Two files that differ only in the "_P" ending: show that ending, it is all that tells them apart.
            else titles.Add(stemsDiffer ? slots[i].Stem : SourceNames.WithoutPakChunk(StemOf(slots[i].Name)));
        }
        return titles;
    }

    private static List<string> FolderTitles(List<string> dirs)
    {
        var parts = dirs.Select(d => d.Split('/', StringSplitOptions.RemoveEmptyEntries)).ToList();
        var common = parts.Min(p => p.Length);
        for (var i = 0; i < common; i++)
        {
            if (parts.All(p => string.Equals(p[i], parts[0][i], StringComparison.OrdinalIgnoreCase))) continue;
            common = i;
            break;
        }
        var relative = parts.Select(p => string.Join(" / ", p, common, p.Length - common)).ToList();
        if (relative.Any(r => r.Length == 0)) return relative;
        var stripped = NameAnalysis.StripCommon(relative);
        return stripped.All(s => s.Length > 0) && stripped.Distinct(StringComparer.OrdinalIgnoreCase).Count() == stripped.Count ? stripped : relative;
    }

    private static string LastSegment(string dir) => dir[(dir.LastIndexOf('/') + 1)..];
}
