namespace RonMods.Game.Tests;

/// <summary>Builds the files a Steam client leaves on disk, with the same layout and text format.</summary>
internal static class SteamTree
{
    public const string ManifestName = "appmanifest_1144200.acf";

    /// <summary>Creates the folders of an installed game: stock paks, the executable folder, nothing else.</summary>
    public static string CreateGame(string root)
    {
        var paks = Path.Combine(root, "ReadyOrNot", "Content", "Paks");
        TempFolder.Touch(paks, "pakchunk0-Windows.pak");
        TempFolder.Touch(paks, "pakchunk1-Windows.pak");
        TempFolder.Touch(root, "ReadyOrNot", "Binaries", "Win64", "ReadyOrNotSteam-Win64-Shipping.exe");
        TempFolder.Touch(root, "ReadyOrNot.exe");
        Directory.CreateDirectory(Path.Combine(root, "Engine", "Binaries"));
        return root;
    }

    /// <summary>Adds the game to a library: its manifest and, unless left out, its folder. Returns the game folder.</summary>
    public static string AddGame(
        string library,
        string installDir = "Ready Or Not",
        string? buildId = "13311200",
        string? lastUpdated = "1795000000",
        bool withFolder = true)
    {
        var steamApps = Path.Combine(library, "steamapps");
        Directory.CreateDirectory(Path.Combine(steamApps, "common"));
        File.WriteAllText(Path.Combine(steamApps, ManifestName), Manifest(installDir, buildId, lastUpdated));
        var root = Path.Combine(steamApps, "common", installDir);
        return withFolder ? CreateGame(root) : root;
    }

    public static string Manifest(string installDir, string? buildId, string? lastUpdated)
    {
        var lines = new List<string>
        {
            "\"AppState\"",
            "{",
            "\t\"appid\"\t\t\"1144200\"",
            "\t\"universe\"\t\t\"1\"",
            "\t\"name\"\t\t\"Ready or Not\"",
            "\t\"StateFlags\"\t\t\"4\"",
            $"\t\"installdir\"\t\t\"{Escape(installDir)}\"",
        };
        if (lastUpdated is not null) lines.Add($"\t\"LastUpdated\"\t\t\"{lastUpdated}\"");
        lines.Add("\t\"SizeOnDisk\"\t\t\"98765432100\"");
        if (buildId is not null) lines.Add($"\t\"buildid\"\t\t\"{buildId}\"");
        lines.AddRange(
        [
            "\t\"LastOwner\"\t\t\"0\"",
            "\t\"InstalledDepots\"",
            "\t{",
            "\t\t\"1144201\"",
            "\t\t{",
            "\t\t\t\"manifest\"\t\t\"1234567890123456789\"",
            "\t\t\t\"size\"\t\t\"98765432100\"",
            "\t\t}",
            "\t}",
            "\t\"UserConfig\"",
            "\t{",
            "\t\t\"language\"\t\t\"schinese\"",
            "\t}",
            "}",
            string.Empty,
        ]);
        return string.Join('\n', lines);
    }

    /// <summary>The format Steam has written since 2021: one block per library, in config\libraryfolders.vdf.</summary>
    public static void WriteLibraryList(string steamRoot, params string[] libraries)
    {
        var lines = new List<string> { "\"libraryfolders\"", "{" };
        for (var i = 0; i < libraries.Length; i++)
        {
            lines.AddRange(
            [
                $"\t\"{i}\"",
                "\t{",
                $"\t\t\"path\"\t\t\"{Escape(libraries[i])}\"",
                "\t\t\"label\"\t\t\"\"",
                "\t\t\"contentid\"\t\t\"1234567890123456789\"",
                "\t\t\"totalsize\"\t\t\"0\"",
                "\t\t\"apps\"",
                "\t\t{",
                "\t\t\t\"228980\"\t\t\"601234567\"",
                "\t\t\t\"1144200\"\t\t\"98765432100\"",
                "\t\t}",
                "\t}",
            ]);
        }

        lines.Add("}");
        Write(Path.Combine(steamRoot, "config", "libraryfolders.vdf"), lines);
    }

    /// <summary>The format before 2021: numbered entries beside two counters, in steamapps\libraryfolders.vdf.</summary>
    public static void WriteOldLibraryList(string steamRoot, params string[] libraries)
    {
        var lines = new List<string>
        {
            "\"LibraryFolders\"",
            "{",
            "\t\"TimeNextStatsReport\"\t\t\"1612345678\"",
            "\t\"ContentStatsID\"\t\t\"-1234567890123456789\"",
        };
        for (var i = 0; i < libraries.Length; i++) lines.Add($"\t\"{i + 1}\"\t\t\"{Escape(libraries[i])}\"");
        lines.Add("}");
        Write(Path.Combine(steamRoot, "steamapps", "libraryfolders.vdf"), lines);
    }

    /// <summary>Steam doubles every backslash and puts a backslash before a quote.</summary>
    public static string Escape(string text) => text.Replace("\\", "\\\\").Replace("\"", "\\\"");

    private static void Write(string path, List<string> lines)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, string.Join('\n', lines) + "\n");
    }
}
