using System.Text;
using System.Text.Json;
using RonMods.Contracts;

namespace RonMods.Manager;

/// <summary>
/// Lists what players or other tools put into the game folder, for the full reset. Only reads. Whenever it is not
/// certain that something may be moved, it is left out and a note says why.
/// </summary>
internal sealed class ForeignFiles
{
    private const string Paks = GameFolders.Paks + "/";
    private static readonly string[] PakCompanions = [".utoc", ".ucas", ".sig"];
    // Any tool can use these names to be loaded by the game, so a name alone does not say whose file it is.
    private static readonly string[] ProxyNames =
        ["dxgi.dll", "d3d9.dll", "d3d10.dll", "d3d11.dll", "d3d12.dll", "dinput8.dll", "dsound.dll", "opengl32.dll", "version.dll", "winhttp.dll", "winmm.dll",
         "xinput1_3.dll", "xinput1_4.dll", "xinput9_1_0.dll"];
    private static readonly string[] ReShadeParts = [ReShadePaths.SettingsName, "ReShade.log", "reshade-shaders", ReShadePaths.PresetsName];
    private const long MaxProxySize = 64 << 20;

    private static readonly EnumerationOptions Everything = new() { AttributesToSkip = 0, IgnoreInaccessible = false };

    private readonly GameInstall _game;
    private readonly HashSet<string> _keep;
    private readonly HashSet<string> _staying;
    /// <summary>Files, and folders ending with '/'.</summary>
    private readonly HashSet<string> _ours = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _vortexFiles = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<string> _vortexFolders = [];
    private readonly List<string> _modIoFolders = [];
    private readonly HashSet<string> _seen = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<string> _unreadable = [];
    private int _vortexSkipped;

    public List<string> Files { get; } = [];
    public List<string> LeftAlone { get; } = [];

    /// <param name="returning">Files below the game folder that come back when our mods are taken out.</param>
    /// <param name="staying">Files in our script folders that were there before us, <see cref="IDeploymentEngine.StayingFiles"/>.</param>
    public ForeignFiles(GameInstall game, EnvironmentReport environment, IReadOnlySet<InstallTarget> managed, IEnumerable<InstallTarget> returning, IReadOnlySet<InstallTarget> staying)
    {
        _game = game;
        _staying = staying.Where(t => t.Root == TargetRoot.Game).Select(t => t.RelativePath).ToHashSet(StringComparer.OrdinalIgnoreCase);
        _keep = managed.Where(t => t.Root == TargetRoot.Game).Select(t => t.RelativePath).ToHashSet(StringComparer.OrdinalIgnoreCase);
        ReadScriptFolders(managed);
        ReadVortex(environment);
        foreach (var path in environment.Findings.Where(f => f.Kind == EnvironmentFindingKind.ModIoFolder).SelectMany(f => f.Paths))
            if (Relative(path) is { Length: > 0 } folder) _modIoFolders.Add(folder + "/");

        AddPaks(environment.ForeignPaks);
        AddVoice(returning);
        AddLoaders(environment.Ue4ss.Problem == Ue4ssProblem.ProxyOfOtherTool, environment.Ronbank == RonbankFound.ByHand);

        if (environment.Findings.Any(f => f.Kind == EnvironmentFindingKind.ModIoFolder))
            LeftAlone.Add(Tr("游戏内置的 mod 功能（mod.io）下载的 mod 不会移动。请在游戏的 mod 菜单里取消订阅，否则它们会继续生效。"));
        if (_vortexFolders.Count > 0)
            LeftAlone.Add(Tr("有 Vortex 的部署记录读不出来，没法分清哪些文件归它管，所以那些文件夹里的 mod 都没有列出来。请在 Vortex 里把已部署的 mod 清除（Purge）。"));
        else if (environment.Findings.Any(f => f.Kind == EnvironmentFindingKind.VortexManaged))
            LeftAlone.Add(Trf($"由 Vortex 安装的文件{(_vortexSkipped > 0 ? Trf($"（{_vortexSkipped} 个）") : string.Empty)}不会移动。请在 Vortex 里把已部署的 mod 清除（Purge），否则它们会继续生效。"));
        if (_unreadable.Count > 0)
            LeftAlone.Add(Trf($"这些文件夹打不开，里面的内容没有检查到：{string.Join(Tr("、"), _unreadable)}。"));
    }

    // ---- what other managers own ----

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

    /// <summary>
    /// What a mod of ours or our UE4SS created while the game ran. It leaves the game together with them and is kept, so
    /// it is not somebody else's.
    /// </summary>
    private void ReadScriptFolders(IReadOnlySet<InstallTarget> managed)
    {
        foreach (var target in managed)
        {
            if (Ue4ssPaths.PathInModFolder(target) is { } inside && Ue4ssPaths.ModFolder(target) is { } name && !Ue4ssPaths.BundledFolders.Contains(name))
                _ours.Add(target.RelativePath[..^inside.Length]);
        }
        foreach (var layout in Enum.GetValues<Ue4ssLayout>())
            if (managed.Contains(Ue4ssChoice.Dll(layout))) _ours.UnionWith(Ue4ssPaths.RuntimeFiles(layout));
        if (managed.Contains(InstallTarget.Create(TargetRoot.Game, ReShadePaths.Dll))) _ours.Add(ReShadePaths.Log);
    }

    private bool IsOurs(string path) => !_staying.Contains(path) && (_keep.Contains(path) || _ours.Any(o => o.EndsWith('/') ? path.StartsWith(o, StringComparison.OrdinalIgnoreCase) : path.Equals(o, StringComparison.OrdinalIgnoreCase)));

    private bool MayMove(string path)
    {
        if (IsOurs(path) || _modIoFolders.Any(f => path.StartsWith(f, StringComparison.OrdinalIgnoreCase))) return false;
        if (!IsVortex(path)) return true;
        if (!IsVortexMarker(path)) _vortexSkipped++;
        return false;
    }

    // ---- what there is ----

    private void AddPaks(IReadOnlyList<string> foreign)
    {
        foreach (var raw in foreign)
        {
            if (!SafePath.TryNormalize(raw, out var pak, out _) || !pak.StartsWith(Paks, StringComparison.OrdinalIgnoreCase)) continue;
            var top = pak[Paks.Length..].Split('/')[0];
            if (top.Equals("mod.io", StringComparison.OrdinalIgnoreCase) || top.Equals("modio", StringComparison.OrdinalIgnoreCase)) continue;
            AddFile(pak);
            var stem = pak[..^Path.GetExtension(pak).Length];
            foreach (var extension in PakCompanions)
                if (File.Exists(Full(stem + extension))) AddFile(stem + extension);
        }
    }

    private void AddVoice(IEnumerable<InstallTarget> returning)
    {
        var (folders, files) = List(GameFolders.VoiceMod);
        foreach (var folder in folders) AddFolder(folder);
        foreach (var file in files) AddFile(file);
        // Covered by one of our files now, so it is ours in the list above, but back in place after the mods are out.
        foreach (var target in returning)
            if (target.Root == TargetRoot.Game && target.RelativePath.StartsWith(GameFolders.VoiceMod + "/", StringComparison.OrdinalIgnoreCase)
                && !IsVortex(target.RelativePath) && _seen.Add(target.RelativePath)) Files.Add(target.RelativePath);
    }

    /// <param name="otherProxy">The dwmapi.dll is not that of UE4SS.</param>
    /// <param name="ronbankByHand">The dsound.dll is ronbank and not ours.</param>
    private void AddLoaders(bool otherProxy, bool ronbankByHand)
    {
        var (folders, files) = List(GameFolders.Binaries);
        static string Name(string path) => path[(path.LastIndexOf('/') + 1)..];
        static bool Is(string path, params string[] names) => names.Contains(Name(path), StringComparer.OrdinalIgnoreCase);
        static bool IsUe4ss(string path) => Name(path).StartsWith("UE4SS", StringComparison.OrdinalIgnoreCase);
        static bool IsAt(string path, string place) => path.Equals(place, StringComparison.OrdinalIgnoreCase);
        bool IsProxyOfUe4ss(string path) => Is(path, "dwmapi.dll") && !otherProxy;

        var unsure = new List<string>();
        var reShadeFound = false;
        foreach (var file in files.Where(f => Is(f, ProxyNames) || (Is(f, "dwmapi.dll") && otherProxy)))
        {
            // Files of ours or of Vortex are sorted out by AddFile.
            var owner = IsOurs(file) || IsVortex(file) || (ronbankByHand && IsAt(file, RonbankPaths.Dll)) ? ProxyOwner.Known : OwnerOf(Full(file));
            reShadeFound |= owner == ProxyOwner.ReShade;
            if (owner == ProxyOwner.Unknown) unsure.Add(Name(file));
            else AddFile(file);
        }

        // Settings that were there before ours stay when our ronbank leaves, so they are listed as well.
        var ronbankMoves = ronbankByHand && !IsVortex(RonbankPaths.Dll);
        foreach (var file in files.Where(f => IsAt(f, RonbankPaths.Settings) || IsAt(f, RonbankPaths.Log)))
            if (ronbankMoves || _staying.Contains(file)) AddFile(file);

        var loader = files.Concat(folders).Any(p => IsUe4ss(p) || IsProxyOfUe4ss(p));
        // One of the unknown files may be a renamed ReShade: then its settings must not be taken away from it.
        bool MovesReShade(string path) => Is(path, ReShadeParts) && (reShadeFound || unsure.Count == 0);
        foreach (var file in files)
            if (IsUe4ss(file) || IsProxyOfUe4ss(file) || MovesReShade(file)) AddFile(file);
        foreach (var folder in folders)
            if (IsUe4ss(folder) || MovesReShade(folder) || (loader && Is(folder, "Mods"))) AddFolder(folder);
        if (unsure.Count > 0)
            LeftAlone.Add(Trf($"Win64 文件夹里的 {string.Join(Tr("、"), unsure)} 不确定是什么程序放的，没有动，和它们配套的文件也留在原处。如果是你装过的工具，请按那个工具的说明卸载。"));
    }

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
            return ProductName(content) switch
            {
                "ReShade" => ProxyOwner.ReShade,
                "UE4SS" or "RE-UE4SS" => ProxyOwner.Known,
                _ => ProxyOwner.Unknown,
            };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return ProxyOwner.Unknown;
        }
    }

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

    private void AddFile(string path)
    {
        if (SafePath.TryNormalize(path, out var normalized, out _) && MayMove(normalized) && _seen.Add(normalized)) Files.Add(normalized);
    }

    /// <summary>As one entry when everything in it may be moved, file by file otherwise.</summary>
    private void AddFolder(string folder)
    {
        var all = new List<string>();
        var complete = Collect(folder, all, 0);
        var movable = all.Where(MayMove).ToList();
        if (complete && movable.Count == all.Count && SafePath.TryNormalize(folder, out var normalized, out _))
        {
            if (all.Count > 0 && _seen.Add(normalized + "/")) Files.Add(normalized + "/");
            return;
        }
        foreach (var file in movable)
            if (SafePath.TryNormalize(file, out var path, out _) && _seen.Add(path)) Files.Add(path);
    }

    /// <summary>False when something in the folder could not be looked at.</summary>
    private bool Collect(string folder, List<string> into, int depth)
    {
        // A link leads out of the game folder; what is behind it is not ours to move.
        if (depth > 16 || (new DirectoryInfo(Full(folder)).Attributes & FileAttributes.ReparsePoint) != 0)
        {
            _unreadable.Add(folder);
            return false;
        }
        var before = _unreadable.Count;
        var (folders, files) = List(folder);
        into.AddRange(files);
        foreach (var sub in folders) Collect(sub, into, depth + 1);
        return _unreadable.Count == before;
    }

    private (List<string> Folders, List<string> Files) List(string folder)
    {
        var folders = new List<string>();
        var files = new List<string>();
        try
        {
            var directory = new DirectoryInfo(Full(folder));
            if (directory.Exists)
                foreach (var entry in directory.EnumerateFileSystemInfos("*", Everything).OrderBy(e => e.Name, StringComparer.OrdinalIgnoreCase))
                    ((entry.Attributes & FileAttributes.Directory) != 0 ? folders : files).Add(folder + "/" + entry.Name);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _unreadable.Add(folder);
        }
        return (folders, files);
    }

    private string Full(string relative) => Path.Combine(_game.RootPath, relative.Replace('/', Path.DirectorySeparatorChar));

    /// <summary>Below the game folder with '/' separators, empty for the game folder itself, null outside it.</summary>
    private string? Relative(string absolute)
    {
        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(_game.RootPath));
        var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(absolute));
        if (string.Equals(root, full, StringComparison.OrdinalIgnoreCase)) return string.Empty;
        return full.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) ? full[(root.Length + 1)..].Replace(Path.DirectorySeparatorChar, '/') : null;
    }
}
