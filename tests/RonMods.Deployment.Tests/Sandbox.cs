using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using RonMods.Contracts;

namespace RonMods.Deployment.Tests;

internal sealed class CrashException() : Exception("simulated crash");

/// <summary>Real disk underneath; can stop dead ("crash") or fail once at the n-th changing call, and pretend there are two volumes.</summary>
internal sealed class FaultFs(IFileSystem inner) : IFileSystem
{
    public int Calls;
    /// <summary>Appends that had to reach the disk before going on.</summary>
    public int Flushes;
    public int? CrashAt;
    public int? FailAt;
    public Exception FailWith = Errors.SharingViolation();
    /// <summary>A crash that hits a copy leaves half the file behind.</summary>
    public bool PartialCopy = true;
    public bool Dead;
    public Func<string, string, Exception?>? Fail;
    public Func<string, string, bool>? SameVolumeRule;
    /// <summary>The drive that holds this folder is not connected.</summary>
    public string? Unplugged;
    public long? Free;
    public List<string> Log = [];
    /// <summary>Reading this file fails (locked by another program, drive error).</summary>
    public Func<string, Exception?>? FailRead;
    // Bytes of appended lines that were returned as written but never flushed: a power failure takes them along.
    private readonly Dictionary<string, long> _flushed = [];

    /// <summary>What a power failure does to appends that were not flushed. A plain crash of the program keeps them.</summary>
    public void LosePower()
    {
        foreach (var (path, length) in _flushed)
        {
            if (!File.Exists(path)) continue;
            using var file = new FileStream(path, FileMode.Open, FileAccess.Write);
            if (file.Length > length) file.SetLength(length);
        }
        _flushed.Clear();
    }

    private void Before(string operation, string path, Action? partial = null)
    {
        if (Dead) throw new CrashException();
        var index = Calls++;
        if (index == CrashAt)
        {
            Dead = true;
            if (PartialCopy) partial?.Invoke();
            throw new CrashException();
        }
        if (index == FailAt) throw FailWith;
        if (Fail?.Invoke(operation, path) is { } error) throw error;
        Log.Add($"{operation} {path}");
    }

    /// <summary>Runs before a file is looked at, like another program that is faster.</summary>
    public Action<string>? OnStat;
    public FileStat? Stat(string path)
    {
        OnStat?.Invoke(path);
        return inner.Stat(path);
    }
    /// <summary>Another program opened this file for itself alone. On Windows size and time can still be seen then, but not which file it is.</summary>
    public string? Held;
    public bool SameFile(string a, string b) => a != Held && b != Held && inner.SameFile(a, b);
    public bool IsSameFile(string a, string b) => a == Held || b == Held ? throw Errors.SharingViolation() : inner.IsSameFile(a, b);
    public bool SameVolume(string a, string b) => SameVolumeRule?.Invoke(a, b) ?? inner.SameVolume(a, b);
    public bool VolumeIsThere(string path) => (Unplugged is null || !path.StartsWith(Unplugged, StringComparison.Ordinal)) && inner.VolumeIsThere(path);
    public long FreeSpace(string directory) => Free ?? inner.FreeSpace(directory);
    public IReadOnlyList<string> ListFiles(string directory) => inner.ListFiles(directory);
    public IReadOnlyList<string> ListChildren(string directory) => inner.ListChildren(directory);
    public bool IsDirectoryEmpty(string directory) => inner.IsDirectoryEmpty(directory);
    public string Hash(string path, CancellationToken ct) => FailRead?.Invoke(path) is { } error ? throw error : inner.Hash(path, ct);
    public bool CanRead(string path, bool patient) => FailRead?.Invoke(path) is { } error ? !UnreadableFileException.IsReason(error) : inner.CanRead(path, patient);
    /// <summary>The game is running with this dll.</summary>
    public string? Loaded;
    public bool MayBeInUse(string path) => path == Loaded || inner.MayBeInUse(path);
    public byte[]? ReadAll(string path) => FailRead?.Invoke(path) is { } error ? throw error : inner.ReadAll(path);

    public void CreateDirectory(string path) { Before("mkdir", path); inner.CreateDirectory(path); }
    public void RemoveDirectory(string path) { Before("rmdir", path); inner.RemoveDirectory(path); }

    public void Rename(string from, string to)
    {
        Before("rename", to);
        if (SameVolumeRule is not null && !SameVolumeRule(from, to)) throw new CrossVolumeException();
        inner.Rename(from, to);
    }

    public void RenameOver(string from, string to) { Before("replace", to); inner.RenameOver(from, to); }
    public void Delete(string path) { Before("delete", path); inner.Delete(path); _flushed.Remove(path); }
    public bool DeleteUnchanged(string path, long size, long mtimeTicks, long? change) { Before("delete", path); return inner.DeleteUnchanged(path, size, mtimeTicks, change); }

    public void HardLink(string existing, string newPath)
    {
        Before("link", newPath);
        if (SameVolumeRule is not null && !SameVolumeRule(existing, newPath)) throw new IOException("cannot link across volumes");
        inner.HardLink(existing, newPath);
    }

    public string Copy(string from, string to, CancellationToken ct, Action<long>? progress = null)
    {
        Before("copy", to, () => File.WriteAllBytes(to, File.ReadAllBytes(from)[..(int)(new FileInfo(from).Length / 2)]));
        return inner.Copy(from, to, ct, progress);
    }

    public void WriteAtomic(string path, byte[] data) { Before("write", path); inner.WriteAtomic(path, data); }
    public void Write(string path, byte[] data)
    {
        Before("write", path, () => File.WriteAllBytes(path, data[..(data.Length / 2)]));
        inner.Write(path, data);
    }
    public void Append(string path, string line, bool durable)
    {
        Before("append", path);
        var before = File.Exists(path) ? new FileInfo(path).Length : 0;
        inner.Append(path, line, durable);
        if (durable) Flushes++;
        if (durable) _flushed[path] = new FileInfo(path).Length;
        else _flushed.TryAdd(path, before);
    }
}

internal static class Errors
{
    public static IOException SharingViolation() => new("The process cannot access the file because it is being used by another process.", unchecked((int)0x80070020));
    public static IOException DiskFull() => new("There is not enough space on the disk.", unchecked((int)0x80070070));
}

/// <summary>A throw-away game folder, save folder, mod library and state folder.</summary>
internal sealed class Sandbox : IDisposable
{
    private static long _clock = DateTime.UtcNow.AddDays(-30).Ticks;
    public string Root { get; } = Path.Combine(Path.GetTempPath(), "ronmods-deployment-tests", Guid.NewGuid().ToString("N"));
    public string Game => Path.Combine(Root, "game");
    public string AppData => Path.Combine(Root, "appdata");
    public string Library => Path.Combine(Root, "library");
    public string State => Path.Combine(Root, "state");
    public GameInstall Install => new(Game, AppData, "100", null);
    public FaultFs Fs { get; private set; } = NewFs();
    public int MaxPath { get; set; } = 1024;
    /// <summary>0: a held lock is reported at once.</summary>
    public int LockWaitMs { get; set; }

    public const string WeaponsBank = "ReadyOrNot/Content/FMOD/Desktop/Weapons.bank";
    public const string UiBank = "ReadyOrNot/Content/FMOD/Desktop/UI.bank";
    public const string Intro = "ReadyOrNot/Content/Movies/intro.mp4";
    public const string PlayerSave = "Saved/SaveGames/MetaGameProfile.sav";

    public Sandbox()
    {
        Outside(G("ReadyOrNot/Content/Paks/pakchunk0.pak"), "stock pak");
        Outside(G(WeaponsBank), "stock weapons bank");
        Outside(G(UiBank), "stock ui bank");
        Outside(G(Intro), "stock intro movie");
        Outside(A(PlayerSave), "the player's progress");
        Directory.CreateDirectory(Path.Combine(Library, "mods"));
    }

    public static FaultFs NewFs() => new(new RealFileSystem { Durable = false, RetryLocks = false });

    /// <summary>A fresh engine, as after a restart. Pass false to keep the current (possibly dead) file system.</summary>
    public IDeploymentEngine Engine(bool fresh = true)
    {
        if (fresh)
        {
            var rule = Fs.SameVolumeRule;
            Fs = NewFs();
            Fs.SameVolumeRule = rule;
        }
        return new DeploymentEngineFactory(State, Fs) { MaxPathLength = MaxPath, LockWaitMs = LockWaitMs }.Create(Install, Library);
    }

    /// <summary>From here on the library is on another volume than the game.</summary>
    public void SplitVolumes() =>
        Fs.SameVolumeRule = (a, b) => a.StartsWith(Library, StringComparison.Ordinal) == b.StartsWith(Library, StringComparison.Ordinal);

    public string G(string relative) => Path.Combine(Game, relative.Replace('/', Path.DirectorySeparatorChar));
    public string A(string relative) => Path.Combine(AppData, relative.Replace('/', Path.DirectorySeparatorChar));
    /// <summary>Backups of this game folder; one library can serve several.</summary>
    public string Originals => Path.Combine(Library, "originals", DeploymentEngineFactory.GameId(Game));
    public string Superseded => Path.Combine(Originals, "_superseded");
    public string Original(string relative) => Path.Combine(Originals, "Game", relative.Replace('/', Path.DirectorySeparatorChar));
    public string[] SupersededFiles => Directory.Exists(Superseded) ? Directory.GetFiles(Superseded, "*", SearchOption.AllDirectories) : [];

    /// <summary>Writes a file the way another program would: a new file with a time nothing else has.</summary>
    public static void Outside(string path, string content)
    {
        // A wrongly built path must fail the test, not write somewhere on the developer's disk.
        if (!Path.GetFullPath(path).StartsWith(Path.GetFullPath(Path.GetTempPath()), StringComparison.OrdinalIgnoreCase)) throw new InvalidOperationException($"Outside the temp folder: {path}");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.Delete(path);
        File.WriteAllText(path, content);
        File.SetLastWriteTimeUtc(path, new DateTime(Interlocked.Add(ref _clock, TimeSpan.TicksPerSecond * 7), DateTimeKind.Utc));
    }

    public string ModFile(string mod, string file, string? content = null)
    {
        var path = Path.Combine(Library, "mods", mod, file.Replace('/', Path.DirectorySeparatorChar));
        Outside(path, content ?? $"MOD {mod}/{file}");
        return path;
    }

    public static Guid IdOf(string mod) => new(MD5.HashData(Encoding.UTF8.GetBytes(mod)));

    public DesiredFile Want(string mod, string file, FileKind kind, string target, string? content = null)
    {
        var path = Path.Combine(Library, "mods", mod, file.Replace('/', Path.DirectorySeparatorChar));
        if (content is not null || !File.Exists(path)) ModFile(mod, file, content);
        var root = kind == FileKind.WorldGenSave || kind == FileKind.PlayerSave ? TargetRoot.LocalAppData : TargetRoot.Game;
        return new DesiredFile(IdOf(mod), mod, path, InstallTarget.Create(root, target), kind, new FileInfo(path).Length);
    }

    public DesiredFile Pak(int order, string mod, string file = "x.pak") =>
        Want(mod, file, FileKind.Pak, $"{GameFolders.ManagedPaks}/{order:0000}-{mod}/{file}");

    public DesiredFile Bank(string mod, string name = "Weapons.bank") => Want(mod, name, FileKind.FmodBank, $"{GameFolders.Fmod}/{name}");
    public DesiredFile Voice(string mod, string character, string file, string? content = null) =>
        Want(mod, $"{character}/{file}", FileKind.VoiceOver, $"{GameFolders.VoiceMod}/{character}/{file}", content);
    public DesiredFile WorldGen(string mod, string name = "Map_WorldGen_155543.sav") => Want(mod, name, FileKind.WorldGenSave, $"{GameFolders.SaveGames}/{name}");

    /// <summary>Where this content is by now, anywhere: in the game, the backups, set aside or kept. Empty: it was deleted.</summary>
    public string[] Everywhere(string content) =>
        [.. Directory.EnumerateFiles(Root, "*", SearchOption.AllDirectories).Where(f => new FileInfo(f).Length == Encoding.UTF8.GetByteCount(content) && File.ReadAllText(f) == content)];

    /// <summary>Every folder and file below game, save folder and library, with content.</summary>
    public string Snapshot()
    {
        var lines = new List<string>();
        foreach (var top in new[] { Game, AppData, Library })
        {
            if (!Directory.Exists(top)) continue;
            foreach (var entry in Directory.EnumerateFileSystemEntries(top, "*", SearchOption.AllDirectories))
            {
                var name = Path.GetRelativePath(Root, entry).Replace('\\', '/');
                lines.Add(Directory.Exists(entry) ? $"{name}/" : $"{name} = {File.ReadAllText(entry)}");
            }
        }
        lines.Sort(StringComparer.Ordinal);
        // The folder name of the backups depends on the (random) path of this sandbox.
        return string.Join('\n', lines).Replace(DeploymentEngineFactory.GameId(Game), "GAME");
    }

    /// <summary>
    /// What 1.2.0 leaves behind with "save space": installed paks are the library file itself under a second name (hard link), and the
    /// records and an unfinished journal say so.
    /// </summary>
    /// <param name="only">Name of one mod; null = all paks.</param>
    public void ShareAsBefore(string? only = null)
    {
        var real = new RealFileSystem { Durable = false, RetryLocks = false };
        bool IsPak(string? path) => path?.EndsWith(".pak", StringComparison.OrdinalIgnoreCase) == true;
        bool Share(string source, string path)
        {
            if (!File.Exists(source) || !File.Exists(path) || File.ReadAllText(source) != File.ReadAllText(path)) return false;
            File.Delete(path);
            real.HardLink(source, path);
            return true;
        }
        if (File.Exists(ManifestFileOrNull))
        {
            var records = JsonNode.Parse(File.ReadAllText(ManifestFileOrNull))!;
            foreach (var entry in records["Entries"]!.AsArray().Select(e => e!.AsObject()).Where(e => IsPak((string?)e["RelativePath"]) && (only is null || (string?)e["ModName"] == only)))
            {
                var source = (string)entry["SourcePath"]!;
                if ((bool)entry["Found"]! || !Share(source, G((string)entry["RelativePath"]!))) continue;
                (entry["Linked"], entry["RequestedLink"], entry["MtimeTicks"]) = (true, true, File.GetLastWriteTimeUtc(source).Ticks);
            }
            File.WriteAllText(ManifestFileOrNull, records.ToJsonString());
        }
        var journal = Path.Combine(Path.GetDirectoryName(ManifestFileOrNull)!, "journal.json");
        if (!File.Exists(journal)) return;
        var steps = JsonNode.Parse(File.ReadAllText(journal))!;
        foreach (var op in steps["Ops"]!.AsArray().Select(o => o!.AsObject()).Where(o => (string?)o["Kind"] is "Place" or "Swap" && IsPak((string?)o["From"])))
        {
            var (source, to) = ((string)op["From"]!, (string)op["To"]!);
            op["Link"] = true;
            Share(source, to);
            Share(source, to + ".ronmods-new");
            // A link needs no temporary copy.
            if (File.Exists(to + ".ronmods-tmp")) File.Delete(to + ".ronmods-tmp");
        }
        File.WriteAllText(journal, steps.ToJsonString());
    }

    public bool IsShared(DesiredFile file) => new RealFileSystem().SameFile(file.SourcePath, Install.Resolve(file.Target));

    public bool HasJournal => Directory.Exists(State) && Directory.GetFiles(State, "journal.json", SearchOption.AllDirectories).Length > 0;
    /// <summary>As the manager does it: a mod whose files cannot be taken away stays as it is, and the rest is done.</summary>
    /// <param name="alone">Mods that stay from the start.</param>
    public static async Task<DeploymentResult> ApplyAround(IDeploymentEngine engine, IReadOnlyList<DesiredFile> files, params Guid[] alone)
    {
        var stays = alone.ToHashSet();
        while (true)
        {
            engine.LeaveAlone = new(stays, "note");
            try { return await engine.ApplyAsync([.. files.Where(f => !stays.Contains(f.ModId))], null, Xunit.TestContext.Current.CancellationToken); }
            catch (DeploymentException e) when (e.Taken is { Stuck: not null } taken && stays.Add(taken.ModId)) { }
        }
    }

    public string JournalFile => Path.Combine(Path.GetDirectoryName(ManifestFileOrNull)!, "journal.json");
    public string ManifestFileOrNull => Path.Combine(State, DeploymentEngineFactory.GameId(Game), "manifest.json");
    public string ManifestFile => Directory.GetFiles(State, "manifest.json", SearchOption.AllDirectories).Single();

    public void Dispose()
    {
        try { Directory.Delete(Root, recursive: true); }
        catch (IOException) { }
    }
}
