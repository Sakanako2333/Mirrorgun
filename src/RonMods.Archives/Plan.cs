using RonMods.Contracts;

namespace RonMods.Archives;

/// <param name="Path">Validated relative path with '/'.</param>
/// <param name="Index">Position of the entry in its source (archive order, or index into the file list).</param>
/// <param name="Crc">As the source states it; null when it does not.</param>
internal sealed record PlanItem(string Path, long Size, int Index, uint? Crc = null);

/// <summary>
/// Decides which entries of a source are usable. Listing and extraction both build their plan with this
/// class from the same input, which is what makes the names of a listing valid for the extraction.
/// </summary>
internal sealed class Plan
{
    public const int MaxEntries = 100_000;
    private const int MaxSegmentLength = 255;

    private readonly List<PlanItem> _items = [];
    private readonly List<RejectedEntry> _rejected = [];
    private readonly List<PlanItem> _ignored = [];
    private readonly HashSet<string> _files = new(StringComparer.Ordinal);
    private readonly HashSet<string> _folders = new(StringComparer.Ordinal);

    public IReadOnlyList<PlanItem> Items => _items;
    public IReadOnlyList<RejectedEntry> Rejected => _rejected;
    /// <summary>Left by an operating system. Not part of the listing, but they can be extracted: nothing the player drops is thrown away.</summary>
    public IReadOnlyList<PlanItem> Ignored => _ignored;

    public void Reject(string rawPath, string reason)
    {
        if (!IsJunk(rawPath)) _rejected.Add(new RejectedEntry(rawPath, reason));
    }

    public void Add(string rawPath, long size, int index, uint? crc = null)
    {
        if (IsJunk(rawPath))
        {
            if (size >= 0 && !HasBrokenSurrogate(rawPath) && SafePath.TryNormalize(rawPath, out var junk, out _) && junk.Split('/').All(s => s.Length <= MaxSegmentLength)
                && _files.Add(junk.ToUpperInvariant())) _ignored.Add(new PlanItem(junk, size, index, crc));
            return;
        }
        if (HasBrokenSurrogate(rawPath)) { _rejected.Add(new RejectedEntry(rawPath, Tr("文件名里有无法识别的字符"))); return; }
        if (!SafePath.TryNormalize(rawPath, out var path, out var reason)) { _rejected.Add(new RejectedEntry(rawPath, reason)); return; }
        if (size < 0) { _rejected.Add(new RejectedEntry(rawPath, Tr("声明的文件大小不合法"))); return; }

        var segments = path.Split('/');
        if (segments.Any(s => s.Length > MaxSegmentLength)) { _rejected.Add(new RejectedEntry(rawPath, Trf($"文件名或文件夹名超过 {MaxSegmentLength} 个字符，Windows 无法创建"))); return; }

        // Windows compares names without regard to case, so these would overwrite each other there.
        var key = path.ToUpperInvariant();
        if (_files.Contains(key)) { _rejected.Add(new RejectedEntry(rawPath, Tr("和前面的一个文件同名（Windows 不区分大小写），保留了先出现的那个"))); return; }
        if (_folders.Contains(key)) { _rejected.Add(new RejectedEntry(rawPath, Tr("和前面的一个文件夹同名，无法同时存在"))); return; }
        var parents = new List<string>();
        for (var slash = key.IndexOf('/'); slash >= 0; slash = key.IndexOf('/', slash + 1)) parents.Add(key[..slash]);
        if (parents.Any(_files.Contains)) { _rejected.Add(new RejectedEntry(rawPath, Tr("它所在的文件夹和前面的一个文件同名，无法同时存在"))); return; }

        _files.Add(key);
        _folders.UnionWith(parents);
        _items.Add(new PlanItem(path, size, index, crc));
    }

    public PackageListing ToListing(string sourceName) =>
        new(sourceName, _items.Select(i => new PackageEntry(i.Path, i.Size) { Crc = i.Crc }).ToList(), _rejected.ToList()) { Ignored = _ignored.Select(i => i.Path).ToList() };

    /// <summary>Files that operating systems scatter around and that no mod needs.</summary>
    private static bool IsJunk(string rawPath)
    {
        var segments = rawPath.Split('/', '\\');
        if (segments.Any(s => s.Equals("__MACOSX", StringComparison.OrdinalIgnoreCase))) return true;
        var name = segments[^1];
        return name.StartsWith("._", StringComparison.Ordinal)
            || name.Equals(".DS_Store", StringComparison.OrdinalIgnoreCase)
            || name.Equals("desktop.ini", StringComparison.OrdinalIgnoreCase)
            || name.Equals("Thumbs.db", StringComparison.OrdinalIgnoreCase);
    }

    private static bool HasBrokenSurrogate(string text)
    {
        for (var i = 0; i < text.Length; i++)
        {
            if (char.IsHighSurrogate(text[i]) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1])) { i++; continue; }
            if (char.IsSurrogate(text[i])) return true;
        }
        return false;
    }
}
