using System.Text.RegularExpressions;
using RonMods.Contracts;

namespace RonMods.Analysis;

/// <summary>
/// Finds what belongs to ReShade in an archive: presets, shaders with their textures, and ReShade itself. Works on the whole
/// listing, because a picture is a texture only when there are shaders or presets, and where it lies says which it is.
/// </summary>
internal static partial class ReShadeFiles
{
    /// <summary>What a file is. A place only for presets, shaders and textures.</summary>
    public readonly record struct Place(FileKind Kind, string? Target);

    private static readonly HashSet<string> Effects = new(StringComparer.Ordinal) { ".fx", ".fxh", ".addonfx" };

    // Text that shaders include.
    private static readonly HashSet<string> Includes = new(StringComparer.Ordinal) { ".h", ".hh", ".hpp", ".hlsl", ".hlsli", ".glsl", ".inc", ".cginc", ".fxi", ".cfg" };

    private static readonly HashSet<string> Pictures = new(StringComparer.Ordinal)
    {
        ".png", ".jpg", ".jpeg", ".bmp", ".tga", ".dds", ".cube", ".raw", ".gif", ".hdr", ".tif", ".tiff", ".exr",
    };

    // Nobody shows a preview in these formats.
    private static readonly HashSet<string> OnlyTextures = new(StringComparer.Ordinal) { ".cube", ".dds", ".tga" };

    // Left in the shader folders by their authors.
    private static readonly HashSet<string> Leftovers = new(StringComparer.Ordinal)
    {
        "", ".kra", ".xcf", ".psd", ".pdn", ".blend", ".svg", ".md", ".pdf", ".rtf", ".doc", ".docx", ".html", ".htm", ".json", ".yml", ".yaml", ".log", ".bak", ".gitignore", ".gitattributes",
    };

    [GeneratedRegex(@"read[\s_-]*me|licen[sc]e|copying|credits?|change[\s_-]*log|help|install|instruction|how[\s_-]*to|notes?$|必读|说明|自述|教程", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex DocumentName();

    // "preview.png", "Screenshots/1.jpg", and the names Steam gives to screenshots. Only words that no shader has for its textures:
    // one picture too many does no harm, one that is missing does.
    [GeneratedRegex(@"(?<![a-z])(previews?|screen[\s_-]*shots?|thumb(nail)?s?|showcase|comparisons?|before[\s_-]*(and|&|vs)?[\s_-]*after|install(ation|ing)?|instructions?|how[\s_-]*to|read[\s_-]*me)(?![a-z])|预览|截图|说明|对比图|效果图|教程|^\d{14}_\d+", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex PreviewName();

    // Names that say nothing in a list of presets: "ReShadePreset", "ReShade", "Preset 2", "DefaultPreset".
    [GeneratedRegex(@"^(my|new|default)?[\s_-]*(re[\s_-]?shade)?[\s_-]*(my|new|default)?[\s_-]*(presets?)?[\s_-]*(?<number>\d*)([\s_-]*(copy|副本)|\s*\(\d+\))*$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex EmptyName();

    private static readonly HashSet<string> GameFolderNames = new(StringComparer.Ordinal) { "readyornot", "ready or not", "binaries", "win64" };

    // The logs have the name of the dll, in old versions as well.
    [GeneratedRegex(@"^(reshade.*|dxgi|d3d1[012])\.log\d*$", RegexOptions.CultureInvariant)]
    private static partial Regex LogName();

    /// <param name="items">Files that nothing else in the game wants.</param>
    /// <param name="modName">For presets whose own name says nothing.</param>
    /// <returns>By path in the archive. Files that are not in it are what they are without ReShade.</returns>
    public static Dictionary<string, Place> Find(IEnumerable<Item> items, PackageListing listing, string modName)
    {
        // The order of the listing must not matter.
        var files = items.OrderBy(i => i.Path, StringComparer.Ordinal).ToList();
        var found = new Dictionary<string, Place>(StringComparer.Ordinal);
        var dll = files.FirstOrDefault(i => i.Path == listing.ReShadeDll && i.Extension == ".dll");
        var presets = files.Where(i => i.Extension == ".ini" && listing.ReShadePresets?.Contains(i.Path) == true).ToList();
        var hasEffects = presets.Count > 0 || files.Any(IsEffect);
        if (dll is null && !hasEffects) return found;

        foreach (var file in files)
        {
            var isCore = file == dll || (dll is not null && file.LowerName == dll.LowerName && file.Entry.Size == dll.Entry.Size)
                || LogName().IsMatch(file.LowerName)
                || (file.LowerName.StartsWith("reshade", StringComparison.Ordinal) && (file.Extension == ".ini" || (dll is not null && file.Extension is ".dll" or ".json")));
            if (isCore) found[file.Path] = new Place(FileKind.ReShadeCore, null);
        }
        if (!hasEffects) return found;

        foreach (var (preset, name) in PresetNames(presets, modName)) found[preset.Path] = new Place(FileKind.ReShadePreset, ReShadePaths.Presets + "/" + name);
        PlaceShaders(files.Where(i => !found.ContainsKey(i.Path)).ToList(), found);
        return found;
    }

    private static bool IsEffect(Item item) => Effects.Contains(item.Extension);

    private static bool IsCode(Item item) => IsEffect(item) || Includes.Contains(item.Extension);

    // ---- shaders and textures ----

    // ReShade looks through all folders below Shaders and Textures, so one folder too many does no harm. One that is missing does:
    // shaders name each other and their textures with the folders between them.
    private static void PlaceShaders(List<Item> files, Dictionary<string, Place> found)
    {
        var moved = new List<(Item File, string Target, string Own)>();
        var taken = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void Put(Item file, string target)
        {
            found[file.Path] = new Place(FileKind.ReShadeShader, target);
            taken.Add(target);
        }

        var loose = new List<Item>();
        foreach (var file in files)
        {
            if (Folder(file) is not var (at, inTextures))
            {
                loose.Add(file);
                continue;
            }
            if (RunnableFiles.Is(file.Name))
            {
                // Add-ons and the like have a kind and a message of their own.
                if (file.Kind != FileKind.Injector) found[file.Path] = new Place(FileKind.Executable, null);
                continue;
            }
            var below = Below(file, at);
            var own = (inTextures ? ReShadePaths.Textures : ReShadePaths.Shaders) + "/" + below;
            var isCode = IsCode(file);
            if (isCode || Pictures.Contains(file.Extension))
            {
                // Textures are looked for below Textures only, effects below Shaders only.
                if (isCode != inTextures) Put(file, own);
                else moved.Add((file, (isCode ? ReShadePaths.Shaders : ReShadePaths.Textures) + "/" + below, own));
            }
            else if (Leftovers.Contains(file.Extension) || file.Extension.EndsWith('~') || (file.Extension == ".txt" && (inTextures || DocumentName().IsMatch(file.Name))))
                found[file.Path] = new Place(FileKind.Document, null);
            // A file nobody knows may be one that a shader reads.
            else if (file.Kind is FileKind.Unknown or FileKind.Document) Put(file, own);
        }
        foreach (var (file, target, own) in moved) found[file.Path] = new Place(FileKind.ReShadeShader, taken.Contains(target) ? own : target);

        PlaceLoose(loose, Put);
    }

    /// <summary>The folder the author meant for Shaders or Textures: number of segments that lead into it.</summary>
    private static (int At, bool InTextures)? Folder(Item file)
    {
        var count = file.Lower.Length - 1;
        for (var i = 0; i < count; i++)
        {
            if (!IsRoot(file.Lower[i])) continue;
            var at = i + 1;
            while (at < count && IsRoot(file.Lower[at])) at++;
            if (at < count && IsPart(file.Lower[at], out var inTextures)) return (at + 1, inTextures);
            // Straight in reshade-shaders: what the file is decides.
            return (at, Pictures.Contains(file.Extension));
        }
        for (var i = 0; i < count; i++) if (IsPart(file.Lower[i], out var inTextures)) return (i + 1, inTextures);
        return null;

        static bool IsRoot(string name) => name is "reshade-shaders" or "reshade_shaders" or "reshade shaders" or "reshadeshaders";
        static bool IsPart(string name, out bool textures)
        {
            textures = name is "textures" or "texture";
            return textures || name is "shaders" or "shader";
        }
    }

    /// <summary>Shaders without a folder that says so: at the top of the archive, or in one with the name of the mod.</summary>
    private static void PlaceLoose(List<Item> files, Action<Item, string> put)
    {
        var roots = LooseRoots(files);
        foreach (var file in files)
        {
            var root = roots.FirstOrDefault(r => IsBelow(file, r.Folder));
            var isPicture = Pictures.Contains(file.Extension);
            if (root is not null)
            {
                var below = root.Place + Below(file, root.Folder.Length);
                if (IsCode(file)) put(file, ReShadePaths.Shaders + "/" + below);
                else if (isPicture && (OnlyTextures.Contains(file.Extension) || !IsPreview(file, root.Folder.Length))) put(file, ReShadePaths.Textures + "/" + below);
                continue;
            }
            if (!isPicture) continue;
            // "Mod/fx/x.fx" with "Mod/logos/1.png": in a folder beside the shaders.
            var beside = roots.FirstOrDefault(r => r.Folder.Length > 0 && file.Lower.Length > r.Folder.Length && IsBelow(file, r.Folder[..^1]))?.Folder;
            if (beside is not null && !IsPreview(file, beside.Length - 1)) put(file, ReShadePaths.Textures + "/" + Below(file, beside.Length - 1));
            else if (OnlyTextures.Contains(file.Extension)) put(file, ReShadePaths.Textures + "/" + file.Name);
        }
    }

    /// <param name="Folder">In lower case.</param>
    /// <param name="Place">Where its content goes below Shaders; empty, or a folder with '/' behind it.</param>
    private sealed record LooseRoot(string[] Folder, string Place);

    /// <summary>
    /// The folders whose content belongs into Shaders. Usually one, that all shaders and what they include have in common, so
    /// that "../include/x.hlsl" still leads there. Folders beside each other that bring the same effect are versions of the
    /// mod: they go to one place, so that the player is asked.
    /// </summary>
    private static List<LooseRoot> LooseRoots(List<Item> files)
    {
        var effects = files.Where(IsEffect).ToList();
        if (effects.Count == 0) return [];
        var code = files.Where(IsCode).ToList();
        var all = CommonFolder(code);
        var depth = CommonFolder(effects).Length;
        var areVersions = effects.All(e => e.Lower.Length > depth + 1)
            && effects.GroupBy(e => string.Join('/', e.Lower, depth + 1, e.Lower.Length - depth - 1), StringComparer.Ordinal).Any(g => g.Select(e => e.Lower[depth]).Distinct().Count() > 1);
        if (!areVersions) return [new LooseRoot(all, "")];

        var versions = effects.GroupBy(e => e.Lower[depth]).OrderBy(g => g.Key, StringComparer.Ordinal).Select(g => (Folder: g.First().Lower[..(depth + 1)], File: g.First())).ToList();
        // What lies outside belongs to all versions. They have to stay as far away from it as they are.
        var place = code.All(c => versions.Any(v => IsBelow(c, v.Folder))) ? "" : string.Join('/', versions[0].File.Segments, all.Length, depth + 1 - all.Length) + "/";
        var roots = versions.Select(v => new LooseRoot(v.Folder, place)).ToList();
        if (place.Length > 0) roots.Add(new LooseRoot(all, ""));
        return roots;
    }

    private static string[] CommonFolder(List<Item> files)
    {
        var common = files[0].Lower[..^1];
        foreach (var file in files)
        {
            var i = 0;
            while (i < common.Length && i < file.Lower.Length - 1 && common[i] == file.Lower[i]) i++;
            common = common[..i];
        }
        return common;
    }

    private static bool IsPreview(Item file, int depth)
    {
        for (var i = depth; i < file.Segments.Length; i++) if (PreviewName().IsMatch(file.Segments[i])) return true;
        return false;
    }

    private static bool IsBelow(Item file, string[] folder) => file.Lower.Length > folder.Length && file.Lower.AsSpan(0, folder.Length).SequenceEqual(folder);

    private static string Below(Item file, int depth) => string.Join('/', file.Segments, depth, file.Segments.Length - depth);

    // ---- presets ----

    /// <summary>All presets go into one folder, and the player picks them there by their names.</summary>
    private static List<(Item File, string Name)> PresetNames(List<Item> presets, string modName)
    {
        var wanted = new List<(Item File, string Name)>();
        foreach (var same in presets.Select(p => (File: p, Stem: Stem(p, modName))).GroupBy(p => p.Stem, StringComparer.OrdinalIgnoreCase))
        {
            var folders = same.Select(p => p.File.Segments[..^1].Where(s => !GameFolderNames.Contains(s.ToLowerInvariant())).ToArray()).ToList();
            var shared = folders.Min(f => f.Length);
            for (var i = 0; i < shared; i++) if (folders.Any(f => !f[i].Equals(folders[0][i], StringComparison.OrdinalIgnoreCase))) shared = i;
            foreach (var ((file, stem), folder) in same.Zip(folders))
                wanted.Add((file, folders.Count == 1 || folder.Length == shared ? stem : $"{stem} ({string.Join(" - ", folder.Skip(shared))})"));
        }

        var result = new List<(Item, string)>();
        var taken = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        // One that keeps its name comes before one that gets another.
        foreach (var (file, name) in wanted.OrderBy(w => w.Name != w.File.Name[..^4]).ThenBy(w => w.File.Segments.Length).ThenBy(w => w.File.Path, StringComparer.Ordinal))
        {
            var free = name;
            for (var n = 2; !taken.Add(free); n++) free = $"{name} ({n})";
            result.Add((file, free + ".ini"));
        }
        return result;
    }

    private static string Stem(Item preset, string modName)
    {
        // ReShade expands %NAME% in the path of the current preset, and it drops spaces at both ends.
        var stem = preset.Name[..^4].Replace('%', '_').Trim();
        // Mirrorgun's own export has the final names.
        var isFinal = preset.Lower.Length > 1 && preset.Lower[^2] == ReShadePaths.PresetsName;
        if (stem.Length > 0 && (isFinal || !EmptyName().IsMatch(stem))) return NotReserved(stem);
        var name = FileName(modName);
        if (name.Length == 0) return stem.Length > 0 ? stem : "ReShadePreset";
        return EmptyName().Match(stem).Groups["number"].Value is { Length: > 0 } number ? $"{name} {number}" : name;
    }

    /// <summary>The name of a mod as a Windows file name without extension; empty when nothing is left of it.</summary>
    private static string FileName(string name)
    {
        const int longest = 80;
        var text = string.Concat(name.Select(c => c < 32 || c is '<' or '>' or ':' or '"' or '|' or '?' or '*' or '/' or '\\' or '%' ? ' ' : c));
        text = Spaces().Replace(text, " ").Trim(' ', '.');
        if (text.Length > longest) text = text[..(char.IsHighSurrogate(text[longest - 1]) ? longest - 1 : longest)].Trim(' ', '.');
        return text.Length == 0 ? text : NotReserved(text);
    }

    /// <summary>Reserved names (CON, NUL) stay reserved with an extension.</summary>
    private static string NotReserved(string stem) => SafePath.TryNormalize(stem + ".ini", out _, out _) ? stem : "_" + stem;

    [GeneratedRegex(@"\s+", RegexOptions.CultureInvariant)]
    private static partial Regex Spaces();
}
