using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace RonMods.Contracts;

/// <summary>
/// The deployment records of Vortex in and around the game folder. They count, not whether Vortex is running: its mods stay in the
/// game when it is closed. While they are there nothing in the game is changed, because both managers would replace the same files
/// and spoil each other's backups.
/// </summary>
public static class VortexRecords
{
    public static IReadOnlyList<string> In(EnvironmentReport environment) =>
        [.. environment.Findings.Where(f => f.Kind == EnvironmentFindingKind.VortexManaged).SelectMany(f => f.Paths)];

    /// <summary>Mods of Vortex are in the game, and the player has not said that these records are left over.</summary>
    public static bool Lock(IReadOnlyList<string> records, AppSettings settings) =>
        records.Count > 0 && settings.IgnoredVortexRecords != NameOf(records);

    /// <summary>For <see cref="AppSettings.IgnoredVortexRecords"/>. Another name after every deployment, because Vortex writes its records anew.</summary>
    public static string NameOf(IEnumerable<string> records)
    {
        var text = string.Join('\n', records.Order(StringComparer.OrdinalIgnoreCase).Select(path => string.Create(CultureInfo.InvariantCulture, $"{path.ToUpperInvariant()}|{WrittenAt(path)}")));
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)))[..16];
    }

    private static long WrittenAt(string path)
    {
        try { return File.GetLastWriteTimeUtc(path).Ticks; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return 0; }
    }
}
