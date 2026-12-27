using System.Text.Json;

namespace RonMods.Contracts;

/// <summary>
/// The shader packages that ReShade's own installer offers. Most presets on Nexus come without shaders and expect that the player
/// ticked the right ones there. The list (reshade-packages.json) names every file of every package at one commit of its repository; all
/// 511 effects were compiled with ReShade 6.9.1. The files themselves are fetched from the authors, never passed on by this program.
/// </summary>
/// <param name="Id">Never changes; names the folder in the library.</param>
/// <param name="Repository">"owner/name" on GitHub.</param>
/// <param name="Download">Bytes of the archive, roughly.</param>
public sealed record ReShadePackage(string Id, string Name, string Repository, string Commit, long Download, IReadOnlyList<ReShadePackageFile> Files)
{
    /// <summary>Effects that include files of other packages, with the ids of those.</summary>
    public IReadOnlyDictionary<string, string[]> Needs { get; init; } = new Dictionary<string, string[]>();

    public string Url => $"https://github.com/{Repository}/archive/{Commit}.zip";

    /// <summary>File names of the effects in it.</summary>
    public IEnumerable<string> Effects => Files.Where(f => f.Path.EndsWith(".fx", StringComparison.OrdinalIgnoreCase)).Select(f => f.Path[(f.Path.LastIndexOf('/') + 1)..]);
}

/// <param name="Source">Path in the repository.</param>
/// <param name="Path">Below <see cref="ReShadePaths.ShaderRoot"/>, where the installer puts it too.</param>
/// <param name="Sha256">Lower case.</param>
public sealed record ReShadePackageFile(string Source, string Path, long Size, string Sha256);

public static class ReShadePackages
{
    /// <summary>In our copy of ReShade in the library: FolderName/&lt;id&gt;/&lt;path of the file&gt;.</summary>
    public const string FolderName = "packages";

    private static readonly Lazy<IReadOnlyList<ReShadePackage>> Known = new(() =>
    {
        using var stream = typeof(ReShadePackages).Assembly.GetManifestResourceStream("reshade-packages")!;
        return JsonSerializer.Deserialize<ReShadePackage[]>(stream, new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
    });

    private static readonly Lazy<Dictionary<string, ReShadePackage>> Owners = new(() =>
    {
        var owners = new Dictionary<string, ReShadePackage>(StringComparer.OrdinalIgnoreCase);
        foreach (var package in All)
            foreach (var effect in package.Effects) owners.TryAdd(effect, package);
        // A mod can bring an effect without what it includes. Names like "Common.fxh" that several packages have say nothing,
        // and some have a copy of a standard shader.
        foreach (var part in All.SelectMany(p => p.Files.Where(f => f.Path.EndsWith(".fxh", StringComparison.OrdinalIgnoreCase)).Select(f => (Name: f.Path[(f.Path.LastIndexOf('/') + 1)..], Package: p)))
            .GroupBy(x => x.Name, StringComparer.OrdinalIgnoreCase).Where(g => !IsStandard(g.Key) && g.Select(x => x.Package).Distinct().Count() == 1)) owners.TryAdd(part.Key, part.First().Package);
        return owners;
    });

    /// <summary>"Censor.fx" and "cEnsor.fx" are two effects by two authors.</summary>
    private static readonly Lazy<Dictionary<string, ReShadePackage>> Exact = new(() => All.SelectMany(p => p.Effects.Select(e => (Effect: e, Package: p))).DistinctBy(x => x.Effect, StringComparer.Ordinal).ToDictionary(x => x.Effect, x => x.Package, StringComparer.Ordinal));

    public static IReadOnlyList<ReShadePackage> All => Known.Value;

    /// <summary>The package an effect ("SMAA.fx"), or a file that effects include, comes from; null when the list does not have it.</summary>
    public static ReShadePackage? Of(string effect) => Exact.Value.GetValueOrDefault(effect) ?? Owners.Value.GetValueOrDefault(effect);

    /// <summary>The name of one of <see cref="ReShadePaths.StandardFiles"/>. Whoever lacks it needs no package for that.</summary>
    public static bool IsStandard(string name) => ReShadePaths.StandardFiles.Any(f => f.Path.EndsWith("/" + name, StringComparison.OrdinalIgnoreCase));

    public static ReShadePackage? ById(string id) => All.FirstOrDefault(p => p.Id == id);

    /// <summary>All packages these effects take, also through other packages, each once.</summary>
    public static IReadOnlyList<ReShadePackage> For(IEnumerable<string> effects)
    {
        var result = new List<ReShadePackage>();
        foreach (var effect in effects)
        {
            if (Of(effect) is not { } package) continue;
            foreach (var one in NeedsOf(package, effect).Select(ById).OfType<ReShadePackage>().Prepend(package))
                if (!result.Contains(one)) result.Add(one);
        }
        return result;
    }

    /// <summary>Packages that this effect also takes files from. Not every such file can be seen in the shader: some are asked for only under conditions.</summary>
    public static IReadOnlyList<string> NeedsOf(ReShadePackage package, string effect) =>
        package.Needs.FirstOrDefault(n => n.Key.Equals(effect, StringComparison.OrdinalIgnoreCase)).Value ?? [];

    /// <summary>The id when this is a file of a package in our copy of ReShade.</summary>
    public static string? IdOf(ModFile file) => file.LibraryPath.Split('/') is [FolderName, var id, _, ..] ? id : null;

    /// <summary>The ids of the packages in our copy of ReShade.</summary>
    public static IReadOnlySet<string> In(ModPackage? reShade) => reShade is null ? new HashSet<string>() : reShade.Files.Select(IdOf).OfType<string>().ToHashSet();
}
