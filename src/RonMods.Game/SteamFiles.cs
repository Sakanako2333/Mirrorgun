using System.Globalization;
using RonMods.Contracts;

namespace RonMods.Game;

/// <summary>What Steam's app manifest says about the game. Every field may be unknown.</summary>
internal sealed record AppManifest(string? InstallDir, string? BuildId, DateTimeOffset? LastUpdated)
{
    /// <summary>The parts the game is installed in, with the version of each.</summary>
    public IReadOnlyList<(string Depot, string Manifest)> Depots { get; init; } = [];
    /// <summary>Fully installed, at most with an update that has not begun, and the file was read to its end.</summary>
    public bool IsSettled { get; init; }
}

/// <summary>Reads the two kinds of files Steam keeps about installed games.</summary>
internal static class SteamFiles
{
    public const string DefaultInstallDir = "Ready Or Not";
    public static readonly string ManifestName = $"appmanifest_{GameFolders.SteamAppId}.acf";

    /// <summary>
    /// The Steam folder itself, then every library it lists. A library on a drive that is not connected is listed
    /// as well; looking for the game in it simply finds nothing.
    /// </summary>
    public static IReadOnlyList<string> Libraries(string steamRoot, HostSystem host)
    {
        var libraries = new List<string> { steamRoot };

        // Current clients keep the list in config, older ones only in steamapps. Both can exist and differ.
        foreach (var folder in new[] { "config", "steamapps" })
        {
            var document = Vdf.Load(Path.Combine(steamRoot, folder, "libraryfolders.vdf"), host.AnsiCodePage);
            if (document is null) continue;
            var list = document.Child("libraryfolders") ?? FirstBlock(document) ?? document;
            foreach (var (key, entry) in list.Children)
            {
                if (key.Length == 0 || !key.All(char.IsAsciiDigit)) continue;

                // Since 2021: "1" { "path" "D:\\Lib" ... }. Before: "1" "D:\\Lib".
                if (PathText.Normalize(entry.IsBlock ? entry.TextOf("path") : entry.Value) is { } library) libraries.Add(library);
            }
        }

        return libraries.Distinct(host.IsWindows ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal).ToArray();
    }

    /// <summary>
    /// Null when the folder has no manifest for the game. A manifest that exists but cannot be understood still means
    /// that Steam keeps the game there, so it is returned with unknown fields.
    /// </summary>
    public static AppManifest? ReadManifest(string steamApps, HostSystem host)
    {
        var path = Path.Combine(steamApps, ManifestName);
        if (!File.Exists(path)) return null;
        var document = Vdf.Load(path, host.AnsiCodePage);
        var state = document?.Child("AppState") ?? (document is null ? null : FirstBlock(document));
        return state is null
            ? new AppManifest(null, null, null)
            : new AppManifest(NonEmpty(state.TextOf("installdir")), BuildId(state.TextOf("buildid")), UnixTime(state.TextOf("LastUpdated")))
            {
                IsSettled = !document!.IsCut && NonEmpty(state.TextOf("StateFlags")) is ("4" or "6"),
                Depots = [.. (state.Child("InstalledDepots")?.Children ?? []).Select(d => (d.Key, d.Value.TextOf("manifest") ?? string.Empty))],
            };
    }

    private static VdfNode? FirstBlock(VdfNode node) => node.Children.Select(child => child.Value).FirstOrDefault(child => child.IsBlock);

    private static string? NonEmpty(string? text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();

    // Steam writes 0 while it does not know the build yet; that must not look like a game update later.
    private static string? BuildId(string? text) => NonEmpty(text) is { } id && id.Trim('0').Length > 0 ? id : null;

    private static DateTimeOffset? UnixTime(string? text) =>
        long.TryParse(text?.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var seconds)
        && seconds > 0 && seconds <= DateTimeOffset.MaxValue.ToUnixTimeSeconds()
            ? DateTimeOffset.FromUnixTimeSeconds(seconds)
            : null;
}
