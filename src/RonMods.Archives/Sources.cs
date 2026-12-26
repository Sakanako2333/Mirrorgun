using System.Text.RegularExpressions;

namespace RonMods.Archives;

internal enum ArchiveKind { Zip, SevenZip, Rar }

/// <param name="Name">File or folder name shown to the user.</param>
internal abstract record Source(string Name);

/// <param name="Volumes">All parts in reading order; one element for an ordinary archive.</param>
/// <param name="Confirmed">The content starts like an archive of this kind. False when only the extension says so.</param>
/// <param name="Problem">Why this archive cannot be read, known from the file names alone.</param>
internal sealed record ArchiveSource(string Name, ArchiveKind Kind, IReadOnlyList<string> Volumes, bool Confirmed, Failure? Problem) : Source(Name)
{
    /// <summary>The file name says it is one part of several, even if only one part was found.</summary>
    public bool IsVolumeSet { get; init; }
}

/// <summary>Files and folders taken as they are.</summary>
internal sealed record LooseSource(string Name, IReadOnlyList<string> Paths) : Source(Name);

/// <summary>Works out what the dropped paths are. Content decides; the extension is only a fallback.</summary>
internal static partial class SourceResolver
{
    // Game files are never sniffed: a .pak or .bank is data whose first bytes mean nothing here.
    private static readonly HashSet<string> GameExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".pak", ".utoc", ".ucas", ".sig", ".bank", ".mp4", ".bk2", ".ogg", ".wav", ".sav",
    };

    [GeneratedRegex(@"^(?<base>.+)\.part(?<n>\d+)\.rar$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex RarPart();

    [GeneratedRegex(@"^(?<base>.+)\.r(?<n>\d\d)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex RarOldPart();

    [GeneratedRegex(@"^(?<base>.+\.(7z|zip))\.(?<n>\d{3})$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex NumberedPart();

    [GeneratedRegex(@"^(?<base>.+)\.z(?<n>\d\d)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ZipSpanPart();

    public static bool CanOpen(string path)
    {
        if (Directory.Exists(path)) return true;
        if (!File.Exists(path)) return false;
        var name = Path.GetFileName(path);
        var extension = Path.GetExtension(name);
        if (GameExtensions.Contains(extension)) return true;
        if (KindByExtension(extension) is not null) return true;
        if (RarOldPart().IsMatch(name) || NumberedPart().IsMatch(name) || ZipSpanPart().IsMatch(name)) return true;
        return Sniff(path) is not null;
    }

    public static Source Resolve(IReadOnlyList<string> paths)
    {
        ArgumentNullException.ThrowIfNull(paths);
        if (paths.Count == 0) throw new ArgumentException("No paths given.", nameof(paths));
        var full = paths.Select(Path.GetFullPath).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (full.Count == 1 && !File.Exists(full[0]) && !Directory.Exists(full[0])) throw Failure.NotFound(full[0]);

        // Several paths are one archive only when they are parts of the same set (part1.rar and part2.rar dropped together).
        ArchiveSource? archive = null;
        foreach (var path in full)
        {
            var candidate = File.Exists(path) ? TryArchive(path) : null;
            if (candidate is null || (archive is not null && !SameFile(candidate.Volumes[0], archive.Volumes[0]))) { archive = null; break; }
            archive ??= candidate;
        }
        return archive is not null ? archive : new LooseSource(NameOf(full[0]), full);
    }

    public static string NameOf(string path) => Path.GetFileName(Path.TrimEndingDirectorySeparator(path)) is { Length: > 0 } name ? name : path;

    private static bool SameFile(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    private static ArchiveSource? TryArchive(string path)
    {
        var name = Path.GetFileName(path);
        var folder = Path.GetDirectoryName(path) ?? string.Empty;
        var extension = Path.GetExtension(name);
        if (GameExtensions.Contains(extension)) return null;

        ArchiveKind? sniffed;
        try { sniffed = Sniff(path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Unreadable right now (still downloading, locked): opening it later produces the proper message.
            return KindByExtension(extension) is { } assumed ? new ArchiveSource(name, assumed, [path], Confirmed: true, null) : null;
        }

        if (RarPart().Match(name) is { Success: true } part && sniffed == ArchiveKind.Rar)
        {
            var siblings = Siblings(folder)
                .Select(f => (File: f, Match: RarPart().Match(Path.GetFileName(f))))
                .Where(s => s.Match.Success && s.Match.Groups["base"].Value.Equals(part.Groups["base"].Value, StringComparison.OrdinalIgnoreCase))
                .Select(s => (s.File, Number: int.TryParse(s.Match.Groups["n"].Value, out var n) ? n : -1))
                .OrderBy(s => s.Number).ToList();
            Failure? problem = null;
            for (var i = 0; i < siblings.Count && problem is null; i++)
            {
                if (siblings[i].Number != i + 1) problem = Failure.MissingVolumes(name, $"{part.Groups["base"].Value}.part{(i + 1).ToString().PadLeft(part.Groups["n"].Length, '0')}.rar");
            }
            return new ArchiveSource(Path.GetFileName(siblings[0].File), ArchiveKind.Rar, siblings.Select(s => s.File).ToList(), true, problem) { IsVolumeSet = true };
        }

        if (RarOldPart().Match(name) is { Success: true } old && sniffed == ArchiveKind.Rar)
        {
            var first = Sibling(folder, old.Groups["base"].Value + ".rar");
            if (first is null) return new ArchiveSource(name, ArchiveKind.Rar, [path], true, Failure.MissingVolumes(name, old.Groups["base"].Value + ".rar"));
            var oldParts = Numbered(folder, old.Groups["base"].Value + ".r", 2, 0, out var oldGap);
            return new ArchiveSource(Path.GetFileName(first), ArchiveKind.Rar, [first, .. oldParts], true, oldGap is null ? null : Failure.MissingVolumes(name, oldGap)) { IsVolumeSet = true };
        }

        if (NumberedPart().Match(name) is { Success: true } numbered)
        {
            var stem = numbered.Groups["base"].Value;
            var parts = Numbered(folder, stem + ".", 3, 1, out var gap);
            if (gap is not null) return new ArchiveSource(name, ArchiveKind.SevenZip, [path], true, Failure.MissingVolumes(name, gap));
            var kind = SameFile(parts[0], path) ? sniffed : Sniff(parts[0]);
            var firstName = Path.GetFileName(parts[0]);
            return kind switch
            {
                ArchiveKind.SevenZip => new ArchiveSource(firstName, ArchiveKind.SevenZip, parts, true, null) { IsVolumeSet = true },
                ArchiveKind.Zip => new ArchiveSource(firstName, ArchiveKind.Zip, parts, true, Failure.SplitZip(firstName)),
                _ => new ArchiveSource(firstName, ArchiveKind.SevenZip, parts, true, Failure.NotAnArchive(firstName)),
            };
        }

        // name.z01, name.z02, ... name.zip: the .zip is the last part and may start in the middle of a file.
        var lastOfSpan = extension.Equals(".zip", StringComparison.OrdinalIgnoreCase) && Sibling(folder, Path.GetFileNameWithoutExtension(name) + ".z01") is not null;
        if ((ZipSpanPart().IsMatch(name) || lastOfSpan) && sniffed is ArchiveKind.Zip or null)
            return new ArchiveSource(name, ArchiveKind.Zip, [path], true, Failure.SplitZip(name));

        switch (sniffed)
        {
            case ArchiveKind.Rar:
                // Old style sets are name.rar, name.r00, name.r01 ...
                var rest = extension.Equals(".rar", StringComparison.OrdinalIgnoreCase) ? Numbered(folder, Path.GetFileNameWithoutExtension(name) + ".r", 2, 0, out _) : [];
                return new ArchiveSource(name, ArchiveKind.Rar, [path, .. rest], true, null) { IsVolumeSet = rest.Count > 0 };
            case ArchiveKind.SevenZip:
                return new ArchiveSource(name, ArchiveKind.SevenZip, [path], true, null);
            case ArchiveKind.Zip:
                return new ArchiveSource(name, ArchiveKind.Zip, [path], true, null);
        }

        return KindByExtension(extension) switch
        {
            // A zip is found from its end, so one with something in front of it is still worth a try.
            ArchiveKind.Zip when new FileInfo(path).Length > 0 => new ArchiveSource(name, ArchiveKind.Zip, [path], Confirmed: false, null),
            { } kind => new ArchiveSource(name, kind, [path], false, Failure.NotAnArchive(name)),
            null => null,
        };
    }

    private static ArchiveKind? KindByExtension(string extension) => extension.ToLowerInvariant() switch
    {
        ".zip" => ArchiveKind.Zip,
        ".7z" => ArchiveKind.SevenZip,
        ".rar" => ArchiveKind.Rar,
        _ => null,
    };

    private static ArchiveKind? Sniff(string path)
    {
        Span<byte> head = stackalloc byte[8];
        int length;
        using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, bufferSize: 0))
        {
            length = stream.ReadAtLeast(head, head.Length, throwOnEndOfStream: false);
        }
        head = head[..length];
        if (head.StartsWith((ReadOnlySpan<byte>)[0x37, 0x7A, 0xBC, 0xAF, 0x27, 0x1C])) return ArchiveKind.SevenZip;
        if (head.StartsWith((ReadOnlySpan<byte>)[0x52, 0x61, 0x72, 0x21, 0x1A, 0x07])) return ArchiveKind.Rar;
        if (head.Length >= 4 && head[0] == 0x50 && head[1] == 0x4B && (head[2], head[3]) is (3, 4) or (5, 6) or (7, 8)) return ArchiveKind.Zip;
        return null;
    }

    private static IEnumerable<string> Siblings(string folder) => Directory.EnumerateFiles(folder);

    private static string? Sibling(string folder, string name) =>
        Siblings(folder).FirstOrDefault(f => Path.GetFileName(f).Equals(name, StringComparison.OrdinalIgnoreCase));

    /// <summary>prefix + 00, 01, ... (or 001, 002, ...) for as long as the next number exists.</summary>
    /// <param name="missing">Name of the first absent part when parts with higher numbers exist.</param>
    private static List<string> Numbered(string folder, string prefix, int digits, int start, out string? missing)
    {
        var byName = Siblings(folder)
            .Where(f => Path.GetFileName(f) is var n && n.Length == prefix.Length + digits && n.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) && n[prefix.Length..].All(char.IsAsciiDigit))
            .GroupBy(f => Path.GetFileName(f), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        var result = new List<string>();
        var next = start;
        for (; byName.TryGetValue(Part(next), out var file); next++) result.Add(file);
        missing = result.Count < byName.Count ? Part(next) : null;
        return result;

        string Part(int n) => prefix + n.ToString().PadLeft(digits, '0');
    }
}
