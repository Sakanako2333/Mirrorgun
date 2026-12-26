namespace RonMods.EndToEnd.Tests;

/// <param name="Problems">Things a player would notice: a mod file missing or stale, an original gone, a disabled mod still loaded.</param>
/// <param name="Notes">Files the manager added that the game does not load; allowed while mods are installed.</param>
internal sealed record OracleVerdict(IReadOnlyList<string> Problems, IReadOnlyList<string> Notes)
{
    public bool Matches => Problems.Count == 0;
}

/// <summary>
/// Says what the game and save folders must look like when the active profile is fully applied, without asking the
/// deployment engine or the load-order planner. It only uses what the player sees (which mods are enabled, in which
/// order), the mod files in the library, and the agreed layout: paks in Paks/~mods/&lt;4 digits&gt;-&lt;FolderName&gt;/,
/// every other file at its target, the later mod winning a shared target, everything else as it was before.
/// </summary>
internal static class Oracle
{
    private static readonly string[] LoadedByTheGame =
        [".pak", ".utoc", ".ucas", ".sig", ".bank", ".mp4", ".bk2", ".ogg", ".csv", ".wav", ".sav", ".ini", ".dll", ".exe", ".lua"];

    public const string GameRoot = "game";
    public const string SaveRoot = "saves";

    public static string KeyOf(InstallTarget target) => KeyOf(target.Root, target.RelativePath);
    public static string KeyOf(TargetRoot root, string relativePath) => (root == TargetRoot.Game ? GameRoot : SaveRoot) + "/" + relativePath;

    public static bool IsOrderedFolderOf(string folderName, string modFolderName) =>
        folderName.Length == modFolderName.Length + 5
        && folderName[..4].All(char.IsAsciiDigit)
        && folderName[4] == '-'
        && folderName[5..].Equals(modFolderName, StringComparison.OrdinalIgnoreCase);

    public static string LibraryFile(ManagerState state, ModPackage mod, ModFile file) =>
        Path.Combine(state.LibraryRoot, "mods", mod.FolderName, file.LibraryPath.Replace('/', Path.DirectorySeparatorChar));

    private static bool IsExtraBank(InstallTarget target) => target.RelativePath.StartsWith(GameFolders.Fmod + "/ModBanks/", StringComparison.OrdinalIgnoreCase);

    /// <summary>Enabled mods of the active profile, lowest priority first.</summary>
    public static IReadOnlyList<ModPackage> EnabledInOrder(ManagerState state)
    {
        var byId = state.Mods.ToDictionary(row => row.Mod.Id, row => row.Mod);
        return [.. state.ActiveProfile.Order.Where(state.ActiveProfile.Enabled.Contains).Where(byId.ContainsKey).Select(id => byId[id])];
    }

    /// <param name="edits">The player's versions of script files that are in the game now.</param>
    public static OracleVerdict Check(ManagerState state, TreeSnapshot baseline, TreeSnapshot actual, PlayerFiles? edits = null)
    {
        var problems = new List<string>();
        var notes = new List<string>();

        foreach (var row in state.Mods)
            if (row.Enabled != state.ActiveProfile.Enabled.Contains(row.Mod.Id))
                problems.Add($"the list shows \"{row.Mod.Name}\" as {(row.Enabled ? "enabled" : "disabled")}, the active profile says the opposite");

        var expected = new Dictionary<string, (byte[] Bytes, string Why)>(StringComparer.OrdinalIgnoreCase);
        foreach (var (key, image) in baseline.Files) expected[key] = (image.Bytes, "the original file");

        var managed = $"{GameRoot}/{GameFolders.ManagedPaks}/";
        var foldersInMods = actual.Folders
            .Where(f => f.StartsWith(managed, StringComparison.OrdinalIgnoreCase) && !f[managed.Length..].Contains('/'))
            .Select(f => f[managed.Length..])
            .ToList();
        var previousNumber = -1;
        var previousFolder = "";

        var scripts = ScriptPlan.Of(state, baseline);
        foreach (var row in state.Mods)
        {
            BlockReason? want = scripts.Blocked.TryGetValue(row.Mod.Id, out var reason) ? reason : null;
            if (row.Blocked?.Reason != want) problems.Add($"\"{row.Mod.Name}\" is shown as {row.Blocked?.Reason.ToString() ?? "not blocked"}, but it should be {want?.ToString() ?? "not blocked"}");
            if (row is { Blocked: not null, Applied: true }) problems.Add($"\"{row.Mod.Name}\" is blocked and shown as applied at the same time");
        }

        var installed = EnabledInOrder(state).Where(m => !scripts.Blocked.ContainsKey(m.Id)).ToList();
        foreach (var mod in installed)
        {
            string? ordered = null;
            // Mods imported before 0.5.1 do not say what they are, except by name.
            // The voices of a patch follow the voice packs that are on: in the test mods "VoiceCN" and "ChatVoiceCN" with their Japanese twins.
            bool IsSpoken(string language, ModFile file)
            {
                var mark = $"Asteria{(file.LibraryPath.Contains("AsteriaChatVoice", StringComparison.Ordinal) ? "Chat" : "")}Voice{(language == "zh" ? "CN" : "JP")}";
                bool Has(IEnumerable<ModPackage> mods, string text) => mods.Any(m => m.Id != mod.Id && m.InstallFiles.Any(f => f.Language is null && f.LibraryPath.Contains(text, StringComparison.Ordinal)));
                // Chatter nobody has in the library goes along with the main voices.
                var twin = mark[..^2] + (language == "zh" ? "JP" : "CN");
                return Has(installed, mark) || (!Has(installed, twin) && mark.Contains("Chat", StringComparison.Ordinal) && !Has(state.Mods.Select(r => r.Mod), mark) && Has(installed, mark.Replace("Chat", "", StringComparison.Ordinal)));
            }
            static bool IsPatch(ModPackage m) => m.Source.IsPatch ?? (m.Name.Contains("增量", StringComparison.Ordinal) || m.Name.Contains("Update Pack", StringComparison.Ordinal));
            // Unpacking a patch over its mod leaves one pak of each name. These are the old ones.
            var replaced = installed.Where(other => other != mod && IsPatch(other) && (!IsPatch(mod) || installed.IndexOf(other) > installed.IndexOf(mod)))
                .SelectMany(later => later.InstallFiles).Where(f => f.Kind == FileKind.Pak).Select(f => Path.GetFileName(f.LibraryPath)).ToHashSet(StringComparer.OrdinalIgnoreCase);
            // Script folders are never mixed, so they are added as a whole below.
            foreach (var file in mod.InstallFiles.Where(f => f.Kind != FileKind.Ue4ssMod || Ue4ssPaths.ModFolder(f.Target!) is null))
            {
                if (file.Kind == FileKind.Pak && replaced.Contains(Path.GetFileName(file.LibraryPath))) continue;
                if (file.Language is { } language && !IsSpoken(language.Language, file)) continue;
                var source = LibraryFile(state, mod, file);
                if (!File.Exists(source))
                {
                    problems.Add($"\"{mod.Name}\": {file.LibraryPath} is not in the library at {source}");
                    continue;
                }
                var why = $"\"{mod.Name}\" ({file.LibraryPath})";
                var target = scripts.Layout is { } layout ? Ue4ssPaths.ToLayout(file.Target!, layout) : file.Target!;
                if (file.Kind != FileKind.Pak)
                {
                    expected[KeyOf(target)] = (File.ReadAllBytes(source), why);
                    continue;
                }

                var prefix = GameFolders.ManagedPaks + "/";
                if (target.Root != TargetRoot.Game || !target.RelativePath.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                {
                    problems.Add($"\"{mod.Name}\": pak target {target} is not below {GameFolders.ManagedPaks}");
                    continue;
                }
                if (ordered is null)
                {
                    var candidates = foldersInMods.Where(f => IsOrderedFolderOf(f, mod.FolderName)).ToList();
                    if (candidates.Count != 1)
                    {
                        problems.Add($"\"{mod.Name}\": expected one folder <4 digits>-{mod.FolderName} in ~mods, found {(candidates.Count == 0 ? "none" : string.Join(", ", candidates))}" +
                                     $" (folders there: {string.Join(", ", foldersInMods.DefaultIfEmpty("none"))})");
                        break;
                    }
                    ordered = candidates[0];
                }
                expected[managed + ordered + "/" + target.RelativePath[prefix.Length..]] = (File.ReadAllBytes(source), why);
            }

            if (ordered is null) continue;
            var number = int.Parse(ordered[..4], System.Globalization.CultureInfo.InvariantCulture);
            if (number <= previousNumber)
                problems.Add($"folder {ordered} does not sort after {previousFolder}, although \"{mod.Name}\" comes later in the list: the game loads the paks in another order than shown");
            (previousNumber, previousFolder) = (number, ordered);
        }

        foreach (var (key, bytes, why) in scripts.Expected().Concat(edits?.InGame() ?? [])) expected[key] = (bytes, why);

        // ronbank: one copy, only while a sound needs it, and never where another dsound.dll was before.
        if (state.Ronbank.Loader is { } ronbank && installed.Any(m => m.InstallFiles.Any(f => IsExtraBank(f.Target!))) && baseline.Find($"{GameRoot}/{GameFolders.Binaries}/dsound.dll") is null)
            foreach (var file in ronbank.InstallFiles)
                expected[KeyOf(file.Target!)] = (file.Target!.RelativePath.EndsWith(".ini", StringComparison.Ordinal) && edits?.RonbankSettings is { } own
                    ? own : File.ReadAllBytes(Path.Combine(state.LibraryRoot, "ronbank", file.LibraryPath.Replace('/', Path.DirectorySeparatorChar))), "ronbank from the library");

        foreach (var (key, want) in expected.OrderBy(e => e.Key, StringComparer.Ordinal))
        {
            var have = actual.Find(key);
            if (have is null) problems.Add($"missing: {key}, which should be {want.Why}");
            else if (!have.SameBytes(want.Bytes)) problems.Add($"wrong content: {key} should be {want.Why} \"{Content.Describe(want.Bytes)}\" but is {have}");
        }
        foreach (var (key, have) in actual.Files.OrderBy(f => f.Key, StringComparer.Ordinal))
        {
            if (expected.ContainsKey(key)) continue;
            if (LoadedByTheGame.Contains(Path.GetExtension(key).ToLowerInvariant())) problems.Add($"should not be there: {key} {have}");
            else notes.Add($"extra file: {key} {have}");
        }
        // An empty character folder silences that character in the game (docs/目录复核.md, 1c).
        var voiceRoot = $"{GameRoot}/{GameFolders.VoiceMod}/";
        problems.AddRange(actual.Folders
            .Where(f => f.StartsWith(voiceRoot, StringComparison.OrdinalIgnoreCase) && !baseline.Folders.Contains(f)
                && !actual.Files.Keys.Any(k => k.StartsWith(f + "/", StringComparison.OrdinalIgnoreCase)))
            .Select(f => $"empty voice folder left behind, this character is now silent: {f}"));
        return new OracleVerdict(problems, notes);
    }
}
