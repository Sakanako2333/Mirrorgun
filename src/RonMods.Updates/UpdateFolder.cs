using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using RonMods.Contracts;

namespace RonMods.Updates;

/// <summary>
/// &lt;DataRoot&gt;/update: waiting/ holds the next version (Mirrorgun.exe, update.json, update.json.sig), incoming-*/ one that is
/// not checked yet, memory.json what happened. waiting/ is only ever made by renaming, so it is complete. Up to 0.6.0 it
/// was called ready/, and that program installs what lies there without asking; so the name must not be used again.
/// found/ has the description of a newer version that nobody downloaded yet.
/// </summary>
internal sealed class UpdateFolder(string root, string publicKey)
{
    public const string ProgramName = "Mirrorgun.exe";
    private string Ready => Path.Combine(root, "waiting");
    private string OldReady => Path.Combine(root, "ready");
    /// <summary>Of this window alone: a second one may be downloading as well.</summary>
    public string Incoming { get; } = Path.Combine(root, $"incoming-{Guid.NewGuid():N}");
    public string ReadyProgram => Path.Combine(Ready, ProgramName);
    private string Found => Path.Combine(root, "found");
    private string MemoryFile => Path.Combine(root, "memory.json");

    public UpdateMemory Memory
    {
        get
        {
            try { return JsonSerializer.Deserialize(File.ReadAllBytes(MemoryFile), ReleaseJson.Default.UpdateMemory) ?? new(null, null, false, null); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { return new(null, null, false, null); }
        }
        set
        {
            try
            {
                Directory.CreateDirectory(root);
                File.WriteAllBytes(MemoryFile + ".tmp", JsonSerializer.SerializeToUtf8Bytes(value, ReleaseJson.Default.UpdateMemory));
                File.Move(MemoryFile + ".tmp", MemoryFile, overwrite: true);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* asked again next time */ }
        }
    }

    /// <summary>The version that waits, checked again completely: it has been lying on the disk where anybody could change it.</summary>
    public ReleaseInfo? ReadReady() => Read(Ready);

    /// <summary>What 0.6.0 installed just now; only good for telling what is new.</summary>
    public ReleaseInfo? ReadOldReady() => Read(OldReady);

    private ReleaseInfo? Read(string folder)
    {
        try
        {
            var program = Path.Combine(folder, ProgramName);
            if (!File.Exists(program)) return null;
            var info = ReleaseInfo.Read(File.ReadAllBytes(Path.Combine(folder, ReleaseInfo.FileName)), File.ReadAllBytes(Path.Combine(folder, ReleaseInfo.SignatureName)), publicKey);
            return info is not null && IsProgram(program, info) ? info : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    public ReleaseInfo? ReadFound()
    {
        try
        {
            return File.Exists(Path.Combine(Found, ReleaseInfo.FileName))
                ? ReleaseInfo.Read(File.ReadAllBytes(Path.Combine(Found, ReleaseInfo.FileName)), File.ReadAllBytes(Path.Combine(Found, ReleaseInfo.SignatureName)), publicKey) : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>Half written it does not match its signature, which counts as nothing found.</summary>
    public void WriteFound((byte[] Json, byte[] Signature)? files)
    {
        Clear(Found);
        if (files is not { } found) return;
        try
        {
            Directory.CreateDirectory(Found);
            File.WriteAllBytes(Path.Combine(Found, ReleaseInfo.FileName), found.Json);
            File.WriteAllBytes(Path.Combine(Found, ReleaseInfo.SignatureName), found.Signature);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* found again with the next check */ }
    }

    public static bool IsProgram(string path, ReleaseInfo info)
    {
        using var stream = File.OpenRead(path);
        return stream.Length == info.Size && Convert.ToHexStringLower(SHA256.HashData(stream)) == info.Sha256.ToLowerInvariant();
    }

    /// <summary>What a package says about itself, when the author signed it.</summary>
    public ReleaseInfo? ReadPackage(string zip)
    {
        try
        {
            using var archive = ZipFile.OpenRead(zip);
            return Small(archive, ReleaseInfo.FileName) is { } json && Small(archive, ReleaseInfo.SignatureName) is { } signature ? ReleaseInfo.Read(json, signature, publicKey) : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or NotSupportedException) { return null; }
    }

    private static ZipArchiveEntry? Entry(ZipArchive archive, string name) => archive.Entries.FirstOrDefault(e => e.FullName == "Mirrorgun/" + name);

    private static byte[]? Small(ZipArchive archive, string name)
    {
        if (Entry(archive, name) is not { Length: > 0 and <= ReleaseInfo.MaxBytes } entry) return null;
        using var from = entry.Open();
        // Bound actual decompressed bytes regardless of the untrusted ZIP header length (zip-bomb defense).
        var buffer = new byte[ReleaseInfo.MaxBytes + 1];
        var length = from.ReadAtLeast(buffer, buffer.Length, throwOnEndOfStream: false);
        return length > ReleaseInfo.MaxBytes ? null : buffer[..length];
    }

    /// <summary>Takes the program out of the package and makes it the one that waits. False when it is not what the author published.</summary>
    public bool Take(string zip, ReleaseInfo info, CancellationToken ct)
    {
        var folder = Path.Combine(Incoming, "unpacked");
        Clear(folder);
        Directory.CreateDirectory(folder);
        using (var archive = ZipFile.OpenRead(zip))
        {
            if (Entry(archive, ProgramName) is not { } program || program.Length != info.Size) return false;
            foreach (var name in new[] { ReleaseInfo.FileName, ReleaseInfo.SignatureName })
                File.WriteAllBytes(Path.Combine(folder, name), Small(archive, name) ?? []);
            using var from = program.Open();
            using var to = File.Create(Path.Combine(folder, ProgramName));
            var buffer = new byte[1 << 16];
            long done = 0;
            for (int read; (read = from.Read(buffer)) > 0;)
            {
                ct.ThrowIfCancellationRequested();
                if ((done += read) > info.Size) return false;
                to.Write(buffer, 0, read);
            }
            to.Flush(flushToDisk: true);
        }
        // The package has its own copy of what was read; it has to be the same release.
        if (ReleaseInfo.Read(File.ReadAllBytes(Path.Combine(folder, ReleaseInfo.FileName)), File.ReadAllBytes(Path.Combine(folder, ReleaseInfo.SignatureName)), publicKey) is not { } inside
            || inside.Sha256 != info.Sha256 || inside.Version != info.Version || !IsProgram(Path.Combine(folder, ProgramName), info)) return false;
        Clear(Ready);
        Directory.Move(folder, Ready);
        Clear(Incoming);
        return true;
    }

    public void ClearReady() => Clear(Ready);
    public void ClearOldReady() => Clear(OldReady);
    public void ClearIncoming() => Clear(Incoming);

    /// <summary>Left by a window that was killed. One that is still in use is younger.</summary>
    public void ClearAbandoned()
    {
        try
        {
            foreach (var folder in Directory.Exists(root) ? Directory.GetDirectories(root, "incoming*") : [])
                if (Directory.GetLastWriteTimeUtc(folder) < DateTime.UtcNow.AddDays(-1)) Clear(folder);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* next time */ }
    }

    private static void Clear(string folder)
    {
        try { if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* overwritten or refused later */ }
    }
}
