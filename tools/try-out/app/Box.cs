using System.Globalization;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using RonMods.App;

namespace RonMods.SandboxTool;

/// <param name="Kind">game, save, tool, vortex, or mod for all that can be taken over.</param>
/// <param name="Path">Below the sandbox, with '/'.</param>
internal sealed record Row(string Kind, string Hash, string Path);

/// <summary>The folder "sandbox" beside the program: a made-up game with its saves, a library and the data of Mirrorgun. Nothing outside of it is touched.</summary>
internal sealed class Box(string root)
{
    public const string Game = "SteamLibrary/steamapps/common/Ready Or Not/";
    /// <summary>The one that is held. Also in the steps.</summary>
    public const string HeldPak = Game + "ReadyOrNot/Content/Paks/pakchunk99-Mods_CleanHUD_P.pak";
    private const long Big = 256L << 20;

    public string Root => root;
    public string GameRoot => At(Game);
    private string Marker => Path.Combine(root, SandboxStart.MarkerName);
    // Written last, so half a scene is none.
    private string Note => Path.Combine(root, "scene.txt");
    private string Running => Path.Combine(root, ".running");
    public string At(string path) => Path.Combine(root, path.Replace('/', Path.DirectorySeparatorChar));

    public Preset? Preset
    {
        get
        {
            if (!File.Exists(Marker) || !File.Exists(Note)) return null;
            var key = File.ReadLines(Note).FirstOrDefault();
            return Preset.All.FirstOrDefault(p => p.Key == key);
        }
    }

    public IReadOnlyList<Row> Rows => [.. File.ReadLines(Note).Skip(1).Select(l => l.Split('\t')).Where(p => p.Length == 3).Select(p => new Row(p[0], p[1], p[2]))];

    /// <summary>Mirrorgun keeps this open as long as it runs.</summary>
    public FileStream NoteRunning() => new(Running, FileMode.Create, FileAccess.ReadWrite, FileShare.None);

    public bool IsRunning
    {
        get
        {
            if (!File.Exists(Running)) return false;
            try { new FileStream(Running, FileMode.Open, FileAccess.ReadWrite, FileShare.None).Dispose(); return false; }
            catch (IOException) { return true; }
        }
    }

    /// <summary>Everything from before is gone, then the scene is as new.</summary>
    /// <param name="scenes">See TryOut.Pack: every content once, and an index that says where it goes.</param>
    public void Reset(Preset preset, Stream scenes)
    {
        if (IsRunning) throw new IOException("请先关掉 Mirrorgun，再换场景或重来。");
        if (Directory.Exists(root) && Directory.EnumerateFileSystemEntries(root).Any())
        {
            if (!File.Exists(Marker)) throw new IOException($"{root} 不是沙箱建的文件夹，没有动它。请把沙箱程序放到别的文件夹里再打开。");
            // Only what lies in here, never what a link leads to.
            if (new DirectoryInfo(root).LinkTarget is not null || Links().FirstOrDefault() is { } link && link.Length > 0) throw new IOException($"{root} 里面有指向别处的链接，没有删除。请自己看一下，再把这个文件夹删掉。");
            if (File.Exists(Note)) File.Delete(Note);
            // The mark goes last: when a file cannot be deleted, it is still known what this folder is.
            foreach (var entry in new DirectoryInfo(root).EnumerateFileSystemInfos().Where(e => e.Name != SandboxStart.MarkerName).ToList())
            {
                if (entry is DirectoryInfo folder) folder.Delete(recursive: true);
                else entry.Delete();
            }
        }
        if (preset.BigPaks > 0 && new DriveInfo(Path.GetPathRoot(root)!).AvailableFreeSpace is var free && free < preset.BigPaks * 3.3 * (1L << 30))
            throw new IOException($"空间不够：这个场景要大约 {Math.Ceiling(preset.BigPaks * 3.3)} GB，只剩 {free >> 30} GB。");
        Directory.CreateDirectory(root);
        File.WriteAllText(Marker, "seed=1\nThe made-up game of Mirrorgun-sandbox. Safe to delete.\n");
        var note = new StringBuilder(preset.Key).Append('\n');
        using var zip = new ZipArchive(scenes, ZipArchiveMode.Read);
        using (var index = new StreamReader(zip.GetEntry("index.txt")!.Open()))
            while (index.ReadLine() is { } line)
            {
                if (line.Split('\t') is not [var scene, var kind, var hash, var written, var path] || scene != preset.Scene) continue;
                var target = At(path);
                if (kind == "folder") { Directory.CreateDirectory(target); continue; }
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                using (var from = zip.GetEntry(hash)!.Open())
                using (var to = File.Create(target)) from.CopyTo(to);
                File.SetLastWriteTimeUtc(target, new DateTime(long.Parse(written, CultureInfo.InvariantCulture), DateTimeKind.Utc));
                if (kind != "other") note.Append(CultureInfo.InvariantCulture, $"{kind}\t{hash}\t{path}\n");
            }
        for (var i = 1; i <= preset.BigPaks; i++)
        {
            var path = $"{Game}ReadyOrNot/Content/Paks/pakchunk99-Mods_Big{i:00}_P.pak";
            WriteBig(At(path), i);
            note.Append(CultureInfo.InvariantCulture, $"mod\t{Fingerprint(At(path))}\t{path}\n");
        }
        File.WriteAllText(Note, note.ToString());
    }

    private IEnumerable<string> Links() => new DirectoryInfo(root).EnumerateFileSystemInfos("*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = 0 })
        .Where(e => e.Attributes.HasFlag(FileAttributes.ReparsePoint)).Select(e => e.FullName);

    private static void WriteBig(string path, int number)
    {
        var block = new byte[16 << 20];
        new Random(number).NextBytes(block);
        using var stream = File.Create(path);
        for (var i = 0; i < 64; i++)
        {
            BitConverter.TryWriteBytes(block, number * 1000 + i);
            stream.Write(block);
        }
    }

    /// <summary>The SHA-256. For a very big file only of its length and its first part, which is different in each of them.</summary>
    public static string Fingerprint(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        if (stream.Length < Big) return Convert.ToHexString(SHA256.HashData(stream));
        var start = new byte[1 << 20];
        stream.ReadExactly(start);
        return $"{stream.Length}-{Convert.ToHexString(SHA256.HashData(start))}";
    }

    public FileStream HoldPak(Hold how) => new(At(HeldPak), FileMode.Open, FileAccess.Read, how == Hold.CannotBeRead ? FileShare.None : FileShare.Read);

    private IEnumerable<string> VortexRecords => Directory.Exists(GameRoot) ? Directory.EnumerateFiles(GameRoot, "vortex.deployment*.json", SearchOption.AllDirectories) : [];
    public bool HasVortex => VortexRecords.Any();

    /// <summary>As Purge in Vortex does it: the files in its record go, and then the record.</summary>
    public void PurgeVortex()
    {
        foreach (var record in VortexRecords.ToList())
        {
            var folder = Path.GetDirectoryName(record)!;
            using (var json = JsonDocument.Parse(File.ReadAllText(record)))
                foreach (var file in json.RootElement.GetProperty("files").EnumerateArray())
                {
                    var path = Path.GetFullPath(Path.Combine(folder, file.GetProperty("target").GetString()!, file.GetProperty("relPath").GetString()!));
                    if (!path.StartsWith(folder + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) throw new IOException($"记录指向了别处：{path}");
                    File.Delete(path);
                }
            File.Delete(record);
        }
    }
}
