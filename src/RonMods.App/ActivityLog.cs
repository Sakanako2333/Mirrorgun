using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using RonMods.Contracts;

namespace RonMods.App;

/// <summary>
/// What the program did, for finding out later why something went wrong: &lt;DataRoot&gt;/logs/2026-12-23.txt. The player can
/// send the file as it is, so the user name in paths and everything that opens a Nexus account is hidden. Logging never fails and never stops anything.
/// </summary>
internal sealed partial class ActivityLog(string folder, long maxBytes = 5 * 1024 * 1024, int maxFiles = 10) : IProgramLogs
{
    private static readonly string Home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
    private readonly Lock _gate = new();
    private readonly int _process = Environment.ProcessId;
    private string? _file;

    /// <summary>Exists after the first line was written.</summary>
    public string Folder => folder;

    /// <summary>See <see cref="CrashLog"/>. It lies beside the folder of the logs and is cleared with them. Null = there is none.</summary>
    public string? CrashFile { get; init; }

    public static ActivityLog Open(string dataRoot)
    {
        var log = new ActivityLog(Path.Combine(dataRoot, "logs")) { CrashFile = Path.Combine(dataRoot, CrashLog.FileName) };
        log.Write($"==== 启动 {typeof(ActivityLog).Assembly.GetName().Version?.ToString(3)}，{RuntimeInformation.OSDescription} {RuntimeInformation.OSArchitecture}，"
            + $"{CultureInfo.CurrentCulture.Name}，管理员：{(Environment.IsPrivilegedProcess ? "是" : "否")}，数据目录 {dataRoot}");
        return log;
    }

    public void Write(string text)
    {
        try
        {
            var now = DateTimeOffset.Now;
            var line = $"{now:HH:mm:ss.fff} [{_process}] {Hide(text).ReplaceLineEndings("\n").Replace("\n", "\n    ")}\n";
            lock (_gate)
            {
                Directory.CreateDirectory(folder);
                var bytes = Encoding.UTF8.GetBytes(line);
                var path = FileFor(now, bytes.Length);
                // Opened for each line and shared: a second window writes to the same file, and it can be read or sent while the program runs.
                using var stream = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete);
                // Without the mark some Windows programs show the Chinese text as rubbish.
                if (stream.Position == 0) stream.Write(Encoding.UTF8.Preamble);
                stream.Write(bytes);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or NotSupportedException) { Debug.WriteLine(e); }
    }

    /// <summary>Also for crash.txt.</summary>
    internal static string Hide(string text)
    {
        text = Secrets().Replace(text, "$1…");
        return Home.Length < 4 ? text
            : text.Replace(Home, "%USERPROFILE%", StringComparison.OrdinalIgnoreCase).Replace(Home.Replace('\\', '/'), "%USERPROFILE%", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// What follows in links and answers of Nexus: the key of a download, the account, tokens. Mostly such values are kept in
    /// types that do not show them; this is for the text of errors and for whatever is added later.
    /// </summary>
    [GeneratedRegex("""((?:[?&](?:key|md5|expires|user_id|token|access_token|refresh_token|code|code_verifier)=)|(?:"(?:access_token|refresh_token|id_token)"\s*:\s*")|(?:\bBearer\s+)|(?:\bapikey\s*[:=]\s*))[^&\s"'<>”’）)]+""", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Secrets();

    private string FileFor(DateTimeOffset now, int adding)
    {
        var day = now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        if (_file is null || !Path.GetFileName(_file).StartsWith(day, StringComparison.Ordinal) || Length(_file) + adding > maxBytes)
        {
            var n = 1;
            string Name() => Path.Combine(folder, n == 1 ? $"{day}.txt" : $"{day}-{n}.txt");
            while (Length(Name()) + adding > maxBytes) n++;
            _file = Name();
            // Only files this class names itself; the newest stay.
            foreach (var old in OldFiles().OrderByDescending(f => f.LastWriteTimeUtc).Skip(maxFiles - 1)) old.Delete();
        }
        return _file;
    }

    /// <summary>Only files this class names itself, without the one that is written to now.</summary>
    private IEnumerable<FileInfo> OldFiles() => new DirectoryInfo(folder) is { Exists: true } logs
        ? logs.GetFiles("20??-??-??*.txt").Where(f => _file is null || f.FullName != Path.GetFullPath(_file)) : [];

    private IEnumerable<FileInfo> Clearable() => CrashFile is not null && new FileInfo(CrashFile) is { Exists: true } crash ? OldFiles().Append(crash) : OldFiles();

    public (int Files, long Size) Old
    {
        get
        {
            try
            {
                lock (_gate)
                {
                    var files = Clearable().ToList();
                    return (files.Count, files.Sum(f => f.Length));
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return default; }
        }
    }

    public int Clear()
    {
        var gone = 0;
        lock (_gate)
        {
            try
            {
                foreach (var file in Clearable())
                {
                    try
                    {
                        file.Delete();
                        gone++;
                    }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
        return gone;
    }

    private static long Length(string path) => new FileInfo(path) is { Exists: true } file ? file.Length : 0;
}
