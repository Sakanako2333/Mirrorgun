using System.Buffers.Binary;
using System.IO.Compression;
using System.Security.Cryptography;
using RonMods.Contracts;

namespace RonMods.Nexus;

/// <summary>
/// Gets ReShade out of its installer. The installer is a program with a zip attached to its end; nothing of it is run. The one
/// release this program knows is downloaded with <see cref="ReleaseDownload"/>.
/// </summary>
public sealed class ReShadeSetup : IReShadeSetup
{
    // The installer has 4 MB. Bigger files are something else and are not read.
    private const long MaxSetupSize = 64L << 20;
    private const int EndRecordSize = 22;
    private readonly ReleaseDownload _download;
    private readonly string _dllSha256;
    private readonly ReleaseDownload _standard;
    private readonly IReadOnlyList<ReShadeStandardFile> _standardFiles;
    private readonly Func<ReleaseFile, ReleaseDownload> _open;

    public ReShadeSetup(Func<GitHubMirrorOptions>? mirrorOptions = null)
    {
        (_open, _standard, _standardFiles) = (f => new(f, mirrorOptions), new(Standard, mirrorOptions), ReShadePaths.StandardFiles);
        var release = ReShadePaths.KnownReleases[0];
        _download = new(Release(release.SetupSha256));
        _dllSha256 = release.DllSha256;
    }

    internal ReShadeSetup(HttpMessageHandler handler, string besideProgram, string setupSha256, string dllSha256, TimeSpan silence,
        IReadOnlyList<ReShadeStandardFile>? standard = null, Func<GitHubMirrorOptions>? mirrorOptions = null, IReadOnlyList<string>? mirrors = null)
    {
        (_open, _standard, _standardFiles) = (f => new(f, handler, besideProgram, silence, mirrorOptions, mirrors), new(Standard, handler, besideProgram, silence, mirrorOptions, mirrors), standard ?? ReShadePaths.StandardFiles);
        _download = new(Release(setupSha256), handler, besideProgram, silence);
        _dllSha256 = dllSha256;
    }

    private static ReleaseFile Release(string sha256) =>
        new("ReShade", "reshade.me", ReShadePaths.DownloadName, ReShadePaths.DownloadUrl, sha256, MaxSetupSize) { IsInstaller = true };

    // 58 KB. GitHub packs it when it is asked for, so only the files in it have a fixed hash.
    private static ReleaseFile Standard => new(Tr("ReShade 的公共着色器"), "GitHub", "reshade-shaders.zip", ReShadePaths.StandardUrl, null, 4L << 20) { IsPart = true };

    public async Task<string> FetchStandardAsync(string folder, IProgress<OperationProgress>? progress, CancellationToken ct)
    {
        var result = Path.Combine(folder, "standard");
        await TakeOut(_standard, folder, result, _standardFiles.Select(f => new ReShadePackageFile(f.Path, f.Path, f.Size, f.Sha256)), progress, ct).ConfigureAwait(false);
        return result;
    }

    public async Task<string> FetchPackageAsync(ReShadePackage package, string folder, IProgress<OperationProgress>? progress, CancellationToken ct)
    {
        var result = Path.Combine(folder, package.Id);
        // The authors' archives also have pictures and sources that are of no use here.
        await TakeOut(_open(new(package.Name, "GitHub", package.Id + ".zip", package.Url, null, Math.Max(4L << 20, package.Download * 2)) { IsPart = true }), folder, result, package.Files, progress, ct).ConfigureAwait(false);
        return result;
    }

    private static async Task TakeOut(ReleaseDownload download, string folder, string result, IEnumerable<ReShadePackageFile> files, IProgress<OperationProgress>? progress, CancellationToken ct)
    {
        var expected = files.ToArray();
        // Verify every extracted file's size and SHA-256 inside the fallback loop so a poisoned or HTML-200
        // response from one mirror is discarded and transparently retried on the next route.
        var archive = await download.FetchAsync(folder, progress, ct, async (candidate, stop) =>
        {
            var staging = Path.Combine(folder, $".extract-{Guid.NewGuid():N}");
            try
            {
                Directory.CreateDirectory(staging);
                using var zip = ZipFile.OpenRead(candidate);
                // Everything is in one folder named after the commit.
                var entries = zip.Entries.Where(e => e.FullName.Contains('/')).GroupBy(e => e.FullName[(e.FullName.IndexOf('/') + 1)..], StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
                foreach (var file in expected)
                {
                    if (entries.GetValueOrDefault(file.Source) is not { } entry || entry.Length != file.Size) return false;
                    var content = new byte[file.Size];
                    await using (var data = entry.Open()) await data.ReadExactlyAsync(content, stop).ConfigureAwait(false);
                    if (Convert.ToHexStringLower(SHA256.HashData(content)) != file.Sha256) return false;
                    var target = Path.Combine(staging, SafePath.Normalize(file.Path).Replace('/', Path.DirectorySeparatorChar));
                    Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                    await File.WriteAllBytesAsync(target, content, stop).ConfigureAwait(false);
                }
                if (Directory.Exists(result)) Directory.Delete(result, recursive: true);
                Directory.Move(staging, result);
                return true;
            }
            catch (Exception e) when (e is InvalidDataException or EndOfStreamException or NotSupportedException)
            {
                return false;
            }
            finally
            {
                if (Directory.Exists(staging))
                    try { Directory.Delete(staging, recursive: true); }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            }
        }).ConfigureAwait(false);
        try { File.Delete(archive); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    public async Task<string> FetchAsync(string folder, IProgress<OperationProgress>? progress, CancellationToken ct)
    {
        var setup = await _download.FetchAsync(folder, progress, ct).ConfigureAwait(false);
        if (ReadDll(setup) is not { } dll || Convert.ToHexStringLower(SHA256.HashData(dll)) != _dllSha256) throw _download.NotTheRightFile();
        return Pack(dll, setup, folder);
    }

    public string? Unpack(string setup, string folder) => ReadDll(setup) is { } dll ? Pack(dll, setup, folder) : null;

    private static string Pack(byte[] dll, string setup, string folder)
    {
        Directory.CreateDirectory(folder);
        var target = Path.Combine(folder, Path.GetFileNameWithoutExtension(setup) + ".zip");
        using var zip = new ZipArchive(new FileStream(target, FileMode.Create, FileAccess.Write, FileShare.None), ZipArchiveMode.Create);
        using var entry = zip.CreateEntry(ReShadePaths.DllInSetup, CompressionLevel.Fastest).Open();
        entry.Write(dll);
        return target;
    }

    /// <summary>Null when this is not an installer of ReShade. Problems with reading the file itself are thrown.</summary>
    private static byte[]? ReadDll(string setup)
    {
        byte[] content;
        using (var file = new FileStream(setup, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete))
        {
            if (file.Length is < EndRecordSize or > MaxSetupSize) return null;
            content = new byte[file.Length];
            file.ReadExactly(content);
        }
        // A program in front makes all places in the zip wrong, unless whoever attached it corrected them.
        return ReadDll(content, 0, content.Length) ?? (FindZip(content) is var (start, length) ? ReadDll(content, start, length) : null);
    }

    private static byte[]? ReadDll(byte[] content, int start, int length)
    {
        try
        {
            using var zip = new ZipArchive(new MemoryStream(content, start, length, writable: false), ZipArchiveMode.Read);
            if (zip.Entries.FirstOrDefault(e => e.FullName.Equals(ReShadePaths.DllInSetup, StringComparison.OrdinalIgnoreCase)) is not { Length: > 0 and <= ReShadePaths.MaxDllSize } entry) return null;
            var dll = new byte[entry.Length];
            using var data = entry.Open();
            data.ReadExactly(dll);
            return dll;
        }
        catch (Exception e) when (e is InvalidDataException or IOException or NotSupportedException or ArgumentException) { return null; }
    }

    /// <summary>From the zip's last record, which says how long the list of files is and how far from the zip's start. A signature may follow it.</summary>
    private static (int Start, int Length)? FindZip(byte[] content)
    {
        for (var end = content.AsSpan().LastIndexOf("PK\x05\x06"u8); end >= 0; end = content.AsSpan(0, end).LastIndexOf("PK\x05\x06"u8))
        {
            if (end + EndRecordSize > content.Length) continue;
            long size = BinaryPrimitives.ReadUInt32LittleEndian(content.AsSpan(end + 12)), offset = BinaryPrimitives.ReadUInt32LittleEndian(content.AsSpan(end + 16));
            var list = end - size;
            if (list - offset < 0 || size < 4 || !content.AsSpan((int)list, 4).SequenceEqual("PK\x01\x02"u8)) continue;
            var start = (int)(list - offset);
            return (start, end + EndRecordSize - start);
        }
        return null;
    }
}
