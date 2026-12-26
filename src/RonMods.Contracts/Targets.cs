namespace RonMods.Contracts;

/// <summary>The two places on disk mod files may be written to.</summary>
public enum TargetRoot
{
    /// <summary>The Steam folder "Ready Or Not" (the one that contains the ReadyOrNot sub folder).</summary>
    Game,

    /// <summary>%LocalAppData%\ReadyOrNot (contains Saved\SaveGames and Saved\Config\Windows).</summary>
    LocalAppData,
}

/// <summary>
/// Where one file goes. <see cref="RelativePath"/> always uses '/', is never rooted, and never contains
/// "." or ".." segments. Build it with <see cref="Create"/>, which enforces that.
/// Two targets are the same file when they are equal ignoring case (Windows file system rules).
/// </summary>
public sealed record InstallTarget
{
    private InstallTarget(TargetRoot root, string relativePath) => (Root, RelativePath) = (root, relativePath);

    public TargetRoot Root { get; }
    public string RelativePath { get; }

    /// <summary>Case-insensitive identity, usable as a dictionary key.</summary>
    public string Key => $"{Root}:{RelativePath.ToUpperInvariant()}";

    public bool Equals(InstallTarget? other) => other is not null && Key == other.Key;
    public override int GetHashCode() => Key.GetHashCode(StringComparison.Ordinal);
    public override string ToString() => $"{Root}:{RelativePath}";

    /// <exception cref="ArgumentException">The path is empty, rooted, escapes its root, or is not a legal Windows path.</exception>
    public static InstallTarget Create(TargetRoot root, string relativePath) => new(root, SafePath.Normalize(relativePath));
}

/// <summary>Validation shared by everything that turns text from an archive into a path.</summary>
public static class SafePath
{
    private static readonly HashSet<string> ReservedNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9",
    };

    /// <summary>Returns the path with '/' separators, or throws when it is not a safe relative Windows path.</summary>
    public static string Normalize(string path) =>
        TryNormalize(path, out var normalized, out var reason) ? normalized : throw new ArgumentException(reason, nameof(path)).ForPlayer();

    public static bool TryNormalize(string? path, out string normalized, out string reason)
    {
        normalized = string.Empty;
        if (string.IsNullOrWhiteSpace(path)) { reason = Tr("路径为空"); return false; }
        var unified = path.Replace('\\', '/');
        if (unified.StartsWith('/')) { reason = Trf($"路径不是相对路径：{path}"); return false; }
        var parts = new List<string>();
        foreach (var segment in unified.Split('/'))
        {
            if (segment.Length == 0 || segment == ".") continue;
            if (segment == "..") { reason = Trf($"路径试图跳出目标目录：{path}"); return false; }
            if (segment.Any(c => c < 32 || c is '<' or '>' or ':' or '"' or '|' or '?' or '*')) { reason = Trf($"路径含有 Windows 不允许的字符：{path}"); return false; }
            if (segment.EndsWith('.') || segment.EndsWith(' ')) { reason = Trf($"路径的某一段以点或空格结尾：{path}"); return false; }
            var stem = segment.Split('.')[0].TrimEnd(' ');
            if (ReservedNames.Contains(stem)) { reason = Trf($"路径使用了 Windows 保留名：{path}"); return false; }
            parts.Add(segment);
        }
        if (parts.Count == 0) { reason = Tr("路径为空"); return false; }
        normalized = string.Join('/', parts);
        reason = string.Empty;
        return true;
    }
}

/// <summary>Well-known folders, relative to their <see cref="TargetRoot"/>.</summary>
public static class GameFolders
{
    public const string Paks = "ReadyOrNot/Content/Paks";
    /// <summary>Managed paks go to Paks/~mods/&lt;order&gt;-&lt;mod folder&gt;/file.pak.</summary>
    public const string ManagedPaks = "ReadyOrNot/Content/Paks/~mods";
    public const string LogicMods = "ReadyOrNot/Content/Paks/LogicMods";
    public const string Fmod = "ReadyOrNot/Content/FMOD/Desktop";
    public const string Movies = "ReadyOrNot/Content/Movies";
    public const string VoiceMod = "ReadyOrNot/Content/VO_MOD";
    public const string Binaries = "ReadyOrNot/Binaries/Win64";
    /// <summary>Relative to <see cref="TargetRoot.LocalAppData"/>.</summary>
    public const string SaveGames = "Saved/SaveGames";
    /// <summary>Relative to <see cref="TargetRoot.LocalAppData"/>.</summary>
    public const string Config = "Saved/Config/Windows";
    public const uint SteamAppId = 1144200;
}
