using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using RonMods.Contracts;

namespace RonMods.Library;

// The on-disk format. These types are deliberately separate from the contract records and every property has an
// explicit JSON name, so renaming something in Contracts can never change what is written to a player's disk.

internal sealed class SettingsFile
{
    [JsonPropertyName("format")] public int Format { get; set; }
    [JsonPropertyName("gameRoot")] public string? GameRoot { get; set; }
    [JsonPropertyName("libraryRoot")] public string? LibraryRoot { get; set; }
    [JsonPropertyName("activeProfileId")] public Guid? ActiveProfileId { get; set; }
    [JsonPropertyName("lastDeployedBuildId")] public string? LastDeployedBuildId { get; set; }
    [JsonPropertyName("enableAfterImport")] public bool EnableAfterImport { get; set; } = true;
    /// <summary>Nullable so that a file written before this setting existed reads as the default, true.</summary>
    [JsonPropertyName("keepSeparateCopies")] public bool? KeepSeparateCopies { get; set; }
    [JsonPropertyName("language"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? Language { get; set; }
    [JsonPropertyName("highestPriorityFirst"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public bool HighestPriorityFirst { get; set; }
    [JsonPropertyName("columnWidths"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public Dictionary<string, double>? ColumnWidths { get; set; }
    [JsonPropertyName("theme"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? Theme { get; set; }
    [JsonPropertyName("autoUpdate")] public bool? AutoUpdate { get; set; }
    [JsonPropertyName("libraryStaysAt"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? LibraryStaysAt { get; set; }
    [JsonPropertyName("ignoredVortexRecords"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? IgnoredVortexRecords { get; set; }
    /// <summary>Id from the marker file of the library at <see cref="LibraryRoot"/> (or at the default place).</summary>
    [JsonPropertyName("libraryId")] public Guid? LibraryId { get; set; }

    /// <summary>Fields written by a newer minor version; kept so that saving here does not drop them.</summary>
    [JsonExtensionData] public Dictionary<string, JsonElement>? Extra { get; set; }
}

internal sealed class LibraryFile
{
    [JsonPropertyName("format")] public int Format { get; set; }
    [JsonPropertyName("mods")] public List<ModDto?>? Mods { get; set; }
    /// <summary>Our copy of UE4SS; left out when there is none.</summary>
    [JsonPropertyName("loader"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public ModDto? Loader { get; set; }
    /// <summary>Our copy of ronbank, since 0.7.0; left out when there is none.</summary>
    [JsonPropertyName("bankLoader"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public ModDto? BankLoader { get; set; }
    /// <summary>Our copy of ReShade, since 0.8.0; left out when there is none.</summary>
    [JsonPropertyName("reshade"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public ModDto? ReShade { get; set; }
}

/// <summary>The file inside every mod folder. It repeats the library entry so the library can be rebuilt from the folders.</summary>
internal sealed class ModMetaFile
{
    [JsonPropertyName("format")] public int Format { get; set; }
    /// <summary><see cref="LoaderKind.Role"/> for our copies of UE4SS, ronbank and ReShade; left out for mods.</summary>
    [JsonPropertyName("role"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? Role { get; set; }
    [JsonPropertyName("mod")] public ModDto? Mod { get; set; }
}

internal sealed class ModDto
{
    [JsonPropertyName("id")] public Guid Id { get; set; }
    [JsonPropertyName("name")] public string? Name { get; set; }
    [JsonPropertyName("folder")] public string? Folder { get; set; }
    [JsonPropertyName("version")] public string? Version { get; set; }
    /// <summary>Changes whenever the files of the mod are replaced; tells an interrupted replace apart from a finished one.</summary>
    [JsonPropertyName("revision")] public Guid Revision { get; set; }
    [JsonPropertyName("importedAt")] public DateTimeOffset ImportedAt { get; set; }
    [JsonPropertyName("notes")] public string? Notes { get; set; }
    /// <summary>
    /// Since 0.7.2; left out without tags. Any value passes, see <see cref="StoreFormat.ReadTags"/>: a tag must never be the
    /// reason that a mod cannot be read. Older versions keep it as an unknown field.
    /// </summary>
    [JsonPropertyName("tags"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public JsonElement? Tags { get; set; }
    /// <summary>List of <see cref="ChoiceDto"/>; left out when there is nothing to choose. Any value passes, as with the tags.</summary>
    [JsonPropertyName("choices"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public JsonElement? Choices { get; set; }
    [JsonPropertyName("source")] public SourceDto? Source { get; set; }
    // "parts" and "ue4ss" are there for people who open the file. They are worked out again on every save and never
    // read; as JsonElement any value typed in by hand passes without making the whole file unreadable.
    [JsonPropertyName("parts"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public JsonElement? Parts { get; set; }
    [JsonPropertyName("ue4ss"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public JsonElement? Ue4ss { get; set; }
    [JsonPropertyName("files")] public List<FileDto?>? Files { get; set; }

    /// <summary>Fields written by a newer minor version; kept so that saving here does not drop them.</summary>
    [JsonExtensionData] public Dictionary<string, JsonElement>? Extra { get; set; }
}

/// <summary>What ronmods-mod.json tells about the UE4SS part of a mod. Only ever written.</summary>
internal sealed class Ue4ssDto
{
    [JsonPropertyName("folders")] public required IReadOnlyList<string> Folders { get; init; }
    [JsonPropertyName("madeForLayout")] public required string MadeForLayout { get; init; }
    [JsonPropertyName("version")] public string? Version { get; init; }
    [JsonPropertyName("hasNativeDll")] public bool HasNativeDll { get; init; }
    [JsonPropertyName("needsBpModLoader")] public bool NeedsBpModLoader { get; init; }
    [JsonPropertyName("playerFiles")] public required IReadOnlyList<string> PlayerFiles { get; init; }
    /// <summary>Relative to the app's data folder.</summary>
    [JsonPropertyName("playerFilesKeptIn")] public required IReadOnlyList<string> PlayerFilesKeptIn { get; init; }
}

internal sealed class SourceDto
{
    [JsonPropertyName("originalFileName")] public string? OriginalFileName { get; set; }
    [JsonPropertyName("sha256")] public string? Sha256 { get; set; }
    [JsonPropertyName("nexusModId")] public int? NexusModId { get; set; }
    [JsonPropertyName("nexusVersion")] public string? NexusVersion { get; set; }
    [JsonPropertyName("nexusUploadedAt")] public DateTimeOffset? NexusUploadedAt { get; set; }
    [JsonPropertyName("nexusFileId")] public long? NexusFileId { get; set; }
    [JsonPropertyName("isPatch")] public bool? IsPatch { get; set; }
}

internal sealed class FileDto
{
    [JsonPropertyName("path")] public string? Path { get; set; }
    [JsonPropertyName("kind")] public string? Kind { get; set; }
    /// <summary>Null together with <see cref="Target"/> when the file is not installable.</summary>
    [JsonPropertyName("targetRoot")] public string? TargetRoot { get; set; }
    [JsonPropertyName("target")] public string? Target { get; set; }
    [JsonPropertyName("size")] public long Size { get; set; }
    [JsonPropertyName("selected")] public bool Selected { get; set; }
    // Written only; see ModDto.Parts.
    [JsonPropertyName("part"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public JsonElement? Part { get; set; }
    [JsonPropertyName("editable"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public JsonElement? Editable { get; set; }
    // Read, but a value that makes no sense counts as absent.
    /// <summary>In the library although not selected. Older versions keep it as an unknown field and see a file that was left out.</summary>
    [JsonPropertyName("kept"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public JsonElement? Kept { get; set; }
    [JsonPropertyName("generated"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public JsonElement? Generated { get; set; }
    [JsonPropertyName("sha256"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public JsonElement? Sha256 { get; set; }
    /// <summary>"ronbank" for a file of ronbank in a mod; see <see cref="StoreFormat.ToDto(StoredMod)"/>.</summary>
    [JsonPropertyName("loader"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public JsonElement? Loader { get; set; }
    /// <summary>For a preset, a shader or a file of ReShade in a mod: <see cref="ReShadeFileDto"/>. Any value passes, one that makes no sense counts as absent.</summary>
    [JsonPropertyName("reshade"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public JsonElement? ReShade { get; set; }
    // Both or neither.
    [JsonPropertyName("language"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public JsonElement? Language { get; set; }
    [JsonPropertyName("languageGroup"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public JsonElement? LanguageGroup { get; set; }

    [JsonExtensionData] public Dictionary<string, JsonElement>? Extra { get; set; }
}

internal sealed class ChoiceDto
{
    [JsonPropertyName("id")] public string? Id { get; set; }
    [JsonPropertyName("title")] public string? Title { get; set; }
    /// <summary>True: any number of options, otherwise exactly one.</summary>
    [JsonPropertyName("many")] public bool Many { get; set; }
    [JsonPropertyName("options")] public List<OptionDto?>? Options { get; set; }
}

internal sealed class OptionDto
{
    [JsonPropertyName("id")] public string? Id { get; set; }
    [JsonPropertyName("title")] public string? Title { get; set; }
    [JsonPropertyName("picked")] public bool Picked { get; set; }
    [JsonPropertyName("files")] public List<string?>? Files { get; set; }
}

/// <summary>What versions before 0.8.0 would lose when they save: the real kind, and a hash they do not keep for the kind they see.</summary>
internal sealed class ReShadeFileDto
{
    [JsonPropertyName("kind")] public required string Kind { get; init; }
    [JsonPropertyName("sha256"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? Sha256 { get; init; }
}

internal sealed class ProfilesFile
{
    [JsonPropertyName("format")] public int Format { get; set; }
    [JsonPropertyName("profiles")] public List<ProfileDto?>? Profiles { get; set; }
}

internal sealed class ProfileDto
{
    [JsonPropertyName("id")] public Guid Id { get; set; }
    [JsonPropertyName("name")] public string? Name { get; set; }
    [JsonPropertyName("order")] public List<Guid>? Order { get; set; }
    [JsonPropertyName("enabled")] public List<Guid>? Enabled { get; set; }
    /// <summary>Per mod the picked options by choice; left out when there are none. An older version drops it, and the answers from the import count again.</summary>
    [JsonPropertyName("choices"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public JsonElement? Choices { get; set; }
}

[JsonSourceGenerationOptions(WriteIndented = true, DefaultIgnoreCondition = JsonIgnoreCondition.Never)]
[JsonSerializable(typeof(SettingsFile))]
[JsonSerializable(typeof(LibraryFile))]
[JsonSerializable(typeof(ModMetaFile))]
[JsonSerializable(typeof(LibraryMoveFile))]
[JsonSerializable(typeof(ProfilesFile))]
[JsonSerializable(typeof(LibraryMarkerFile))]
[JsonSerializable(typeof(LibraryPointerFile))]
[JsonSerializable(typeof(Ue4ssDto))]
[JsonSerializable(typeof(ReShadeFileDto))]
[JsonSerializable(typeof(IReadOnlyList<string>))]
[JsonSerializable(typeof(List<ChoiceDto>))]
[JsonSerializable(typeof(Dictionary<Guid, Dictionary<string, List<string>>>))]
[JsonSerializable(typeof(string))]
[JsonSerializable(typeof(bool))]
internal sealed partial class StoreJsonContext : JsonSerializerContext
{
    /// <summary>
    /// Indented, and Chinese text stays readable instead of being written as \uXXXX. Reading forgives comments and a
    /// trailing comma, the usual traces of a file edited by hand.
    /// </summary>
    public static StoreJsonContext Readable { get; } = new(new JsonSerializerOptions
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    });
}

/// <summary>A library entry plus what only the store needs to know about it.</summary>
internal sealed record StoredMod(ModPackage Package, Guid Revision)
{
    /// <summary>Fields of the entry this version does not know.</summary>
    public Dictionary<string, JsonElement>? Extra { get; init; }

    /// <summary>The same for its files, by library path. Dropped together with the files when a mod is replaced.</summary>
    public IReadOnlyDictionary<string, Dictionary<string, JsonElement>>? FileExtra { get; init; }
}

/// <summary>A loader that the library keeps one copy of, beside the mods.</summary>
internal sealed class LoaderKind
{
    public static readonly LoaderKind Ue4ss = new() { Id = IModStore.LoaderId, Name = "UE4SS", Role = "ue4ss", Step = "loader", Files = FileKind.Ue4ssCore, Fits = t => Ue4ssPaths.Fits(FileKind.Ue4ssCore, t) };
    public static readonly LoaderKind Ronbank = new() { Id = IModStore.BankLoaderId, Name = "ronbank", Role = "ronbank", Step = "bank-loader", Files = FileKind.BankLoader, Fits = RonbankPaths.Fits, MainFile = RonbankPaths.DllName };
    public static readonly LoaderKind ReShade = new() { Id = IModStore.ReShadeId, Name = "ReShade", Role = "reshade", Step = "reshade", Files = FileKind.ReShadeCore, Fits = ReShadePaths.Fits, Also = (FileKind.ReShadeShader, t => ReShadePaths.FitsMod(FileKind.ReShadeShader, t)), MainFile = ReShadePaths.DllName };
    public static readonly IReadOnlyList<LoaderKind> All = [Ue4ss, Ronbank, ReShade];

    public required Guid Id { get; init; }
    public required string Name { get; init; }
    /// <summary>"role" in its ronmods-mod.json, and the name of its folder. On players' disks: never change it.</summary>
    public required string Role { get; init; }
    /// <summary>Name for <see cref="ModStore.Fault"/>.</summary>
    public required string Step { get; init; }
    public required FileKind Files { get; init; }
    public required Func<InstallTarget, bool> Fits { get; init; }
    /// <summary>Another kind of file that comes with it.</summary>
    public (FileKind Kind, Func<InstallTarget, bool> Fits)? Also { get; init; }
    /// <summary>A copy without this file is of no use. Null when that is not checked.</summary>
    public string? MainFile { get; init; }

    public static LoaderKind? Of(Guid id) => All.FirstOrDefault(k => k.Id == id);
    public static LoaderKind? Of(FileKind files) => All.FirstOrDefault(k => k.Files == files);

    /// <summary>What the player has to drop in to get a new copy.</summary>
    public string Download => this == ReShade ? ReShadePaths.DownloadName : Trf($"{Name} 的压缩包");

    public ModDto? EntryIn(LibraryFile? file) => this == Ue4ss ? file?.Loader : this == Ronbank ? file?.BankLoader : file?.ReShade;
    public bool IsPart(ModFile file) => file is { Selected: true, Target: { } target } && ((file.Kind == Files && Fits(target)) || (Also is { } also && file.Kind == also.Kind && also.Fits(target)));
    public bool IsUsable(IReadOnlyList<ModFile> files) => MainFile is null || files.Any(f => f.Target!.RelativePath.EndsWith("/" + MainFile, StringComparison.OrdinalIgnoreCase));
}

internal static class StoreFormat
{
    /// <summary>
    /// Major format number of all four files. Raised only for a change an older program would misread; new optional
    /// fields do not raise it. A file with a higher number is never loaded and never overwritten.
    /// </summary>
    public const int Current = 1;

    /// <summary>Lives in the root of every mod folder. A mod may not contain a file of this name itself.</summary>
    public const string ModMetaFileName = "ronmods-mod.json";

    /// <summary>The files whose hash is kept: those a player may edit in the game folder, and shaders, which several mods bring in the same version.</summary>
    public static bool IsHashed(ModFile file) => file.InLibrary && (file.Kind is FileKind.Ue4ssMod or FileKind.Ue4ssCore or FileKind.BankLoader || IsReShade(file.Kind));

    private static bool IsReShade(FileKind kind) => kind is FileKind.ReShadePreset or FileKind.ReShadeShader or FileKind.ReShadeCore;

    /// <summary>Reads the top-level "format" number without interpreting the rest. Null when missing or not valid JSON.</summary>
    public static int? PeekFormat(ReadOnlySpan<byte> utf8)
    {
        try
        {
            var reader = new Utf8JsonReader(utf8, new JsonReaderOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
            if (!reader.Read() || reader.TokenType != JsonTokenType.StartObject) return null;
            while (reader.Read() && reader.TokenType == JsonTokenType.PropertyName)
            {
                var isFormat = reader.ValueTextEquals("format"u8);
                if (!reader.Read()) return null;
                if (isFormat) return reader.TokenType == JsonTokenType.Number && reader.TryGetInt32(out var value) ? value : null;
                reader.Skip();
            }
            return null;
        }
        catch (JsonException) { return null; }
    }

    /// <remarks>
    /// A version drops a file whose kind it does not know from the record for good. So a file of ronbank (new in 0.7.0) or for
    /// ReShade (new in 0.8.0) in a mod is written as what older versions take it for, an injector, with a mark that they keep as
    /// an unknown field. An injector is never installed, whatever its target. The copies in <see cref="LibraryFile.BankLoader"/>
    /// and <see cref="LibraryFile.ReShade"/> need no such care: they never read them.
    /// </remarks>
    public static ModDto ToDto(StoredMod stored)
    {
        var mod = stored.Package;
        var isLoader = LoaderKind.Of(mod.Id) is not null;
        bool IsMarked(ModFile file) => !isLoader && IsReShade(file.Kind);
        return new ModDto
        {
            Id = mod.Id,
            Name = mod.Name,
            Folder = mod.FolderName,
            Version = mod.Version,
            Revision = stored.Revision,
            ImportedAt = mod.ImportedAt,
            Notes = mod.Notes,
            Tags = CleanTags(mod.Tags) is { Count: > 0 } tags ? JsonSerializer.SerializeToElement(tags, StoreJsonContext.Readable.IReadOnlyListString) : null,
            Source = new SourceDto
            {
                OriginalFileName = mod.Source.OriginalFileName,
                Sha256 = mod.Source.Sha256,
                NexusModId = mod.Source.NexusModId,
                NexusVersion = mod.Source.NexusVersion,
                NexusUploadedAt = mod.Source.NexusUploadedAt,
                NexusFileId = mod.Source.NexusFileId,
                IsPatch = mod.Source.IsPatch,
            },
            Files = mod.Files.Select(f => (FileDto?)new FileDto
            {
                Path = f.LibraryPath,
                Kind = (IsLeftOutRonbank(f) || IsMarked(f) ? FileKind.Injector : f.Kind).ToString(),
                Loader = IsLeftOutRonbank(f) ? Element(LoaderKind.Ronbank.Role) : null,
                ReShade = IsMarked(f) ? JsonSerializer.SerializeToElement(new ReShadeFileDto { Kind = f.Kind.ToString(), Sha256 = f.Sha256 }, StoreJsonContext.Readable.ReShadeFileDto) : null,
                TargetRoot = f.Target?.Root.ToString(),
                Target = f.Target?.RelativePath,
                Size = f.Size,
                Selected = f.Selected,
                Part = Element(PartName(f.Part)),
                Editable = f.Editable ? True : null,
                Kept = f is { Kept: true, Selected: false } ? True : null,
                Generated = f.Generated ? True : null,
                Sha256 = f.Sha256 is null || IsMarked(f) ? null : Element(f.Sha256),
                Language = f.Language is null ? null : Element(f.Language.Language),
                LanguageGroup = f.Language is null ? null : Element(f.Language.Group),
                Extra = stored.FileExtra?.GetValueOrDefault(f.LibraryPath),
            }).ToList(),
            Parts = JsonSerializer.SerializeToElement(
                mod.InstallFiles.Select(f => f.Part).Distinct().Order().Select(PartName).ToArray(), StoreJsonContext.Readable.IReadOnlyListString),
            Choices = mod.Choices.Count == 0 ? null : JsonSerializer.SerializeToElement(mod.Choices.Select(ToDto).ToList(), StoreJsonContext.Readable.ListChoiceDto),
            Ue4ss = mod.Ue4ss is { } ue4ss ? JsonSerializer.SerializeToElement(ToDto(ue4ss), StoreJsonContext.Readable.Ue4ssDto) : null,
            Extra = stored.Extra,
        };
    }

    private static ChoiceDto ToDto(ModChoice choice) => new()
    {
        Id = choice.Id,
        Title = choice.Title,
        Many = choice.Mode == SelectionMode.AnyNumber,
        Options = [.. choice.Options.Select(o => new OptionDto { Id = o.Id, Title = o.Title, Picked = o.Picked, Files = [.. o.Files] })],
    };

    /// <summary>What can be used of whatever stands there. Without its choices a mod is still whole: it stays with what is selected.</summary>
    private static IReadOnlyList<ModChoice> ReadChoices(JsonElement? json, IReadOnlyList<ModFile> files)
    {
        if (json is not { ValueKind: JsonValueKind.Array } list) return [];
        try
        {
            var read = list.Deserialize(StoreJsonContext.Readable.ListChoiceDto)!;
            return ModChoices.Usable(read.Where(c => c is not null).Select(c => new ModChoice(c.Id ?? "", c.Title ?? "", c.Many ? SelectionMode.AnyNumber : SelectionMode.ExactlyOne,
                [.. (c.Options ?? []).OfType<OptionDto>().Select(o => new ModOption(o.Id ?? "", o.Title ?? "", [.. (o.Files ?? []).Select(f => f ?? "")], o.Picked))])), files);
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException) { return []; }
    }

    public static JsonElement? WriteChoices(Profile profile) => profile.Choices.Count == 0 ? null
        : JsonSerializer.SerializeToElement(profile.Choices.ToDictionary(m => m.Key, m => m.Value.ToDictionary(c => c.Key, c => c.Value.Order(StringComparer.Ordinal).ToList())),
            StoreJsonContext.Readable.DictionaryGuidDictionaryStringListString);

    /// <summary>Broken answers cost only themselves: the ones from the import count.</summary>
    public static IReadOnlyDictionary<Guid, IReadOnlyDictionary<string, IReadOnlySet<string>>> ReadChoices(JsonElement? json)
    {
        var result = new Dictionary<Guid, IReadOnlyDictionary<string, IReadOnlySet<string>>>();
        if (json is not { ValueKind: JsonValueKind.Object } all) return result;
        try
        {
            foreach (var (mod, choices) in all.Deserialize(StoreJsonContext.Readable.DictionaryGuidDictionaryStringListString)!)
                if (choices is { Count: > 0 }) result[mod] = choices.Where(c => c.Value is not null).ToDictionary(c => c.Key, c => (IReadOnlySet<string>)c.Value.OfType<string>().ToHashSet());
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException) { result.Clear(); }
        return result;
    }

    private static bool IsLeftOutRonbank(ModFile file) => file is { Kind: FileKind.BankLoader, Selected: false, Target: null };

    private static readonly JsonElement True = JsonSerializer.SerializeToElement(true, StoreJsonContext.Readable.Boolean);

    private static JsonElement Element(string text) => JsonSerializer.SerializeToElement(text, StoreJsonContext.Readable.String);

    private static string PartName(ModPart part) => part switch
    {
        ModPart.Pak => "pak",
        ModPart.LogicMod => "logicMod",
        ModPart.Script => "script",
        ModPart.Shared => "shared",
        ModPart.Loader => "loader",
        _ => "other",
    };

    private static Ue4ssDto ToDto(Ue4ssInfo info) => new()
    {
        Folders = info.Folders,
        MadeForLayout = info.MadeForLayout switch { Ue4ssLayout.New => "new", Ue4ssLayout.Old => "old", _ => "unknown" },
        Version = info.BundledVersion,
        HasNativeDll = info.HasNativeDll,
        NeedsBpModLoader = info.NeedsBpModLoader,
        PlayerFiles = info.PlayerFiles,
        PlayerFilesKeptIn = [.. info.Folders.Select(f => $"{Ue4ssPaths.PlayerFilesFolder}/{f}")],
    };

    /// <summary>
    /// Turns a stored entry back into a mod. Nothing in the file is trusted: the folder name and every path are
    /// validated again, because they end up in paths that are written to and deleted from.
    /// Returns null when the entry as a whole is unusable; single bad files are dropped and counted.
    /// </summary>
    public static StoredMod? FromDto(ModDto? dto, out int droppedFiles)
    {
        droppedFiles = 0;
        if (dto is null || dto.Id == Guid.Empty || !FolderNames.IsValid(dto.Folder)) return null;
        var files = new List<ModFile>(dto.Files?.Count ?? 0);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var fileExtra = new Dictionary<string, Dictionary<string, JsonElement>>(StringComparer.OrdinalIgnoreCase);
        foreach (var f in dto.Files ?? [])
        {
            if (TryReadFile(f, out var file) && seen.Add(file.LibraryPath))
            {
                files.Add(file);
                if (f!.Extra is { Count: > 0 } extra) fileExtra[file.LibraryPath] = extra;
            }
            else droppedFiles++;
        }
        var s = dto.Source;
        var package = new ModPackage(
            dto.Id,
            string.IsNullOrWhiteSpace(dto.Name) ? dto.Folder! : dto.Name,
            dto.Folder!,
            dto.Version,
            new ModSource(s?.OriginalFileName, s?.Sha256, s?.NexusModId, s?.NexusVersion, s?.NexusUploadedAt) { NexusFileId = s?.NexusFileId, IsPatch = s?.IsPatch },
            dto.ImportedAt,
            CopyMarks.Repair(files),
            dto.Notes) { Tags = ReadTags(dto.Tags) };
        package = package with { Choices = ReadChoices(dto.Choices, package.Files) };
        return new StoredMod(package, dto.Revision) { Extra = dto.Extra, FileExtra = fileExtra.Count > 0 ? fileExtra : null };
    }

    /// <summary>What can be used of whatever stands there; the rest is left out without a word.</summary>
    private static IReadOnlyList<string> ReadTags(JsonElement? json)
    {
        if (json is not { ValueKind: JsonValueKind.Array } list) return [];
        return CleanTags(list.EnumerateArray().Select(TextOf));
    }

    private static string? TextOf(JsonElement value)
    {
        if (value.ValueKind != JsonValueKind.String) return null;
        // An escaped half of a character ("\ud83d") is valid JSON, but no text.
        try { return value.GetString(); }
        catch (InvalidOperationException) { return null; }
    }

    /// <summary>The rules of <see cref="ModTags"/>: cleaned, each once, not too many.</summary>
    public static IReadOnlyList<string> CleanTags(IEnumerable<string?>? tags)
    {
        var clean = (tags ?? []).Select(ModTags.Clean).OfType<string>().Where(IsWholeText).Distinct(ModTags.Comparer).Take(ModTags.MaxPerMod).ToArray();
        // The one empty list there is, so that two mods without tags stay equal.
        return clean.Length == 0 ? [] : clean;
    }

    /// <summary>False for half a character, which older versions could read but not write again.</summary>
    private static bool IsWholeText(string text)
    {
        for (var i = 0; i < text.Length; i++)
        {
            if (!char.IsSurrogate(text[i])) continue;
            if (i + 1 >= text.Length || !char.IsSurrogatePair(text[i], text[i + 1])) return false;
            i++;
        }
        return true;
    }

    /// <summary>A tag looks the same on every mod; the first mod that has it decides.</summary>
    public static void AlignTags(List<StoredMod> mods)
    {
        var written = new Dictionary<string, string>(ModTags.Comparer);
        for (var i = 0; i < mods.Count; i++)
        {
            var tags = mods[i].Package.Tags;
            var aligned = tags.Select(t => written.TryGetValue(t, out var known) ? known : written[t] = t).ToList();
            if (!aligned.SequenceEqual(tags, StringComparer.Ordinal)) mods[i] = mods[i] with { Package = mods[i].Package with { Tags = aligned } };
        }
    }

    /// <summary>A mod entry. Only our own copies of UE4SS, ronbank and ReShade may install their files, so in a mod they are never more than a name.</summary>
    public static StoredMod? ModFromDto(ModDto? dto, out int droppedFiles)
    {
        if (FromDto(dto, out droppedFiles) is not { } stored || LoaderKind.Of(stored.Package.Id) is not null) return null;
        if (!stored.Package.Files.Any(IsInstalledLoader)) return stored;
        return stored with { Package = stored.Package with { Files = [.. stored.Package.Files.Select(f => IsInstalledLoader(f) ? f with { Target = null, Selected = false, Kept = false, Sha256 = null } : f)] } };
    }

    /// <summary>The entry of our copy of a loader. Files that may not be part of it are dropped.</summary>
    public static StoredMod? LoaderFromDto(LoaderKind kind, ModDto? dto, out int droppedFiles)
    {
        if (FromDto(dto, out droppedFiles) is not { } stored || stored.Package.Id != kind.Id) return null;
        var files = stored.Package.Files.Where(kind.IsPart).ToList();
        droppedFiles += stored.Package.Files.Count - files.Count;
        return files.Count == 0 || !kind.IsUsable(files) ? null : stored with { Package = stored.Package with { FolderName = kind.Role, Files = files } };
    }

    public static bool IsInstalledLoader(ModFile file) => LoaderKind.Of(file.Kind) is not null && (file.Selected || file.Target is not null);

    private static bool TryReadFile(FileDto? dto, out ModFile file)
    {
        file = null!;
        if (dto is null || dto.Size < 0) return false;
        if (!SafePath.TryNormalize(dto.Path, out var path, out _)) return false;
        if (path.Equals(ModMetaFileName, StringComparison.OrdinalIgnoreCase)) return false;
        if (!TryParseName<FileKind>(dto.Kind, out var kind)) return false;
        InstallTarget? target = null;
        if (dto.Target is not null || dto.TargetRoot is not null)
        {
            if (!TryParseName<TargetRoot>(dto.TargetRoot, out var root)) return false;
            if (!SafePath.TryNormalize(dto.Target, out var relative, out _)) return false;
            target = InstallTarget.Create(root, relative);
        }
        if (kind == FileKind.Injector && target is null && !dto.Selected && dto.Loader is { ValueKind: JsonValueKind.String } loader && loader.ValueEquals(LoaderKind.Ronbank.Role))
            kind = FileKind.BankLoader;
        var sha256 = dto.Sha256;
        if (kind == FileKind.Injector && dto.ReShade is { ValueKind: JsonValueKind.Object } mark && mark.TryGetProperty("kind", out var name)
            && name.ValueKind == JsonValueKind.String && TryParseName<FileKind>(TextOf(name), out var marked) && IsReShade(marked))
        {
            kind = marked;
            sha256 = mark.TryGetProperty("sha256", out var kept) ? kept : null;
        }
        file = new ModFile(path, kind, target, dto.Size, dto.Selected) { Generated = dto.Generated is { ValueKind: JsonValueKind.True }, Kept = !dto.Selected && target is not null && dto.Kept is { ValueKind: JsonValueKind.True } };
        if (IsHashed(file) && sha256 is { ValueKind: JsonValueKind.String } text && TextOf(text) is { Length: 64 } hash && hash.All(char.IsAsciiHexDigit))
            file = file with { Sha256 = hash.ToLowerInvariant() };
        if (dto.Language is { ValueKind: JsonValueKind.String } language && dto.LanguageGroup is { ValueKind: JsonValueKind.String } group)
            file = file with { Language = new FileLanguage(group.GetString()!, language.GetString()!) };
        return true;
    }

    /// <summary>Names only: Enum.TryParse alone would also accept "7" and produce a value that does not exist.</summary>
    private static bool TryParseName<T>(string? text, out T value) where T : struct, Enum
    {
        value = default;
        return !string.IsNullOrEmpty(text) && !char.IsAsciiDigit(text[0]) && text[0] != '-' && text[0] != '+'
            && Enum.TryParse(text, ignoreCase: false, out value) && Enum.IsDefined(value);
    }
}
