using System.Globalization;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using RonMods.Contracts;

namespace RonMods.Game;

/// <summary>
/// Reads what UE4SS, ronbank and the game's crash reporter wrote. The files belong to programs that may be running, so
/// everything is opened shared; what is missing, locked or damaged counts as not there.
/// </summary>
public sealed partial class GameLogReader : IGameLogs
{
    internal const int MaxCrashes = 10;
    internal const int MaxErrors = 50;
    private const int MaxCrashFolders = 60;
    private const int MaxLine = 500;
    private const int SignatureFrames = 5;
    private const long MaxCrashFile = 4L << 20;

    private readonly int _headBytes;
    private readonly int _tailBytes;

    public GameLogReader()
        : this(1 << 20, 7 << 20)
    {
    }

    /// <param name="headBytes">Of a longer log, read from the start: the mods are started there.</param>
    /// <param name="tailBytes">Read from the end.</param>
    internal GameLogReader(int headBytes, int tailBytes) => (_headBytes, _tailBytes) = (headBytes, tailBytes);

    public GameLogs Read(GameInstall game, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(game);
        var ue4ss = Enum.GetValues<Ue4ssLayout>().Select(layout => ReadText(Below(game.RootPath, Ue4ssPaths.Root(layout) + "/UE4SS.log")))
            .OfType<LogText>().OrderByDescending(log => log.At).FirstOrDefault();
        ct.ThrowIfCancellationRequested();
        var ronbank = ReadText(Below(game.RootPath, RonbankPaths.Log));
        ct.ThrowIfCancellationRequested();
        return new GameLogs(
            ue4ss is null ? null : ParseUe4ss(ue4ss.At, ue4ss.Lines, ct),
            ronbank is null ? null : ParseRonbank(ronbank.At, ronbank.Lines),
            ReadCrashes(Below(game.LocalAppDataPath, "Saved/Crashes"), ct));
    }

    private static string Below(string root, string relative) => Path.Combine(root, relative.Replace('/', Path.DirectorySeparatorChar));

    // ---- files ----

    private sealed record LogText(DateTimeOffset At, string[] Lines);

    private LogText? ReadText(string path)
    {
        try
        {
            if (!File.Exists(path)) return null;
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var at = new DateTimeOffset(File.GetLastWriteTimeUtc(path), TimeSpan.Zero);
            var length = stream.Length;
            if (length <= (long)_headBytes + _tailBytes) return new LogText(at, Lines(Decode(ReadPart(stream, 0, (int)length))));
            var head = ReadPart(stream, 0, _headBytes);
            var wide = IsWide(head);
            // The part has to start on a whole character.
            var start = length - _tailBytes;
            if (wide && start % 2 != 0) start++;
            string[] first = Lines(Decode(head)), last = Lines(Decode(ReadPart(stream, start, (int)(length - start)), wide));
            // Both parts are cut in the middle of a line.
            return new LogText(at, [.. first.SkipLast(1), .. last.Skip(1)]);
        }
        catch (Exception e) when (PathText.IsExpectedError(e))
        {
            return null;
        }
    }

    private static byte[] ReadPart(FileStream stream, long start, int count)
    {
        stream.Position = start;
        var bytes = new byte[count];
        var read = stream.ReadAtLeast(bytes, count, throwOnEndOfStream: false);
        return read == count ? bytes : bytes[..read];
    }

    /// <summary>UTF-16 with the low byte first: some builds of UE4SS write their log that way.</summary>
    private static bool IsWide(byte[] bytes) => bytes.Length >= 2 && ((bytes[0] == 0xFF && bytes[1] == 0xFE) || (bytes[0] != 0 && bytes[1] == 0));

    private static string Decode(byte[] bytes, bool? wide = null) => (wide ?? IsWide(bytes) ? Encoding.Unicode : Encoding.UTF8).GetString(bytes).TrimStart('\uFEFF');

    private static string[] Lines(string text) => text.Split('\n').Select(line => line.TrimEnd('\r')).ToArray();

    // ---- UE4SS ----

    [GeneratedRegex(@"^\[\d{4}-\d\d-\d\d \d\d:\d\d:\d\d(\.\d+)?\] ?")]
    private static partial Regex Ue4ssStamp();

    [GeneratedRegex(@"^UE4SS - v(\d[\w.\-]*)")]
    private static partial Regex Ue4ssVersion();

    [GeneratedRegex(@"^(?:Starting (?:Lua|C\+\+) mod '(?<name>.+)'|Mod '(?<name>.+)' has enabled\.txt, starting mod)")]
    private static partial Regex StartedMod();

    /// <summary>"Error:" and "Fatal Error:" at the start, after any number of [tags].</summary>
    [GeneratedRegex(@"^(?:\[[^\]]*\]\s*)*(?:Fatal(?: Error)?|Error)\s*:\s*(?<rest>.*)$", RegexOptions.IgnoreCase)]
    private static partial Regex Announced();

    /// <summary>"Error: 0" and "Error: none" say that all is well.</summary>
    [GeneratedRegex(@"^(?:0|none|no|nil|null|false|ok|success|no errors?)?[\s.]*$", RegexOptions.IgnoreCase)]
    private static partial Regex Nothing();

    [GeneratedRegex(@"\bfailed to load (?:the )?(?:dll|mod|c\+\+ mod|library)\b", RegexOptions.IgnoreCase)]
    private static partial Regex LoadFailed();

    /// <summary>What Lua returns; the text after it is the message.</summary>
    [GeneratedRegex(@"\bLUA_ERR(?:RUN|SYNTAX|MEM|ERR|FILE)\b")]
    private static partial Regex LuaResult();

    [GeneratedRegex(@"\.lua""?\]?:\d+: (?!in )")]
    private static partial Regex LuaPlace();

    /// <summary>
    /// Lua's own messages. A place alone is not enough: mods print texts with a place in them as well.
    /// </summary>
    [GeneratedRegex(@"attempt to \w+|module '[^']*' not found|bad argument #|'[^']+' expected|<\w+> expected|expected near|\w+ expected, got |unexpected symbol|unfinished (?:string|long)|malformed number|stack overflow|not enough memory")]
    private static partial Regex LuaMessage();

    [GeneratedRegex(@"^\s*(?:stack traceback:|\[C\]: in |.*\.lua:\d+: in )")]
    private static partial Regex Traceback();

    [GeneratedRegex(@"[\\/]Mods[\\/](?<name>[^\\/:*?""<>|]+)[\\/]", RegexOptions.IgnoreCase)]
    private static partial Regex FolderInPath();

    /// <summary>Lua keeps only the last 60 characters of a path: "...ceDirector\Scripts\main.lua:3:".</summary>
    [GeneratedRegex(@"(?<name>[^\\/:*?""<>|]*)[\\/](?:Scripts|dlls)[\\/]", RegexOptions.IgnoreCase)]
    private static partial Regex FolderBeforeScripts();

    [GeneratedRegex(@"\bmod '(?<name>[^']+)'|\bfor mod (?<name>[^,:'""]+?)(?=\s*(?:,|:|\.?$| because))", RegexOptions.IgnoreCase)]
    private static partial Regex NamedMod();

    [GeneratedRegex(@"\[(?<name>[^\]]+)\]")]
    private static partial Regex Tag();

    internal static Ue4ssLog ParseUe4ss(DateTimeOffset at, IReadOnlyList<string> all, CancellationToken ct)
    {
        var lines = all.Select(line => (Text: Ue4ssStamp().Replace(line, string.Empty), Stamped: Ue4ssStamp().IsMatch(line))).ToArray();
        // One log is one run, but nothing is lost by making sure.
        var begin = Math.Max(0, Array.FindLastIndex(lines, line => Ue4ssVersion().IsMatch(line.Text)));
        string? version = null;
        var started = new List<string>();
        for (var i = begin; i < lines.Length; i++)
        {
            if (Ue4ssVersion().Match(lines[i].Text) is { Success: true } known) version = known.Groups[1].Value;
            if (StartedMod().Match(lines[i].Text) is { Success: true } mod && !started.Contains(mod.Groups["name"].Value, StringComparer.OrdinalIgnoreCase)) started.Add(mod.Groups["name"].Value);
        }

        var errors = new List<Ue4ssError>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        for (var i = begin; i < lines.Length && errors.Count < MaxErrors; i++)
        {
            if (i % 4096 == 0) ct.ThrowIfCancellationRequested();
            var text = lines[i].Text.Trim();
            if (!IsFailure(text)) continue;
            var folder = FolderOf(text, started);
            // The first line may say only what went wrong, and the lines below it where.
            for (var next = i + 1; folder is null && !LuaPlace().IsMatch(text) && next < lines.Length && next <= i + 20 && !lines[next].Stamped && Traceback().IsMatch(lines[next].Text); next++)
                if (FolderOf(lines[next].Text, started) is { } found) (folder, text) = (found, text + " | " + lines[next].Text.Trim());
            text = Shorten(text);
            if (seen.Add(text)) errors.Add(new Ue4ssError(folder, text));
        }
        return new Ue4ssLog(at, version, started, errors);
    }

    /// <summary>
    /// The word "error" alone means nothing here: UE4SS lists names such as ArIsError and bKismetScriptError in every run, and
    /// what its own scan ("[PS]") does not find mostly does no harm. When it does, a line with "Fatal Error" follows.
    /// </summary>
    private static bool IsFailure(string text)
    {
        if (text.Length == 0 || text.StartsWith("[PS]", StringComparison.Ordinal) || Traceback().IsMatch(text)) return false;
        if (Announced().Match(text) is { Success: true } announced) return !Nothing().IsMatch(announced.Groups["rest"].Value);
        return LoadFailed().IsMatch(text) || LuaResult().IsMatch(text) || (LuaPlace().IsMatch(text) && LuaMessage().IsMatch(text));
    }

    private static string? FolderOf(string text, List<string> started)
    {
        foreach (Match match in FolderInPath().Matches(text))
            if (!match.Groups["name"].Value.Equals("shared", StringComparison.OrdinalIgnoreCase)) return match.Groups["name"].Value;
        foreach (Match match in FolderBeforeScripts().Matches(text))
        {
            var name = match.Groups["name"].Value.Trim();
            var dots = name.LastIndexOf("...", StringComparison.Ordinal);
            var cut = dots >= 0;
            if (cut) name = name[(dots + 3)..];
            // Without its beginning a name must still lead to one mod only.
            var fitting = started.Where(s => cut ? name.Length >= 3 && s.EndsWith(name, StringComparison.OrdinalIgnoreCase) : s.Equals(name, StringComparison.OrdinalIgnoreCase)).ToArray();
            if (fitting.Length == 1) return fitting[0];
        }
        if (NamedMod().Match(text) is { Success: true } named) return named.Groups["name"].Value.Trim();
        return Tag().Matches(text).Select(tag => started.FirstOrDefault(s => s.Equals(tag.Groups["name"].Value, StringComparison.OrdinalIgnoreCase))).FirstOrDefault(s => s is not null);
    }

    private static string Shorten(string text) => text.Length <= MaxLine ? text : text[..(char.IsHighSurrogate(text[MaxLine - 1]) ? MaxLine - 1 : MaxLine)] + "…";

    // ---- ronbank ----

    [GeneratedRegex(@"^\[\d\d:\d\d:\d\d\.\d+\] ?")]
    private static partial Regex RonbankStamp();

    [GeneratedRegex(@"^(?<what>loaded|fail|skip) (?<bank>.+?\.bank)(?= [\[(]|\s*$)", RegexOptions.IgnoreCase)]
    private static partial Regex BankResult();

    internal static RonbankLog ParseRonbank(DateTimeOffset at, IReadOnlyList<string> all)
    {
        var lines = all.Select(line => RonbankStamp().Replace(line, string.Empty).Trim()).ToList();
        var begin = Math.Max(0, lines.FindLastIndex(line => line.StartsWith(RonbankPaths.ContentMark, StringComparison.OrdinalIgnoreCase)));
        var loaded = new List<string>();
        var failed = new List<(string Bank, string Line)>();
        foreach (var line in lines.Skip(begin))
        {
            if (BankResult().Match(line) is not { Success: true } result) continue;
            var bank = result.Groups["bank"].Value;
            if (!result.Groups["what"].Value.Equals("loaded", StringComparison.OrdinalIgnoreCase)) failed.Add((bank, Shorten(line)));
            else if (!loaded.Contains(bank, StringComparer.OrdinalIgnoreCase)) loaded.Add(bank);
        }
        // One that played once in this run is no broken one, whatever happened when it was asked for again.
        return new RonbankLog(at, loaded, failed.Where(f => !loaded.Contains(f.Bank, StringComparer.OrdinalIgnoreCase)).DistinctBy(f => f.Bank.ToUpperInvariant()).ToArray());
    }

    // ---- crashes ----

    [GeneratedRegex(@"^\s*(?<module>\S.*?)\s+0x[0-9a-f]+ \+ (?<offset>[0-9a-f]+)\s*$", RegexOptions.IgnoreCase | RegexOptions.Multiline)]
    private static partial Regex Frame();

    private static List<GameCrash> ReadCrashes(string root, CancellationToken ct)
    {
        var crashes = new List<GameCrash>();
        try
        {
            if (!Directory.Exists(root)) return crashes;
            foreach (var folder in new DirectoryInfo(root).EnumerateDirectories().OrderByDescending(d => d.LastWriteTimeUtc).Take(MaxCrashFolders))
            {
                ct.ThrowIfCancellationRequested();
                if (crashes.Count == MaxCrashes) break;
                if (ReadCrash(folder) is { } crash) crashes.Add(crash);
            }
        }
        catch (Exception e) when (PathText.IsExpectedError(e))
        {
            // What was read so far is still true.
        }
        return crashes;
    }

    private static GameCrash? ReadCrash(DirectoryInfo folder)
    {
        try
        {
            var file = new FileInfo(Path.Combine(folder.FullName, "CrashContext.runtime-xml"));
            if (!file.Exists || file.Length > MaxCrashFile) return null;
            using var stream = new FileStream(file.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            return ParseCrash(new DateTimeOffset(folder.LastWriteTimeUtc, TimeSpan.Zero), Decode(ReadPart(stream, 0, (int)stream.Length)));
        }
        catch (Exception e) when (PathText.IsExpectedError(e))
        {
            return null;
        }
    }

    /// <summary>
    /// Only the few fields that are needed: the file also has the names of the user and the computer. Read as text, because it is
    /// cut off when the reporter was killed.
    /// </summary>
    /// <returns>Null for a report of a game that went on running.</returns>
    internal static GameCrash? ParseCrash(DateTimeOffset at, string xml)
    {
        var type = Field(xml, "CrashType") ?? string.Empty;
        if (IsTrue(Field(xml, "IsEnsure")) || IsTrue(Field(xml, "IsStall")) || type is "Ensure" or "Stall") return null;
        var message = (Field(xml, "ErrorMessage") ?? string.Empty).Trim();
        // The type is all there is to say that it was the graphics card.
        if (message.Length == 0 && type.StartsWith("GPU", StringComparison.OrdinalIgnoreCase)) message = "GPU crash";
        int? seconds = int.TryParse(Field(xml, "SecondsSinceStart"), NumberStyles.None, CultureInfo.InvariantCulture, out var number) ? number : null;
        var frames = Frame().Matches(Field(xml, "PCallStack") ?? string.Empty).Select(f => (Module: f.Groups["module"].Value, Offset: f.Groups["offset"].Value.ToLowerInvariant())).ToArray();
        return new GameCrash(at, Shorten(message.ReplaceLineEndings(" ")), seconds, frames.Select(f => f.Module).ToArray(),
            string.Join('|', frames.Take(SignatureFrames).Select(f => $"{f.Module}+{f.Offset}")),
            IsTrue(Field(xml, "MemoryStats.bIsOOM")) || type.Equals("OutOfMemory", StringComparison.OrdinalIgnoreCase));
    }

    private static bool IsTrue(string? value) => value?.Trim() is "1" or "true" or "True";

    private static string? Field(string xml, string name)
    {
        var open = $"<{name}>";
        var start = xml.IndexOf(open, StringComparison.Ordinal);
        if (start < 0) return null;
        start += open.Length;
        var end = xml.IndexOf($"</{name}>", start, StringComparison.Ordinal);
        return end < 0 ? null : WebUtility.HtmlDecode(xml[start..end]);
    }
}
