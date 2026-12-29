using System.Globalization;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.RegularExpressions;
using RonMods.Contracts;

namespace RonMods.Groups;

// *.ronpack, format version 1 to 3: a zip in which every entry is stored without compression.
//   manifest.json              first entry; group, mods in load order, files with target and size
//   mods/<index>/<library path>   index counts from 0, in the order of the manifest
//   hashes.json                last entry; {"sha256":[[file, ...] per mod]} in the order of the manifest
// The hashes are only known after the files were streamed, and an entry of a zip cannot be changed afterwards. The
// separate last entry keeps the manifest in front and needs only one pass over the files.
// Version 2 has the same layout and says that the pack has script mods or LogicMods paks in it, which a program that only
// knows version 1 cannot install. Version 3 says the same about presets and shaders for ReShade (since 0.8.0), version 4 about
// dlls beside the game's exe, settings of the game and files that keep a mod out of the game (since 1.3.5). A pack is always
// written as the lowest version that has what is in it; an older program says that it has to be updated for a higher one.
// Hashes detect damage. They are no proof of who made the pack.

internal sealed record ManifestDto(string? Format, int FormatVersion, string? GroupName, string? GameBuildId, DateTimeOffset CreatedAt, List<ModDto?>? Mods);

internal sealed record ModDto(string? Name, string? Version, string? Notes, SourceDto? Source, List<FileDto?>? Files,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] List<RefusedDto?>? Refused = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] List<SettingsDto?>? Ue4ssSettings = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] int? PatchOf = null,
    // Path of the .uproject, which is not in the pack: what the mod installs was made for an editor, and whoever imports it is asked as well. Since 1.3.5.
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] string? MapProject = null,
    // All of them when there are several, and then no PatchOf: 1.3.5 would take that one for the only one. Skipped by older programs. 1.5.0 wrote both.
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] List<int>? AlsoPatchOf = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] bool? PatchOfOnly = null,
    // The first of AlsoPatchOf is PatchOf.
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] bool? PatchOfFirst = null);

/// <summary>
/// UE4SS settings of a mod, since 1.3.5. The whole file (some 10 KB) is in here and not an entry of the zip: programs before 1.3.5 refuse
/// a pack with an entry they do not know, but skip this and import the mod as they always did.
/// </summary>
internal sealed record SettingsDto(string? Path, string? Layout, byte[]? Content);

/// <summary>A file that is not in the pack because it is never installed, and why. Since version 4.</summary>
internal sealed record RefusedDto(string? Path, long Size, string? Reason, bool OnlyAPart);

internal sealed record SourceDto(string? OriginalFileName, string? Sha256, int? NexusModId, string? NexusVersion, DateTimeOffset? NexusUploadedAt, long? NexusFileId,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] bool? IsPatch = null);

internal sealed record FileDto(string? Path, string? Kind, string? TargetRoot, string? Target, long Size,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] string? Language = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] string? LanguageGroup = null,
    // The archive did not say where it goes and the sender has not either: whoever imports the pack is asked. What kind it is until then. Since version 4.
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] string? Unplaced = null);

internal sealed record HashesDto(List<List<string?>?>? Sha256);

internal static partial class PackFormat
{
    public const string FormatName = "ronmods-pack";
    /// <summary>Newest version that can be read.</summary>
    public const int Version = 4;
    private const int VersionWithUe4ss = 2;
    private const int VersionWithReShade = 3;
    private const int VersionWithGameDll = 4;
    public const string ManifestEntry = "manifest.json";
    public const string HashesEntry = "hashes.json";

    public const int MaxMods = 1000;
    public const int MaxFiles = 50_000;
    public const long MaxManifestSize = 32L << 20;
    public const long MaxHashesSize = 8L << 20;
    /// <summary>Room for the directory of <see cref="MaxFiles"/> files with long names.</summary>
    public const long MaxDirectorySize = 64L << 20;
    public const long MaxDocumentSize = 5L << 20;
    private const int MaxPathLength = 1000;
    private const int MaxSegmentLength = 200;

    public static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        AllowDuplicateProperties = false,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    /// <summary>Plain documents only: nothing that runs, or leads somewhere, when a curious user double-clicks it.</summary>
    private static readonly HashSet<string> DocumentExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        "", ".txt", ".md", ".pdf", ".png", ".jpg", ".jpeg", ".gif", ".webp", ".bmp",
    };


    [GeneratedRegex(@"\A[^.]{1,6}~[0-9]{1,6}(\.[^.]{0,3})?\z", RegexOptions.CultureInvariant)]
    private static partial Regex ShortName();

    /// <summary>
    /// Names that stand for a folder that came with UE4SS without being equal to its name: the short names Windows
    /// makes up (BPMODL~1, shared/UEHELP~1), and script folders with an ending, because UE4SS drops everything after
    /// the last dot.
    /// </summary>
    private static bool IsDisguisedBundledFolder(InstallTarget script) => Ue4ssPaths.ModFolder(script) is { } name
        ? ShortName().IsMatch(name) || Ue4ssPaths.BundledFolders.Contains(Path.GetFileNameWithoutExtension(name))
        : ShortName().IsMatch(script.RelativePath[(Ue4ssPaths.ModsRoot(Ue4ssLayout.New).Length + "/shared/".Length)..].Split('/')[0]);

    [GeneratedRegex(@"\A[^/]+_WorldGen_[0-9]+\.sav\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex WorldGenName();

    public static string EntryName(int modIndex, string libraryPath) =>
        string.Create(CultureInfo.InvariantCulture, $"mods/{modIndex}/{libraryPath}");

    public static bool IsPackableDocument(ModFile file) =>
        file.Kind == FileKind.Document && file.Size <= MaxDocumentSize && DocumentExtensions.Contains(Path.GetExtension(file.LibraryPath));

    public static bool NeedsUe4ss(FileKind kind) => kind is FileKind.Ue4ssMod or FileKind.LogicModPak;

    public static bool NeedsReShade(FileKind kind) => kind is FileKind.ReShadePreset or FileKind.ReShadeShader;

    /// <summary>What a pack or an exported zip may install. UE4SS itself, ronbank and ReShade are never part of one.</summary>
    public static bool IsPackable(FileKind kind) => kind.CanDeploy() && kind is not (FileKind.Ue4ssCore or FileKind.BankLoader or FileKind.ReShadeCore);

    /// <summary>The files that say why something stays out. One that the player gave a place is a file like any other.</summary>
    public static IEnumerable<ModFile> RefusedOf(ModPackage mod) => mod.Files.Where(f => f is { Refused.Reason: not RefusalReason.OfATool, Target: null } && !(mod.WaitsForPlace && f.AskedPlace is not null));

    /// <summary>An older program does not know about refused files and would install the rest of the mod without a word.</summary>
    public static int VersionFor(IReadOnlyList<ModPackage> mods, IEnumerable<ModFile> files) => mods.Any(m => RefusedOf(m).Any()) ? VersionWithGameDll : VersionFor(files);

    public static int VersionFor(IEnumerable<ModFile> files) => files.Select(f => VersionFor(f.Kind)).Append(1).Max();

    private static int VersionFor(FileKind kind) => kind is FileKind.GameDll or FileKind.GameConfig ? VersionWithGameDll : NeedsReShade(kind) ? VersionWithReShade : NeedsUe4ss(kind) ? VersionWithUe4ss : 1;

    /// <summary>
    /// Turns the manifest into contents, or throws. Nothing in it is trusted. The exporter sends its own manifest
    /// through here as well, so that a pack we write can always be read.
    /// </summary>
    public static PackContents Validate(ManifestDto manifest)
    {
        if (manifest.Mods is not { Count: > 0 } mods) throw Refuse(Tr("里面没有 Mod"));
        if (mods.Count > MaxMods) throw Refuse(Trf($"Mod 数量过多，最多 {MaxMods} 个"));
        if (mods.Sum(m => (long)(m?.Files?.Count ?? 0) + (m?.Refused?.Count ?? 0)) > MaxFiles) throw Refuse(Trf($"文件数量过多，最多 {MaxFiles} 个"));

        long total = 0;
        var result = new List<PackMod>();
        foreach (var mod in mods)
        {
            if (mod?.Files is null) throw Refuse(Tr("Mod 清单不完整"));
            var name = CleanText(mod.Name, 200) ?? throw Refuse(Tr("有一个 Mod 没有名称"));
            var files = new List<ModFile>();
            var filePaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var targets = new HashSet<InstallTarget>();
            var byLanguage = new HashSet<(InstallTarget, string?)>();
            foreach (var dto in mod.Files)
            {
                var file = ValidateFile(dto, name, manifest.FormatVersion);
                if (!filePaths.Add(file.LibraryPath)) throw Refuse(Trf($"“{name}”里有重复的文件：{file.LibraryPath}"));
                if (file.Target is not null && ((!targets.Add(file.Target) && file.Language is null) || !byLanguage.Add((file.Target, file.Language?.Language)) || (file.Language is not null && byLanguage.Contains((file.Target, null))))) throw Refuse(Trf($"“{name}”里有多个文件要装到同一个位置：{file.Target.RelativePath}"));
                if (file.Size > long.MaxValue - total) throw Refuse(Tr("文件大小不合理"));
                total += file.Size;
                files.Add(file);
            }
            foreach (var path in filePaths)
                for (var slash = path.LastIndexOf('/'); slash > 0; slash = path.LastIndexOf('/', slash - 1))
                    if (filePaths.Contains(path[..slash])) throw Refuse(Trf($"“{name}”里有文件和文件夹同名：{path[..slash]}"));
            var targetKeys = targets.Select(t => t.Key).ToHashSet(StringComparer.Ordinal);
            foreach (var key in targetKeys)
                for (var slash = key.LastIndexOf('/'); slash > 0; slash = key.LastIndexOf('/', slash - 1))
                    if (targetKeys.Contains(key[..slash])) throw Refuse(Trf($"“{name}”里有文件和文件夹要装到同一个位置"));
            if (targets.Count == 0) throw Refuse(Trf($"“{name}”里没有可以安装的文件"));
            var refused = new List<ModFile>();
            foreach (var dto in mod.Refused ?? [])
            {
                if (dto is null || manifest.FormatVersion < VersionWithGameDll) throw Refuse(Tr("Mod 清单不完整"));
                var path = CheckPath(dto.Path);
                if (dto.Size < 0 || !filePaths.Add(path) || !Enum.TryParse<RefusalReason>(dto.Reason, out var reason) || reason.ToString() != dto.Reason) throw Refuse(Trf($"“{name}”里有一个文件的记录看不懂：{path}"));
                refused.Add(new ModFile(path, FileKind.Injector, null, dto.Size, false) { Refused = new FileRefusal(reason, dto.OnlyAPart) });
            }
            if (mod.MapProject is not null)
            {
                var path = CheckPath(mod.MapProject);
                if (!path.EndsWith(".uproject", StringComparison.OrdinalIgnoreCase) || !filePaths.Add(path)) throw Refuse(Trf($"“{name}”里有一个文件的记录看不懂：{path}"));
                refused.Add(new ModFile(path, FileKind.Unknown, null, 0, false));
            }
            var settings = new List<PackSettings>();
            foreach (var dto in mod.Ue4ssSettings ?? [])
            {
                if (dto is null || !Enum.TryParse<Ue4ssLayout>(dto.Layout, out var layout) || layout.ToString() != dto.Layout || settings.Any(s => s.Layout == layout)) throw Refuse(Tr("Mod 清单不完整"));
                var path = CheckPath(dto.Path);
                if (dto.Content is null || dto.Content.Length > MaxDocumentSize || !path.Split('/')[^1].Equals(Contracts.Ue4ssSettings.FileName, StringComparison.OrdinalIgnoreCase) || !filePaths.Add(path)
                    || filePaths.Any(f => f.StartsWith(path + "/", StringComparison.OrdinalIgnoreCase) || path.StartsWith(f + "/", StringComparison.OrdinalIgnoreCase))) throw Refuse(Trf($"“{name}”里有一个文件的记录看不懂：{path}"));
                settings.Add(new PackSettings(path, layout, dto.Content));
            }
            bool IsOther(int place) => place >= 0 && place < mods.Count && place != result.Count && mod.Source?.IsPatch == true;
            int? patchOf = mod.PatchOf is { } original && IsOther(original) ? original : null;
            int[] alsoPatchOf = mod.AlsoPatchOf is { Count: <= PackFormat.MaxMods } more ? [.. more.Where(IsOther).Distinct()] : [];
            if (patchOf is null && mod.PatchOfFirst == true && alsoPatchOf.Length > 0 && alsoPatchOf[0] == mod.AlsoPatchOf![0]) (patchOf, alsoPatchOf) = (alsoPatchOf[0], alsoPatchOf[1..]);
            result.Add(new PackMod(name, CleanText(mod.Version, 100), CleanSource(mod.Source), CleanText(mod.Notes, 20_000), files)
            {
                Refused = refused, Settings = settings,
                // Skipped by programs before 1.3.5. One that makes no sense only costs itself: the mod is still a patch.
                PatchOf = patchOf,
                AlsoPatchOf = alsoPatchOf,
                PatchOfOnly = mod.PatchOfOnly == true,
            });
        }

        return new PackContents(CleanText(manifest.GroupName, 100) ?? throw Refuse(Tr("没有分组名称")), result,
            CleanText(manifest.GameBuildId, 50), manifest.CreatedAt, total);
    }

    private static ModFile ValidateFile(FileDto? dto, string mod, int version)
    {
        if (dto is null) throw Refuse(Tr("文件清单不完整"));
        var path = CheckPath(dto.Path);
        if (dto.Size < 0) throw Refuse(Trf($"文件大小不合理：{path}"));
        // Enum.TryParse also takes numbers and lists of names, neither of which we write.
        if (!Enum.TryParse<FileKind>(dto.Kind, out var kind) || kind.ToString() != dto.Kind) throw Refuse(Trf($"文件类型无法识别：{path}"));

        if (kind == FileKind.Ue4ssCore) throw Refuse(Trf($"“{mod}”里带有 UE4SS 本体，分组文件里不允许有它：{path}"));
        if (NeedsUe4ss(kind) && version < VersionWithUe4ss) throw Refuse(Trf($"“{mod}”里有这种分组文件不允许安装的脚本内容：{path}"));
        if (version < VersionFor(kind)) throw Refuse(Trf($"“{mod}”里有这种分组文件不允许安装的内容：{path}"));
        if (!IsPackable(kind))
        {
            if (dto.Target is not null || dto.TargetRoot is not null) throw Refuse(Trf($"“{mod}”里有不允许安装的文件带着安装位置：{path}"));
            var document = new ModFile(path, kind, null, dto.Size, true);
            return IsPackableDocument(document) ? document : throw Refuse(Trf($"“{mod}”里有不允许放进分组文件的内容：{path}"));
        }

        if (!Enum.TryParse<TargetRoot>(dto.TargetRoot, out var root) || root.ToString() != dto.TargetRoot) throw Refuse(Trf($"安装位置无法识别：{path}"));
        var target = InstallTarget.Create(root, CheckPath(dto.Target));
        if (!TargetFits(kind, target) || !string.Equals(Path.GetExtension(path), Path.GetExtension(target.RelativePath), StringComparison.OrdinalIgnoreCase))
            throw Refuse(Trf($"“{mod}”里有文件的安装位置不对：{target.RelativePath}"));
        // The other languages are never in the game together with it.
        var language = kind == FileKind.Pak && CleanText(dto.Language, 20) is { } l && CleanText(dto.LanguageGroup, 100) is { } g ? new FileLanguage(g, l) : null;
        var file = new ModFile(path, kind, target, dto.Size, true) { Language = language };
        if (dto.Unplaced is null) return file;
        if (kind != FileKind.GameDll || !Enum.TryParse<FileKind>(dto.Unplaced, out var before) || before.ToString() != dto.Unplaced || before.CanDeploy()) throw Refuse(Trf($"“{mod}”里有一个文件的记录看不懂：{path}"));
        return file with { AskedPlace = target, KindUnplaced = before, Refused = GameDllPaths.IsDll(target) ? new FileRefusal(RefusalReason.PlaceUnknown, false) : null };
    }

    private static bool TargetFits(FileKind kind, InstallTarget target)
    {
        if (NeedsUe4ss(kind))
            // Script files always name the new layout; only the load-order planner changes that.
            return Ue4ssPaths.Fits(kind, target) && Ue4ssPaths.ToLayout(target, Ue4ssLayout.New) == target
                && (kind == FileKind.LogicModPak || !IsDisguisedBundledFolder(target));
        if (NeedsReShade(kind)) return ReShadePaths.FitsMod(kind, target);
        if (kind == FileKind.GameDll) return GameDllPaths.Fits(target);
        if (kind == FileKind.GameConfig) return GameConfigPaths.Fits(target);
        var (root, folder) = kind switch
        {
            FileKind.Pak => (TargetRoot.Game, GameFolders.ManagedPaks),
            FileKind.FmodBank => (TargetRoot.Game, GameFolders.Fmod),
            FileKind.Movie => (TargetRoot.Game, GameFolders.Movies),
            FileKind.VoiceOver => (TargetRoot.Game, GameFolders.VoiceMod),
            FileKind.WorldGenSave => (TargetRoot.LocalAppData, GameFolders.SaveGames),
            _ => throw new ArgumentOutOfRangeException(nameof(kind)),
        };
        if (target.Root != root || !target.RelativePath.StartsWith(folder + "/", StringComparison.OrdinalIgnoreCase)) return false;
        var extension = Path.GetExtension(target.RelativePath).ToLowerInvariant();
        return kind switch
        {
            FileKind.Pak => extension == ".pak",
            FileKind.FmodBank => extension == ".bank",
            FileKind.Movie => extension == ".mp4",
            FileKind.VoiceOver => extension is ".ogg" or ".csv",
            _ => WorldGenName().IsMatch(target.RelativePath[(folder.Length + 1)..]),
        };
    }

    private static string CheckPath(string? path)
    {
        if (!SafePath.TryNormalize(path, out var normalized, out var reason)) throw Refuse(reason);
        // Two spellings of one path would get past the checks for duplicates.
        if (normalized != path) throw Refuse(Trf($"路径写法不规范：{path}"));
        if (path.Length > MaxPathLength || path.Split('/').Any(s => s.Length > MaxSegmentLength)) throw Refuse(Tr("路径太长"));
        return normalized;
    }

    private static ModSource CleanSource(SourceDto? source)
    {
        if (source is null) return new ModSource(null, null, null, null, null);
        var sha = source.Sha256 is { Length: 64 } s && s.All(char.IsAsciiHexDigit) ? s : null;
        return new ModSource(LeafName(source.OriginalFileName), sha, source.NexusModId is > 0 ? source.NexusModId : null,
            CleanText(source.NexusVersion, 100), source.NexusUploadedAt) { NexusFileId = source.NexusFileId is > 0 ? source.NexusFileId : null, IsPatch = source.IsPatch };
    }

    public static SourceDto ToDto(ModSource source) => new(LeafName(source.OriginalFileName), source.Sha256, source.NexusModId,
        source.NexusVersion, source.NexusUploadedAt?.ToUniversalTime(), source.NexusFileId, source.IsPatch);

    /// <summary>A folder in front of the name would tell the user name of the exporting PC.</summary>
    private static string? LeafName(string? path) => CleanText(path?.Split('/', '\\')[^1], 255);

    /// <summary>Texts are shown to the user: no control characters and no marks that reverse the reading direction.</summary>
    public static string? CleanText(string? text, int maxLength)
    {
        if (text is null) return null;
        var clean = new string([.. text.Where(c => !(char.IsControl(c) && c is not ('\n' or '\r' or '\t')) && c is not ((>= '\u202A' and <= '\u202E') or (>= '\u2066' and <= '\u2069')))]).Trim();
        if (clean.Length > maxLength) clean = clean[..(char.IsHighSurrogate(clean[maxLength - 1]) ? maxLength - 1 : maxLength)];
        return clean.Length == 0 ? null : clean;
    }

    public static PackRuleException Refuse(string reason) => new(reason);
}

/// <summary>A pack breaks a rule. Reader and exporter tell the user different things about it.</summary>
internal sealed class PackRuleException(string reason) : Exception(reason);
