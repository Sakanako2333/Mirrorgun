using System.Text;
using System.Text.Json;
using RonMods.Contracts;

namespace RonMods.Manager;

/// <summary>Which files in the game folder belong to Vortex or to other tools. Only reads.</summary>
internal sealed class ForeignFiles
{
    // Any tool can use these names to be loaded by the game, so a name alone does not say whose file it is.
    private static readonly string[] ProxyNames =
        ["dxgi.dll", "d3d9.dll", "d3d10.dll", "d3d11.dll", "d3d12.dll", "dinput8.dll", "dsound.dll", "opengl32.dll", "version.dll", "winhttp.dll", "winmm.dll",
         "xinput1_3.dll", "xinput1_4.dll", "xinput9_1_0.dll"];
    private const long MaxProxySize = 64 << 20;

    private readonly GameInstall _game;
    private readonly HashSet<string> _vortexFiles = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<string> _vortexFolders = [];

    public ForeignFiles(GameInstall game, EnvironmentReport environment)
    {
        _game = game;
        ReadVortex(environment);
    }

    private void ReadVortex(EnvironmentReport environment)
    {
        foreach (var manifest in environment.Findings.Where(f => f.Kind == EnvironmentFindingKind.VortexManaged).SelectMany(f => f.Paths))
        {
            // Null = a manifest outside the game folder, e.g. for save games.
            if (Path.GetDirectoryName(manifest) is not { } folder || Relative(folder) is not { } below) continue;
            var start = below.Length == 0 ? string.Empty : below + "/";
            try
            {
                using var document = JsonDocument.Parse(File.ReadAllBytes(manifest));
                foreach (var file in document.RootElement.GetProperty("files").EnumerateArray())
                {
                    var relative = file.GetProperty("relPath").GetString()!;
                    AddVortexFile(start + relative);
                    if (file.TryGetProperty("target", out var target) && target.ValueKind == JsonValueKind.String && target.GetString() is { Length: > 0 } sub)
                        AddVortexFile(start + sub + "/" + relative);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException or KeyNotFoundException or NullReferenceException)
            {
                _vortexFolders.Add(start);
            }
        }
    }

    private void AddVortexFile(string path)
    {
        if (SafePath.TryNormalize(path, out var normalized, out _)) _vortexFiles.Add(normalized);
    }

    private bool IsVortex(string path) =>
        _vortexFiles.Contains(path) || _vortexFolders.Any(f => path.StartsWith(f, StringComparison.OrdinalIgnoreCase)) || IsVortexMarker(path);

    private static bool IsVortexMarker(string path)
    {
        var name = path[(path.LastIndexOf('/') + 1)..];
        return (name.StartsWith("vortex.deployment", StringComparison.OrdinalIgnoreCase) && name.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
            || name.StartsWith("__folder_managed_by_vortex", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Of files or folders (ending with '/') relative to the game folder.</summary>
    public bool HasVortexFiles(IEnumerable<string> paths) => paths.Any(path =>
        IsVortex(path) || (path.EndsWith('/') && _vortexFiles.Concat(_vortexFolders).Any(f => f.StartsWith(path, StringComparison.OrdinalIgnoreCase))));

    private enum ProxyOwner { Unknown, Known, ReShade }

    /// <summary>By the size of an official UE4SS release, by the text every ReShade has, or by the product name in the file's version information.</summary>
    private static ProxyOwner OwnerOf(string fullPath)
    {
        try
        {
            var file = new FileInfo(fullPath);
            if ((file.Attributes & FileAttributes.ReparsePoint) != 0 || file.Length > MaxProxySize) return ProxyOwner.Unknown;
            if (Ue4ssPaths.KnownReleases.Any(r => r.ProxySize == file.Length)) return ProxyOwner.Known;
            var content = File.ReadAllBytes(file.FullName);
            if (content.AsSpan().IndexOf(Encoding.ASCII.GetBytes(ReShadePaths.ContentMark)) >= 0) return ProxyOwner.ReShade;
            var product = ProductName(content);
            return product == ReShadeProduct ? ProxyOwner.ReShade : Ue4ssProducts.Contains(product) ? ProxyOwner.Known : ProxyOwner.Unknown;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return ProxyOwner.Unknown;
        }
    }

    private const string ReShadeProduct = "ReShade";
    private static readonly string?[] Ue4ssProducts = ["UE4SS", "RE-UE4SS"];

    /// <summary>
    /// Dlls beside the game's exe that another tool put there to be loaded by the game, only to be named. Those in the places of
    /// ronbank and ReShade are not among them; the environment report has them.
    /// </summary>
    internal static IReadOnlyList<string> OtherTools(GameInstall game, EnvironmentReport environment, IReadOnlySet<InstallTarget> managed)
    {
        var found = new List<string>();
        var names = environment.Ue4ss.Problem == Ue4ssProblem.ProxyOfOtherTool ? ProxyNames.Append("dwmapi.dll") : ProxyNames;
        foreach (var name in names.Except([RonbankPaths.DllName, ReShadePaths.DllName], StringComparer.OrdinalIgnoreCase))
        {
            var target = InstallTarget.Create(TargetRoot.Game, GameFolders.Binaries + "/" + name);
            var path = game.Resolve(target);
            if (!managed.Contains(target) && File.Exists(path) && OwnerOf(path) != ProxyOwner.ReShade) found.Add(path);
        }
        return found;
    }

    /// <summary>Read by hand: FileVersionInfo returns nothing for native files on other systems, so it could not be tested.</summary>
    private static string? ProductName(ReadOnlySpan<byte> file)
    {
        var key = Encoding.Unicode.GetBytes("ProductName\0");
        var at = file.IndexOf(key);
        if (at < 0) return null;
        var value = file[(at + key.Length)..];
        // The value starts at the next multiple of four bytes.
        if (value.Length >= 2 && value[0] == 0 && value[1] == 0) value = value[2..];
        var length = 0;
        while (length < 256 && length + 1 < value.Length && (value[length] != 0 || value[length + 1] != 0)) length += 2;
        return Encoding.Unicode.GetString(value[..length]).Trim();
    }

    /// <summary>Below the game folder with '/' separators, empty for the game folder itself, null outside it.</summary>
    private string? Relative(string absolute)
    {
        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(_game.RootPath));
        var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(absolute));
        if (string.Equals(root, full, StringComparison.OrdinalIgnoreCase)) return string.Empty;
        return full.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) ? full[(root.Length + 1)..].Replace(Path.DirectorySeparatorChar, '/') : null;
    }
}
