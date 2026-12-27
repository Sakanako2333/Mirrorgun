using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using RonMods.Contracts;

namespace RonMods.Game;

/// <summary>
/// Reads what UE4SS, ronbank, ReShade and the game's crash reporter wrote. The files belong to programs that may be running, so
/// everything is opened shared; what is missing, locked or damaged counts as not there.
/// </summary>
public sealed partial class GameLogReader : IGameLogs
{
    internal const int MaxKept = 5;
    internal const int MaxClashes = 10;
    internal const int MaxCrashes = 10;
    internal const int MaxErrors = 50;
    private const int MaxCrashFolders = 60;
    private const int MaxLine = 500;
    private const int SignatureFrames = 5;
    private const long MaxCrashFile = 4L << 20;

    private readonly int _headBytes;
    private readonly int _tailBytes;

    private readonly string? _keepFolder;

    /// <param name="keepFolder">For copies of the logs of earlier runs; null keeps none.</param>
    public GameLogReader(string? keepFolder = null)
        : this(1 << 20, 7 << 20, keepFolder)
    {
    }

    /// <param name="headBytes">Of a longer log, read from the start: the mods are started there.</param>
    /// <param name="tailBytes">Read from the end.</param>
    internal GameLogReader(int headBytes, int tailBytes, string? keepFolder = null) => (_headBytes, _tailBytes, _keepFolder) = (headBytes, tailBytes, keepFolder);

    public GameLogs Read(GameInstall game, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(game);
        var ue4ss = NewestLog(game) is { } path ? ReadText(path) : null;
        ct.ThrowIfCancellationRequested();
        var ronbank = ReadText(Below(game.RootPath, RonbankPaths.Log));
        ct.ThrowIfCancellationRequested();
        var reShade = ReadText(Below(game.RootPath, ReShadePaths.Log));
        ct.ThrowIfCancellationRequested();
        return new GameLogs(
            ue4ss is null ? null : ParseUe4ss(ue4ss.At, ue4ss.Lines, ct),
            ronbank is null ? null : ParseRonbank(ronbank.At, ronbank.Lines),
            ReadCrashes(Below(game.LocalAppDataPath, "Saved/Crashes"), ct))
        {
            Earlier = ReadKept(game, ue4ss?.At, ct),
            ReShade = reShade is null ? null : ParseReShade(reShade.At, reShade.Lines),
        };
    }

    /// <summary>Of the places of both layouts.</summary>
    private static string? NewestLog(GameInstall game) => Enum.GetValues<Ue4ssLayout>().Select(layout => Below(game.RootPath, Ue4ssPaths.Root(layout) + "/UE4SS.log"))
        .Where(File.Exists).OrderByDescending(File.GetLastWriteTimeUtc).FirstOrDefault();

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
            return new LogText(at, Lines(Decode(ReadLimited(stream))));
        }
        catch (Exception e) when (PathText.IsExpectedError(e))
        {
            return null;
        }
    }

    /// <summary>All of a file, or its start and its end when it is too long. Both parts then hold whole lines only.</summary>
    private byte[] ReadLimited(FileStream stream)
    {
        var length = stream.Length;
        if (length <= (long)_headBytes + _tailBytes) return ReadPart(stream, 0, (int)length);
        var head = ReadPart(stream, 0, _headBytes);
        var wide = IsWide(head);
        // The part has to start on a whole character.
        var start = length - _tailBytes;
        if (wide && start % 2 != 0) start++;
        var tail = ReadPart(stream, start, (int)(length - start));
        return [.. head[..AfterLineBreak(head, wide, last: true)], .. tail[AfterLineBreak(tail, wide, last: false)..]];
    }

    /// <summary>The position after the first or last line break; the start when there is none.</summary>
    private static int AfterLineBreak(byte[] bytes, bool wide, bool last)
    {
        var step = wide ? 2 : 1;
        var count = bytes.Length / step;
        for (var n = 0; n < count; n++)
        {
            var at = (last ? count - 1 - n : n) * step;
            if (bytes[at] == (byte)'\n' && (!wide || bytes[at + 1] == 0)) return at + step;
        }
        return 0;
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

    private static string Decode(byte[] bytes) => (IsWide(bytes) ? Encoding.Unicode : Encoding.UTF8).GetString(bytes).TrimStart('\uFEFF');

    private static string[] Lines(string text) => text.Split('\n').Select(line => line.TrimEnd('\r')).ToArray();

    // ---- logs of earlier runs ----

    /// <summary>With the end of the run in UTC, and a mark of the game folder: the scripts of another installation are not these.</summary>
    [GeneratedRegex(@"^UE4SS-(?<at>\d{8}-\d{6})-(?<game>[0-9a-f]{8})\.log$")]
    private static partial Regex KeptName();

    private const string KeptTime = "yyyyMMdd-HHmmss";

    private static string MarkOf(GameInstall game) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(Path.TrimEndingDirectorySeparator(game.RootPath).ToUpperInvariant())))[..8];

    public void Keep(GameInstall game)
    {
        if (_keepFolder is null) return;
        try
        {
            if (NewestLog(game) is not { } path) return;
            var at = File.GetLastWriteTimeUtc(path);
            var kept = Path.Combine(_keepFolder, $"UE4SS-{at.ToString(KeptTime, CultureInfo.InvariantCulture)}-{MarkOf(game)}.log");
            if (File.Exists(kept) || !IsFree(path)) return;
            byte[] content;
            using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete)) content = ReadLimited(stream);
            // The game was started in this moment.
            if (content.Length == 0 || File.GetLastWriteTimeUtc(path) != at) return;

            Directory.CreateDirectory(_keepFolder);
            var temporary = $"{kept}.{Guid.NewGuid():N}.tmp";
            try
            {
                File.WriteAllBytes(temporary, content);
                File.Move(temporary, kept, overwrite: false);
            }
            finally
            {
                File.Delete(temporary);
            }
            // The names begin with the time.
            foreach (var old in new DirectoryInfo(_keepFolder).GetFiles("UE4SS-*.log").Where(f => KeptName().IsMatch(f.Name)).OrderByDescending(f => f.Name, StringComparer.Ordinal).Skip(MaxKept)) old.Delete();
            // Of a program that was ended while it wrote.
            foreach (var left in new DirectoryInfo(_keepFolder).GetFiles("UE4SS-*.tmp").Where(f => DateTime.UtcNow - f.LastWriteTimeUtc > TimeSpan.FromDays(1))) left.Delete();
        }
        catch (Exception)
        {
            // Only a help for a later look at a crash. Nothing else may suffer from it, whatever went wrong.
        }
    }

    /// <summary>
    /// Nobody has the file open for writing. Closed again at once: while it is open this way, a game that starts now
    /// could not write its log.
    /// </summary>
    private static bool IsFree(string path)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            return true;
        }
        catch (Exception e) when (PathText.IsExpectedError(e))
        {
            return false;
        }
    }

    /// <param name="current">The end of the run whose log is still in the game folder.</param>
    private List<Ue4ssLog> ReadKept(GameInstall game, DateTimeOffset? current, CancellationToken ct)
    {
        var logs = new List<Ue4ssLog>();
        try
        {
            if (_keepFolder is null || !Directory.Exists(_keepFolder)) return logs;
            var mark = MarkOf(game);
            foreach (var file in new DirectoryInfo(_keepFolder).GetFiles("UE4SS-*.log").OrderByDescending(f => f.Name, StringComparer.Ordinal))
            {
                ct.ThrowIfCancellationRequested();
                if (KeptName().Match(file.Name) is not { Success: true } name || name.Groups["game"].Value != mark
                    || name.Groups["at"].Value == current?.UtcDateTime.ToString(KeptTime, CultureInfo.InvariantCulture)
                    || !DateTime.TryParseExact(name.Groups["at"].Value, KeptTime, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var at)) continue;
                if (ReadText(file.FullName) is { } text) logs.Add(ParseUe4ss(new DateTimeOffset(at, TimeSpan.Zero), text.Lines, ct));
            }
        }
        catch (Exception e) when (PathText.IsExpectedError(e))
        {
            // What was read so far is still true.
        }
        return logs;
    }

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
    [GeneratedRegex(@"attempt to \w+|module '[^']*' not found|bad argument #|'[^']+' expected|<\w+> expected|expected near|\w+ expected, got |unexpected symbol|unfinished (?:string|long)|malformed number|stack overflow|not enough memory|no UFunction with the specified name")]
    private static partial Regex LuaMessage();

    /// <summary>"[Lua] [Foo] ...": what a mod prints.</summary>
    [GeneratedRegex(@"^\[Lua\]\s*\[[^\]]+\]")]
    private static partial Regex OwnWords();

    [GeneratedRegex(@"^(?:\[[^\]]*\]\s*)*(?:Warning|Warn|(?:\w+ )?Exception)\s*:\s*(?<rest>.*)$", RegexOptions.IgnoreCase)]
    private static partial Regex Warned();

    /// <summary>Failures inside UE4SS: a callback that is gone, and a function of the game that a mod wants to hook but that is not there.</summary>
    [GeneratedRegex(@"\bRef was not \w+|\bTried to register a hook\b|\bno UFunction with the specified name\b|^\[Lua::[\w:]+\].*\b(?:not|failed|invalid|error)\b", RegexOptions.IgnoreCase)]
    private static partial Regex Inside();

    /// <summary>Only in what mods print: UE4SS itself says "Could not find" in every run and goes on.</summary>
    [GeneratedRegex(@"^\[Lua\]\s*(?:\[[^\]]*\]\s*)*(?:(?-i:ERROR|FAILED|FAILURE)\b(?!\s*(?:handl|log|count|[:=]\s*(?:0|none|no)\b))|.*?\b(?:failed to|could not|couldn't|cannot|can't|unable to) \w+)", RegexOptions.IgnoreCase)]
    private static partial Regex OwnTrouble();

    [GeneratedRegex(@"\bfalling back\b", RegexOptions.IgnoreCase)]
    private static partial Regex HelpedItself();

    /// <summary>The number of the line in a script stays: another line is another error.</summary>
    [GeneratedRegex(@"(?<place>\.lua""?\]?:\d+:)|0x[0-9a-f]+|\b(?=[0-9a-f]*\d)[0-9a-f]{8,}\b|(?<![A-Za-z])\d+(?:[.,:]\d+)*", RegexOptions.IgnoreCase)]
    private static partial Regex Changing();

    // "v1_4_2", "1.5.0", "v3", "1.5.0-beta". A number without a dot and without a v is no version.
    private const string Version = @"(?<![\w.])(?:v\s?\d+(?:[._]\d+)*|\d+(?:[._]\d+)+)(?:[-+]?[A-Za-z]\w*)?";
    private const string HostWord = @"\b(?:host|server)(?:'s)?\b", OwnWord = @"\b(?:you|your|yours|client|local|mine|our)(?:'s|'re)?\b";

    [GeneratedRegex($@"{HostWord}.{{0,60}}?(?<host>{Version}).{{0,40}}?{OwnWord}.{{0,40}}?(?<own>{Version})", RegexOptions.IgnoreCase)]
    private static partial Regex HostFirst();

    [GeneratedRegex($@"{OwnWord}.{{0,60}}?(?<own>{Version}).{{0,40}}?{HostWord}.{{0,40}}?(?<host>{Version})", RegexOptions.IgnoreCase)]
    private static partial Regex OwnFirst();

    /// <summary>Two addresses of computers look like two versions.</summary>
    [GeneratedRegex(@"\bversions?\b|\bmismatch|\bruns?\b|\brunning\b|\bv\s?\d", RegexOptions.IgnoreCase)]
    private static partial Regex AboutVersions();

    /// <summary>Then the others have to change something, and "host" and "you" are the same.</summary>
    [GeneratedRegex(@"\bhost\s*\(you\)|\byou\s*\((?:the )?host\)|\byou(?:'re| are) (?:the |now )*(?:host|server)|\b(?:i am|we are) (?:the )?host|\bhosting\b", RegexOptions.IgnoreCase)]
    private static partial Regex OwnGame();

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

        var errors = new Findings();
        var remarks = new Findings();
        var clashes = new List<VersionClash>();
        for (var i = begin; i < lines.Length; i++)
        {
            if (i % 4096 == 0) ct.ThrowIfCancellationRequested();
            var text = lines[i].Text.Trim();
            if (text.Length == 0 || text.StartsWith("[PS]", StringComparison.Ordinal) || Traceback().IsMatch(text)) continue;
            if (ClashIn(text, started) is { } clash)
            {
                // The same one is told in several ways, and again on every map.
                if (clashes.Count < MaxClashes && !clashes.Any(c => c with { Line = clash.Line } == clash)) clashes.Add(clash);
                continue;
            }
            var found = IsFailure(text) ? errors : IsRemark(text) ? remarks : null;
            if (found is null) continue;
            var folder = FolderOf(text, started);
            // The first line may say only what went wrong, and the lines below it where.
            for (var next = i + 1; folder is null && !LuaPlace().IsMatch(text) && next < lines.Length && next <= i + 20 && !lines[next].Stamped && Traceback().IsMatch(lines[next].Text); next++)
                if (FolderOf(lines[next].Text, started) is { } below) (folder, text) = (below, text + " | " + lines[next].Text.Trim());
            found.Add(folder, Shorten(text));
        }
        return new Ue4ssLog(at, version, started, errors.All) { Remarks = remarks.All, Clashes = clashes };
    }

    /// <summary>Counts lines that differ only in numbers as one.</summary>
    private sealed class Findings
    {
        private readonly Dictionary<string, int> _places = new(StringComparer.Ordinal);
        public List<Ue4ssError> All { get; } = [];

        public void Add(string? folder, string text)
        {
            var key = folder + "|" + Changing().Replace(text, m => m.Groups["place"].Success ? m.Value : "#");
            if (_places.TryGetValue(key, out var place)) All[place] = All[place] with { Count = All[place].Count + 1 };
            else if (All.Count < MaxErrors)
            {
                _places[key] = All.Count;
                All.Add(new Ue4ssError(folder, text));
            }
        }
    }

    private static VersionClash? ClashIn(string text, List<string> started)
    {
        var match = HostFirst().Match(text);
        if (!match.Success) match = OwnFirst().Match(text);
        if (!match.Success || !AboutVersions().IsMatch(text) || OwnGame().IsMatch(text)) return null;
        string host = Clean(match.Groups["host"].Value), own = Clean(match.Groups["own"].Value);
        return Same(host, own) ? null : new VersionClash(FolderOf(text, started), host, own, Shorten(text));

        static string Clean(string version) => version.TrimStart('v', 'V').Trim().Replace('_', '.');
        static bool Same(string a, string b) => Short(a).Equals(Short(b), StringComparison.OrdinalIgnoreCase);
        // 1.5 is 1.5.0.
        static string Short(string version) => version.EndsWith(".0", StringComparison.Ordinal) ? Short(version[..^2]) : version;
    }

    /// <summary>
    /// The word "error" alone means nothing here: UE4SS lists names such as ArIsError and bKismetScriptError in every run, and
    /// what its own scan ("[PS]") does not find mostly does no harm. When it does, a line with "Fatal Error" follows.
    /// </summary>
    private static bool IsFailure(string text)
    {
        // A mod may call anything an error; only when it repeats what Lua said, with the place, is it one.
        if (OwnWords().IsMatch(text) && !LuaPlace().IsMatch(text)) return false;
        if (Announced().Match(text) is { Success: true } announced) return !Nothing().IsMatch(announced.Groups["rest"].Value);
        return LoadFailed().IsMatch(text) || LuaResult().IsMatch(text) || (LuaPlace().IsMatch(text) && LuaMessage().IsMatch(text));
    }

    /// <summary>Worth reading when something is wrong, but no proof of anything.</summary>
    private static bool IsRemark(string text)
    {
        if (Announced().Match(text) is { Success: true } announced) return !Nothing().IsMatch(announced.Groups["rest"].Value);
        if (Warned().Match(text) is { Success: true } warned) return !Nothing().IsMatch(warned.Groups["rest"].Value);
        return Inside().IsMatch(text) || (OwnTrouble().IsMatch(text) && !HelpedItself().IsMatch(text));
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

    // ---- ReShade ----

    /// <summary>"14:25:07:123 [ 1234] | ERROR | text". The compiler's own words follow on lines without this start.</summary>
    [GeneratedRegex(@"^\d\d:\d\d:\d\d:\d+ \[ *\d+\] \| (?<level>\w+) *\| (?<text>.*)$")]
    private static partial Regex ReShadeLine();

    [GeneratedRegex(@"^Initializing crosire's ReShade version '(?<version>\d+\.\d+\.\d+)")]
    private static partial Regex ReShadeStart();

    [GeneratedRegex(@"^(?<what>Successfully compiled|Failed to compile) '(?<file>[^']+)'")]
    private static partial Regex EffectResult();

    [GeneratedRegex(@"^Source '(?<file>[^']+)' for texture '[^']*' was not found")]
    private static partial Regex MissingTexture();

    [GeneratedRegex(@"^Preset '.+' uses unknown technique '(?<technique>.+)'\.$")]
    private static partial Regex UnknownTechnique();

    [GeneratedRegex(@"\berror\b", RegexOptions.IgnoreCase)]
    private static partial Regex CompilerError();

    [GeneratedRegex(@"could not open included file '(?<file>[^']+)'")]
    private static partial Regex MissingInclude();

    internal static ReShadeLog ParseReShade(DateTimeOffset at, IReadOnlyList<string> lines)
    {
        string? version = null;
        // The last word counts: effects are compiled again when the player changes a setting.
        var failed = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var textures = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var unknown = new Dictionary<string, string>(StringComparer.Ordinal);
        var includes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        string? reading = null;
        foreach (var line in lines)
        {
            if (ReShadeLine().Match(line) is not { Success: true } entry)
            {
                // Warnings come before the error that stopped the compiler.
                if (reading is null || !CompilerError().IsMatch(line)) continue;
                failed[reading] = Shorten(line.Trim());
                if (MissingInclude().Match(line) is { Success: true } include) includes[reading] = include.Groups["file"].Value;
                reading = null;
                continue;
            }
            reading = null;
            var text = entry.Groups["text"].Value;
            if (ReShadeStart().Match(text) is { Success: true } start)
            {
                version = start.Groups["version"].Value;
                failed.Clear();
                textures.Clear();
                unknown.Clear();
                includes.Clear();
            }
            else if (EffectResult().Match(text) is { Success: true } result)
            {
                var file = result.Groups["file"].Value;
                failed.Remove(file);
                includes.Remove(file);
                if (result.Groups["what"].Value.StartsWith("Success", StringComparison.Ordinal)) continue;
                failed[reading = file] = Shorten(text);
            }
            else if (MissingTexture().Match(text) is { Success: true } texture) textures.TryAdd(texture.Groups["file"].Value, Shorten(text));
            else if (UnknownTechnique().Match(text) is { Success: true } technique) unknown.TryAdd(technique.Groups["technique"].Value, Shorten(text));
        }
        return new ReShadeLog(at, version, failed.Select(f => (f.Key, f.Value)).ToArray(), textures.Select(t => (t.Key, t.Value)).ToArray())
        {
            MissingIncludes = includes,
            UnknownTechniques = unknown.Where(u => !failed.Keys.Any(f => u.Key.EndsWith("@" + f[(f.LastIndexOfAny(['/', '\\']) + 1)..], StringComparison.OrdinalIgnoreCase))).Select(u => (u.Key, u.Value)).ToArray(),
        };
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
