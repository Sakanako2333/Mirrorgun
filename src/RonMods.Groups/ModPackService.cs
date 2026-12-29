using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using RonMods.Contracts;

namespace RonMods.Groups;

/// <summary>Reads and writes *.ronpack, and writes single mods as ordinary zips. The layouts are described in PackFormat.cs and ZipLayout.cs.</summary>
public sealed class ModPackService : IModPackService
{
    private const int BufferSize = 1 << 20;
    private const long SpareSpace = 16L << 20;

    /// <summary>Written instead of the real time of a file, which is nobody's business.</summary>
    private static readonly DateTimeOffset EntryTime = new(2000, 1, 1, 0, 0, 0, TimeSpan.Zero);

    private readonly Func<string, long?> _freeSpace;

    public ModPackService() : this(FreeSpace) { }

    internal ModPackService(Func<string, long?> freeSpace) => _freeSpace = freeSpace;

    public bool IsPack(string path) => File.Exists(path)
        // By name alone as well, so that a damaged pack is reported as such and not as an unknown archive.
        && (string.Equals(Path.GetExtension(path), ".ronpack", StringComparison.OrdinalIgnoreCase) || PackReader.HasPackManifest(path));

    // Task.Run: opening, hashing and the zip directory are synchronous work that must not run on the window's thread.
    public Task ExportAsync(string groupName, IReadOnlyList<ModPackage> modsInOrder, Func<ModPackage, ModFile, string> sourcePath, string? gameBuildId,
        string destination, IProgress<OperationProgress>? progress, CancellationToken ct, bool withNotes = false) =>
        // Taken off here, so that nothing further on can write them by mistake.
        Task.Run(() => ExportCoreAsync(groupName, withNotes ? modsInOrder : [.. modsInOrder.Select(m => m with { Notes = null })], sourcePath, gameBuildId, Path.GetFullPath(destination), progress, ct), ct);

    public Task ExportZipAsync(ModPackage mod, string? language, Func<ModFile, string> sourcePath, string destination, IProgress<OperationProgress>? progress, CancellationToken ct) =>
        Task.Run(() => ExportZipCoreAsync(mod, language, sourcePath, Path.GetFullPath(destination), progress, ct), ct);

    public Task ExportWholeAsync(ModPackage mod, IReadOnlyList<(ModFile File, string Source)> files, string destination, IProgress<OperationProgress>? progress, CancellationToken ct) =>
        Task.Run(async () =>
        {
            if (files.Count == 0) throw new ArchiveException(Trf($"“{mod.Name}”里没有可以导出的文件，所以没有生成文件。"));
            await WriteZipAsync(Path.GetFullPath(destination), files.Sum(f => f.File.Size), 0, progress, async (zip, meter) =>
            {
                meter.Message = Trf($"正在导出“{mod.Name}”");
                foreach (var (file, source) in files) await AddFileAsync(zip, file.LibraryPath, mod, file, source, meter, ct).ConfigureAwait(false);
            }, ct).ConfigureAwait(false);
        }, ct);

    public Task<PackContents> ReadAsync(string packPath, CancellationToken ct) => Task.Run(async () =>
    {
        using var pack = await PackReader.OpenAsync(packPath, ct).ConfigureAwait(false);
        return pack.Contents;
    }, ct);

    public Task ExtractModAsync(string packPath, int modIndex, string destination, IProgress<OperationProgress>? progress, CancellationToken ct) =>
        Task.Run(() => ExtractCoreAsync(packPath, modIndex, Path.GetFullPath(destination), progress, ct), ct);

    private async Task ExportCoreAsync(string groupName, IReadOnlyList<ModPackage> mods, Func<ModPackage, ModFile, string> sourcePath, string? gameBuildId,
        string destination, IProgress<OperationProgress>? progress, CancellationToken ct)
    {
        if (mods.Count == 0) throw new ArchiveException(Tr("这个分组里没有 Mod，没有导出任何内容。请先把 Mod 加入分组。"));
        var files = mods.Select(m => FilesOf(m, f => sourcePath(m, f))).ToArray();
        for (var i = 0; i < mods.Count; i++)
        {
            if (mods[i].Ue4ss is { NeedsReimport: true })
                throw new ArchiveException(Trf($"“{mods[i].Name}”是用旧版管理器导入的，它的脚本部分不在 Mod 库里，导出后别人用不了，所以没有导出任何内容。请先重新导入这个 Mod，或把它移出分组。"));
            if (!files[i].Any(f => PackFormat.IsPackable(f.Kind)))
                throw new ArchiveException(Trf($"“{mods[i].Name}”里没有可以导出的文件，没有导出任何内容。请先把它移出分组。"));
        }

        var manifest = NewManifest(groupName, mods, files, gameBuildId, sourcePath);
        PackContents contents;
        try { contents = PackFormat.Validate(manifest); }
        catch (PackRuleException e) { throw new ArchiveException(Trf($"这个分组不能导出，没有生成文件。原因：{e.Message}。请先把有问题的 Mod 移出分组。"), e); }
        var manifestBytes = JsonSerializer.SerializeToUtf8Bytes(manifest, PackFormat.Json);
        if (manifestBytes.Length > PackFormat.MaxManifestSize) throw new ArchiveException(Tr("这个分组的文件太多，不能导出，没有生成文件。请分成几个小一些的分组。"));

        await WriteZipAsync(destination, contents.TotalSize, manifestBytes.Length, progress, async (zip, meter) =>
        {
            await WriteSmallAsync(zip, PackFormat.ManifestEntry, manifestBytes, ct).ConfigureAwait(false);
            var hashes = new List<List<string?>?>();
            for (var i = 0; i < mods.Count; i++)
            {
                meter.Message = Trf($"正在导出“{contents.Mods[i].Name}”");
                var modHashes = new List<string?>();
                foreach (var file in files[i])
                    modHashes.Add(await AddFileAsync(zip, PackFormat.EntryName(i, file.LibraryPath), mods[i], file, sourcePath(mods[i], file), meter, ct).ConfigureAwait(false));
                hashes.Add(modHashes);
            }
            await WriteSmallAsync(zip, PackFormat.HashesEntry, JsonSerializer.SerializeToUtf8Bytes(new HashesDto(hashes), PackFormat.Json), ct).ConfigureAwait(false);
        }, ct).ConfigureAwait(false);
    }

    private async Task ExportZipCoreAsync(ModPackage mod, string? language, Func<ModFile, string> sourcePath, string destination, IProgress<OperationProgress>? progress, CancellationToken ct)
    {
        if (mod.Ue4ss is { NeedsReimport: true })
            throw new ArchiveException(Trf($"“{mod.Name}”是用旧版管理器导入的，它的脚本部分不在 Mod 库里，导出后别人用不了，所以没有生成文件。请先重新导入这个 Mod。"));
        var all = FilesOf(mod, sourcePath);
        var languages = all.Select(f => f.Language?.Language).OfType<string>().Distinct(StringComparer.Ordinal).ToArray();
        if (languages.Length > 0)
        {
            if (language is null && languages.Length > 1)
                throw new ArchiveException(Trf($"“{mod.Name}”有几种语言，一个 zip 里只能放一种，所以没有生成文件。请先选一种语言，再导出。"));
            language ??= languages[0];
            if (!languages.Contains(language, StringComparer.Ordinal))
                throw new ArchiveException(Trf($"“{mod.Name}”里没有这种语言：{ModLanguage.DisplayName(language)}。没有生成文件，请换一种语言再导出。"));
        }
        var files = all.Where(f => f.Language is null || f.Language.Language == language).Where(f => f.Target is not null || !ZipLayout.IsOwnGuide(f, sourcePath(f))).ToArray();
        if (!files.Any(f => PackFormat.IsPackable(f.Kind)))
            throw new ArchiveException(Trf($"“{mod.Name}”里没有可以导出的文件，所以没有生成文件。"));

        // The rules for a pack also make sure that nothing leaves the folder of its kind and no two files get one place.
        PackContents contents;
        try { contents = PackFormat.Validate(NewManifest(mod.Name, [mod], [files], null)); }
        catch (PackRuleException e) { throw new ArchiveException(Trf($"“{mod.Name}”不能导出，没有生成文件。原因：{e.Message}。请重新导入这个 Mod 再试。"), e); }

        var shown = contents.Mods[0];
        // The files in the zip are laid out for a new UE4SS, so its settings are as well.
        var settings = Ue4ssSettings.Of(mod, Ue4ssLayout.New) is { } own && File.Exists(sourcePath(own)) ? await File.ReadAllBytesAsync(sourcePath(own), ct).ConfigureAwait(false) : null;
        // Whoever gets the zip is asked too, so it must not look as if the author had said the place.
        if (mod.WaitsForPlace) files = [.. files.Select(f => f.AskedPlace is null ? f : f with { Target = null })];
        var guide = ZipLayout.Guide(shown.Name, shown.Version, mod.Source.IsPatch is true, languages.Length > 1 ? language : null, files, settings is not null);
        var names = ZipLayout.EntryNames(files);
        await WriteZipAsync(destination, contents.TotalSize, guide.Length, progress, async (zip, meter) =>
        {
            meter.Message = Trf($"正在导出“{shown.Name}”");
            await WriteSmallAsync(zip, ZipLayout.GuideName, guide, ct).ConfigureAwait(false);
            if (settings is not null) await WriteSmallAsync(zip, Ue4ssSettings.Target(Ue4ssLayout.New).RelativePath, settings, ct).ConfigureAwait(false);
            for (var i = 0; i < files.Length; i++)
                await AddFileAsync(zip, names[i], mod, files[i], sourcePath(files[i]), meter, ct).ConfigureAwait(false);
        }, ct).ConfigureAwait(false);
    }

    /// <summary>What of a mod is handed on: the installable files, then the documents. A dll without a place comes along, with the place there is to ask about.</summary>
    private static ModFile[] FilesOf(ModPackage mod, Func<ModFile, string> sourcePath) => FilesOfPlaced(mod.WaitsForPlace ? mod.WithDlls(true) : mod, sourcePath);

    private static ModFile[] FilesOfPlaced(ModPackage mod, Func<ModFile, string> sourcePath) =>
        [.. mod.InstallFiles.Where(f => PackFormat.IsPackable(f.Kind)), .. mod.Files.Where(f => PackFormat.IsPackableDocument(f) && (f.Selected || !IsPictureOrPdf(f)) && IsIntact(f, sourcePath(f)))];

    /// <summary>The library has everything that was in the archive. Pictures and PDFs, which nobody uses there, would only make the file bigger.</summary>
    private static bool IsPictureOrPdf(ModFile file) => Path.GetExtension(file.LibraryPath).ToLowerInvariant() is ".pdf" or ".png" or ".jpg" or ".jpeg" or ".gif" or ".webp" or ".bmp";

    private static ManifestDto NewManifest(string groupName, IReadOnlyList<ModPackage> mods, IReadOnlyList<ModFile[]> files, string? gameBuildId, Func<ModPackage, ModFile, string>? settingsPath = null)
    {
        return new(PackFormat.FormatName, PackFormat.VersionFor(mods, files.SelectMany(f => f)), groupName, gameBuildId, DateTimeOffset.UtcNow,
            [.. mods.Select((m, i) => (ModDto?)new ModDto(m.Name, m.Version, m.Notes, PackFormat.ToDto(m.Source),
                [.. files[i].Select(f => (FileDto?)new FileDto(f.LibraryPath, f.Kind.ToString(), f.Target?.Root.ToString(), f.Target?.RelativePath, f.Size, f.Language?.Language, f.Language?.Group, m.WaitsForPlace && f.AskedPlace is not null ? f.KindUnplaced.ToString() : null))],
                PackFormat.RefusedOf(m).Select(f => (RefusedDto?)new RefusedDto(f.LibraryPath, f.Size, f.Refused!.Reason.ToString(), f.Refused.OnlyAPart)).ToList() is { Count: > 0 } refused ? refused : null,
                settingsPath is null ? null : SettingsOf(m, f => settingsPath(m, f)) is { Count: > 0 } settings ? settings : null,
                PatchedIn(m) is { Main: { } main, Others.Count: 0 } ? main : null,
                m.IsMapProject ? m.Files.First(f => f.LibraryPath.EndsWith(".uproject", StringComparison.OrdinalIgnoreCase)).LibraryPath : null,
                PatchedIn(m) is { Others: { Count: > 0 } others } said ? said.Main is { } first ? [first, .. others] : others : null,
                // When none of them comes along, "only these" would mean none at all.
                m.Source.PatchOfOnly && mods.Any(o => m.Source.SaidPatchOf.Contains(o.Id)) ? true : null,
                PatchedIn(m) is { Main: not null, Others.Count: > 0 } ? true : null))]);

        // Places in the pack; mods that do not come along are left out.
        (int? Main, List<int> Others) PatchedIn(ModPackage mod) =>
            (mods.Index().Where(o => o.Item.Id == mod.Source.PatchOf).Select(o => (int?)o.Index).FirstOrDefault(),
                [.. mods.Index().Where(o => o.Item.Id != mod.Source.PatchOf && mod.Source.AlsoPatchOf.Contains(o.Item.Id)).Select(o => o.Index)]);
    }

    /// <summary>What the mod has for UE4SS. As it is in the library now, and without a word when it is gone: the mod works without it too.</summary>
    private static List<SettingsDto?> SettingsOf(ModPackage mod, Func<ModFile, string> sourcePath) =>
        [.. Ue4ssSettings.InUse(mod).Where(f => new FileInfo(sourcePath(f)) is { Exists: true, Length: <= PackFormat.MaxDocumentSize })
            .Select(f => new SettingsDto(f.LibraryPath, f.SettingsFor.ToString(), File.ReadAllBytes(sourcePath(f))))];

    /// <summary>Writes beside the destination first, so that a failed or cancelled export leaves nothing and an existing file as it was.</summary>
    /// <param name="total">Bytes of the mod files, for the progress.</param>
    /// <param name="extra">Bytes of what we add ourselves.</param>
    private async Task WriteZipAsync(string destination, long total, long extra, IProgress<OperationProgress>? progress, Func<ZipArchive, Meter, Task> write, CancellationToken ct)
    {
        var temporary = $"{destination}.{Guid.NewGuid():N}.tmp";
        try
        {
            EnsureSpace(Path.GetDirectoryName(destination)!, total + extra, Tr("没有生成文件"));
            await using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 1 << 16, FileOptions.Asynchronous))
            {
                await using (var zip = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true))
                    await write(zip, new Meter(progress, total)).ConfigureAwait(false);
                output.Flush(flushToDisk: true);
            }
            ct.ThrowIfCancellationRequested();
            File.Move(temporary, destination, overwrite: true);
        }
        catch (Exception e)
        {
            TryDeleteFile(temporary);
            if (e is IOException or UnauthorizedAccessException)
                throw new ArchiveException(Trf($"导出没有完成，没有生成文件，Mod 库没有改动。请检查目标位置能否写入、磁盘空间是否足够。（{e.Message}）"), e);
            throw;
        }
    }

    /// <summary>A lost or edited readme is left out; it is no reason to refuse the export.</summary>
    private static bool IsIntact(ModFile file, string source) => new FileInfo(source) is { Exists: true } info && info.Length == file.Size;

    private static async Task<string> AddFileAsync(ZipArchive zip, string entry, ModPackage mod, ModFile file, string source, Meter meter, CancellationToken ct)
    {
        if (!File.Exists(source)) throw new ArchiveException(Trf($"“{mod.Name}”的文件 {file.LibraryPath} 在 Mod 库里找不到，导出已取消，没有生成文件。请重新导入这个 Mod。"));
        await using var input = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read, 0, FileOptions.Asynchronous | FileOptions.SequentialScan);
        await using var output = NewEntry(zip, entry).Open();
        var (hash, size) = await CopyAsync(input, output, file.Size, meter, ct).ConfigureAwait(false);
        // The library copy is not what was imported, so it must not be handed on.
        if (size != file.Size) throw new ArchiveException(Trf($"“{mod.Name}”的文件 {file.LibraryPath} 大小与导入时不一致，可能已损坏。导出已取消，没有生成文件。请重新导入这个 Mod。"));
        // Known for script files: the player may have edited one in the library, and the other person must get what the author made.
        if (file.Sha256 is { } known && !string.Equals(hash, known, StringComparison.OrdinalIgnoreCase))
            throw new ArchiveException(Trf($"“{mod.Name}”的文件 {file.LibraryPath} 和导入时不一样，可能被改过。导出已取消，没有生成文件。请重新导入这个 Mod。"));
        return hash;
    }

    private async Task ExtractCoreAsync(string packPath, int modIndex, string destination, IProgress<OperationProgress>? progress, CancellationToken ct)
    {
        using var pack = await PackReader.OpenAsync(packPath, ct).ConfigureAwait(false);
        if (modIndex < 0 || modIndex >= pack.Contents.Mods.Count) throw new ArgumentOutOfRangeException(nameof(modIndex));
        var mod = pack.Contents.Mods[modIndex];

        var existed = Directory.Exists(destination);
        if (File.Exists(destination) || (existed && Directory.EnumerateFileSystemEntries(destination).Any()))
            throw new ArchiveException(Tr("用来解压的文件夹不是空的，为避免覆盖已有文件，没有解压任何内容。"));

        try
        {
            var total = mod.Files.Sum(f => f.Size);
            EnsureSpace(destination, total, Tr("没有解压任何内容"));
            Directory.CreateDirectory(destination);
            var meter = new Meter(progress, total) { Message = Trf($"正在解压“{mod.Name}”") };
            for (var i = 0; i < mod.Files.Count; i++)
            {
                var file = mod.Files[i];
                var path = Path.Combine(destination, file.LibraryPath.Replace('/', Path.DirectorySeparatorChar));
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                await using var input = pack.Entry(modIndex, i).Open();
                await using var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 0, FileOptions.Asynchronous);
                var (hash, size) = await CopyAsync(input, output, file.Size, meter, ct).ConfigureAwait(false);
                if (size != file.Size || !string.Equals(hash, pack.Hash(modIndex, i), StringComparison.OrdinalIgnoreCase))
                    throw new ArchiveException(Trf($"“{mod.Name}”的文件 {file.LibraryPath} 已损坏，没有导入这个 Mod，解压出的文件已清理。请重新获取分组文件。"));
            }
            foreach (var settings in mod.Settings)
            {
                var path = Path.Combine(destination, settings.Path.Replace('/', Path.DirectorySeparatorChar));
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                await File.WriteAllBytesAsync(path, settings.Content, ct).ConfigureAwait(false);
            }
            ct.ThrowIfCancellationRequested();
        }
        catch (Exception e)
        {
            CleanUp(destination, keepFolder: existed);
            throw e switch
            {
                InvalidDataException => new ArchiveException(Trf($"“{mod.Name}”的内容已损坏，没有导入这个 Mod，解压出的文件已清理。请重新获取分组文件。"), e),
                IOException or UnauthorizedAccessException => new ArchiveException(Trf($"解压“{mod.Name}”时读写文件失败，没有导入这个 Mod，解压出的文件已清理。请检查磁盘空间是否足够。（{e.Message}）"), e),
                OperationCanceledException => new OperationCanceledException(e.Message, e, ct),
                ArchiveException known => new ArchiveException(known.Message, known),
                _ => new ArchiveException(Trf($"解压“{mod.Name}”时出错，没有导入这个 Mod。（{e.Message}）"), e),
            };
        }
    }

    /// <summary>Stops as soon as there is more data than expected; the returned size then differs from it.</summary>
    private static async Task<(string Hash, long Size)> CopyAsync(Stream input, Stream output, long expected, Meter meter, CancellationToken ct)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[(int)Math.Clamp(expected + 1, 1, BufferSize)];
        long size = 0;
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            var read = await input.ReadAsync(buffer, ct).ConfigureAwait(false);
            if (read == 0) break;
            size += read;
            if (size > expected) return ("", size);
            hash.AppendData(buffer, 0, read);
            await output.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
            meter.Add(read);
        }
        meter.Report();
        return (Convert.ToHexStringLower(hash.GetHashAndReset()), size);
    }

    private static ZipArchiveEntry NewEntry(ZipArchive zip, string name)
    {
        var entry = zip.CreateEntry(name, CompressionLevel.NoCompression);
        entry.LastWriteTime = EntryTime;
        return entry;
    }

    private static async Task WriteSmallAsync(ZipArchive zip, string name, byte[] content, CancellationToken ct)
    {
        await using var stream = NewEntry(zip, name).Open();
        await stream.WriteAsync(content, ct).ConfigureAwait(false);
    }

    private void EnsureSpace(string folder, long needed, string outcome)
    {
        if (_freeSpace(folder) is { } free && free - SpareSpace < needed)
            throw new ArchiveException(Trf($"磁盘空间不足，{outcome}。需要约 {Megabytes(needed + SpareSpace)} MB，现在只剩 {Megabytes(free)} MB。请清理空间或换一个位置。"));
    }

    private static long Megabytes(long bytes) => (bytes + (1 << 20) - 1) >> 20;

    /// <summary>Null when the system does not tell, for example for a network folder.</summary>
    private static long? FreeSpace(string folder)
    {
        try
        {
            var existing = folder;
            while (!Directory.Exists(existing))
                if (Path.GetDirectoryName(existing) is { } parent) existing = parent;
                else return null;
            return new DriveInfo(existing).AvailableFreeSpace;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return null;
        }
    }

    private static void CleanUp(string folder, bool keepFolder)
    {
        try
        {
            if (!Directory.Exists(folder)) return;
            Directory.Delete(folder, recursive: true);
            if (keepFolder) Directory.CreateDirectory(folder);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    private static void TryDeleteFile(string path)
    {
        try { File.Delete(path); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>Reports at most every 8 MB: a report per block would flood the window.</summary>
    private sealed class Meter(IProgress<OperationProgress>? progress, long total)
    {
        private const long Step = 8L << 20;
        private long _done, _reported;

        public string Message { get; set; } = "";

        public void Add(int bytes)
        {
            _done += bytes;
            if (_done - _reported >= Step) Report();
        }

        public void Report()
        {
            if (_done == _reported && _done != 0) return;
            _reported = _done;
            progress?.Report(new OperationProgress(Message, _done, total));
        }
    }
}
