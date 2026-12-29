using RonMods.Contracts;

namespace RonMods.Manager;

public sealed partial class ModManager
{
    /// <summary>More than anybody reads, and a text box gets slow.</summary>
    private const int MaxShownText = 120_000;

    /// <summary>Enough of a file that is not shown to tell a text from data.</summary>
    private const int MaxLookedAt = 1 << 16;

    public async Task<IReadOnlyList<ModDocument>> ReadDocumentsAsync(Guid modId, CancellationToken ct)
    {
        // From the published state and outside the queue: looking at a mod must not wait for an import that runs.
        if (_state?.Mods.FirstOrDefault(r => r.Mod.Id == modId)?.Mod is not { } mod) return [];
        var files = ModDocuments.Of(mod);
        var beyond = ModDocuments.BeyondLimits(mod);
        if (files.Count == 0 && beyond.Count == 0) return [];
        return await Task.Run(async () =>
        {
            var found = new List<ModDocument>();
            var hidden = new List<ModDocument>();
            foreach (var file in files)
            {
                ct.ThrowIfCancellationRequested();
                try
                {
                    if (OwnFile(mod, file) is not { } info) continue;
                    // The player may have edited it, and nothing says how large it is now.
                    if (info.Length > ModDocuments.MaxSize)
                    {
                        hidden.Add(new ModDocument(file.LibraryPath, string.Empty, null) { Limit = DocumentLimit.TooLarge });
                        continue;
                    }
                    var text = DocumentText.Decode(await File.ReadAllBytesAsync(info.FullName, ct).ConfigureAwait(false));
                    if (string.IsNullOrWhiteSpace(text) || text.StartsWith(ModDocuments.OwnGuideTitle, StringComparison.Ordinal) || ModDocuments.IsData(file.LibraryPath, text)) continue;
                    var isLong = text.Length > MaxShownText;
                    if (isLong) text = text[..(char.IsHighSurrogate(text[MaxShownText - 1]) ? MaxShownText - 1 : MaxShownText)];
                    found.Add(new ModDocument(file.LibraryPath, text, ModDocuments.LanguageOf(file.LibraryPath, text), isLong));
                }
                catch (Exception ex) when (ex is not (OperationCanceledException or OutOfMemoryException))
                {
                    // Removed or moved meanwhile, or another program holds it. There is just one document less to show.
                }
            }
            foreach (var (file, limit) in beyond)
            {
                ct.ThrowIfCancellationRequested();
                try
                {
                    if (OwnFile(mod, file) is not { } info || Beginning(info) is not { } text || string.IsNullOrWhiteSpace(text) || text.StartsWith(ModDocuments.OwnGuideTitle, StringComparison.Ordinal)
                        || ModDocuments.IsData(file.LibraryPath, text)) continue;
                    hidden.Add(new ModDocument(file.LibraryPath, string.Empty, null) { Limit = limit });
                }
                catch (Exception ex) when (ex is not (OperationCanceledException or OutOfMemoryException))
                {
                    // As above.
                }
            }
            return (IReadOnlyList<ModDocument>)[.. ModDocuments.Sort(found, Language.IsEnglish ? Language.EnglishCode : Language.Chinese), .. hidden.OrderBy(d => d.Path, StringComparer.OrdinalIgnoreCase)];
        }, ct).ConfigureAwait(false);
    }

    public Task<string?> FindDocumentAsync(Guid modId, string path)
    {
        if (_state?.Mods.FirstOrDefault(r => r.Mod.Id == modId)?.Mod is not { } mod) return Task.FromResult<string?>(null);
        var file = ModDocuments.Of(mod).Concat(ModDocuments.BeyondLimits(mod).Select(f => f.File)).FirstOrDefault(f => f.LibraryPath == path);
        return Task.Run(() =>
        {
            try { return file is null ? null : OwnFile(mod, file)?.FullName; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { return null; }
        });
    }

    /// <summary>Null when it is not there, or when it or a folder on the way to it is a link: that leads out of the library.</summary>
    private FileInfo? OwnFile(ModPackage mod, ModFile file)
    {
        var info = new FileInfo(Path.GetFullPath(store.GetSourcePath(mod, file)));
        if (!info.Exists || info.LinkTarget is not null) return null;
        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(store.LibraryRoot));
        // Where the library itself lies is the player's business.
        for (var folder = info.Directory; folder is not null; folder = folder.Parent)
        {
            if (Path.TrimEndingDirectorySeparator(folder.FullName).Equals(root, StringComparison.OrdinalIgnoreCase)) return info;
            if (folder.LinkTarget is not null) return null;
        }
        return null;
    }

    private static string Beginning(FileInfo file)
    {
        using var stream = file.Open(FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var bytes = new byte[MaxLookedAt];
        var read = stream.ReadAtLeast(bytes, bytes.Length, throwOnEndOfStream: false);
        // Up to a whole line, or half a character at the end would make another encoding of it.
        if (read == bytes.Length && Array.LastIndexOf(bytes, (byte)'\n') is > 0 and var end) read = end;
        return DocumentText.Decode(bytes.AsSpan(0, read));
    }
}
