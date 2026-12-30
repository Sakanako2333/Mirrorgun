using System.Text.RegularExpressions;

namespace RonMods.SandboxTool;

/// <summary>What the player did, from Mirrorgun's own log. Paths are below the game folder, with '/'.</summary>
internal sealed partial class Story
{
    /// <summary>Paks and script folders that were ticked in the window for taking over.</summary>
    public HashSet<string> Ticked { get; } = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>Those of them that Mirrorgun said it could not read or store.</summary>
    public HashSet<string> Failed { get; } = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>Files in the list the player agreed to delete.</summary>
    public HashSet<string> Agreed { get; } = new(StringComparer.OrdinalIgnoreCase);
    public bool IsRestored { get; private set; }
    /// <summary>Mods went into the game after the last restore.</summary>
    public bool IsAppliedSince { get; private set; }

    [GeneratedRegex(@"^\d\d:\d\d:\d\d\.\d+ (\[\d+\] (?:操作|窗口) \d+) (\w+)(.*)$")]
    private static partial Regex Entry();
    [GeneratedRegex(@"\[([^\[\]]*)\]")]
    private static partial Regex Places();

    public static Story Of(Box box)
    {
        var story = new Story();
        var logs = new DirectoryInfo(box.At("LocalAppData/Mirrorgun/logs"));
        if (!logs.Exists) return story;
        var begun = new Dictionary<string, string[]>();
        string[] last = [];
        foreach (var file in logs.EnumerateFiles("20*.txt").OrderBy(f => f.LastWriteTimeUtc))
        {
            using var reader = new StreamReader(new FileStream(file.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete));
            while (reader.ReadLine() is { } line)
            {
                if (Entry().Match(line) is not { Success: true } entry) continue;
                var (id, name, rest) = (entry.Groups[1].Value, entry.Groups[2].Value, entry.Groups[3].Value);
                var (starts, done, failed) = (rest.StartsWith('('), rest.StartsWith(" 完成", StringComparison.Ordinal), rest.StartsWith(" 出错", StringComparison.Ordinal));
                switch (name)
                {
                    case "ShowTakeOverAsync" when done: story.Ticked.UnionWith(In(rest)); break;
                    case "BeginTakeOverAsync" when starts: begun[id] = last = In(rest); break;
                    case "BeginTakeOverAsync" when failed: story.Failed.UnionWith(begun.GetValueOrDefault(id, [])); break;
                    case "CommitImportAsync" when failed: story.Failed.UnionWith(last); break;
                    case "FullResetAsync" when starts && rest.StartsWith("(shown: ", StringComparison.Ordinal): story.Agreed.UnionWith(rest["(shown: ".Length..].TrimEnd(')').Split('、')); break;
                    case "FullResetAsync" when done: (story.IsRestored, story.IsAppliedSince) = (true, false); break;
                    case "ApplyAsync" or "ApplyAndLaunchAsync" when starts: story.IsAppliedSince = true; break;
                }
            }
        }
        return story;
    }

    private static string[] In(string text) => [.. Places().Matches(text).SelectMany(m => m.Groups[1].Value.Split(" + "))];

    public static bool Has(HashSet<string> places, string file)
    {
        for (var at = file; at.Length > 0; at = at.LastIndexOf('/') is > 0 and var cut ? at[..cut] : string.Empty)
            if (places.Contains(at)) return true;
        return false;
    }
}
