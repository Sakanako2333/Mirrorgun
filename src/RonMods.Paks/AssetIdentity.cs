using System.Diagnostics.CodeAnalysis;

namespace RonMods.Paks;

/// <summary>Decides which files in paks count as "the same thing" for the user.</summary>
internal static class AssetIdentity
{
    /// <summary>
    /// Returns the part of the path that identifies the asset. A cooked asset is split over several files with the
    /// same name (.uasset or .umap with the header, .uexp with the data, .ubulk/.m.ubulk/.uptnl with bulk data,
    /// .ufont with the font file of a font asset); a mod that replaces one of them replaces the asset.
    /// </summary>
    /// <param name="isHeader">The file is the .uasset or .umap, the name users know the asset by.</param>
    public static ReadOnlySpan<char> KeyOf(ReadOnlySpan<char> path, out bool isHeader)
    {
        isHeader = false;
        var name = path;
        var dot = name.LastIndexOf('.');
        if (dot < 0 || name[dot..].Contains('/')) return name;

        var extension = name[(dot + 1)..];
        if (Is(extension, "uasset") || Is(extension, "umap"))
        {
            isHeader = true;
            return name[..dot];
        }

        if (Is(extension, "ubulk"))
        {
            var stem = name[..dot];
            return stem.Length >= 2 && stem[^2] == '.' && (stem[^1] | 0x20) == 'm' ? stem[..^2] : stem;
        }

        return Is(extension, "uexp") || Is(extension, "uptnl") || Is(extension, "ufont") ? name[..dot] : name;
    }

    /// <summary>
    /// Files that can sit in any number of paks without the game ever opening them, so two mods carrying the same
    /// one do not affect each other:
    /// the cooker's bookkeeping folder &lt;Project&gt;/Metadata (it is never part of a shipped game, it only gets into a
    /// pak when a whole cook folder is packed), and the folder settings files Windows and macOS create on their own.
    /// Files the game does read once for the whole game (AssetRegistry.bin, shader archives, .ini, .uproject) are
    /// NOT ignored: only the copy from the winning pak is used, which is exactly what a conflict is.
    /// </summary>
    public static bool IsIgnored(ReadOnlySpan<char> path)
    {
        var firstSlash = path.IndexOf('/');
        if (firstSlash >= 0 && StartsWith(path[(firstSlash + 1)..], "metadata/")) return true;

        var fileName = path[(path.LastIndexOf('/') + 1)..];
        return Is(fileName, "desktop.ini") || Is(fileName, "thumbs.db") || Is(fileName, ".ds_store");
    }

    private static bool StartsWith(ReadOnlySpan<char> text, string lowerCasePrefix) =>
        text.Length >= lowerCasePrefix.Length && Is(text[..lowerCasePrefix.Length], lowerCasePrefix);

    private static bool Is(ReadOnlySpan<char> text, string lowerCase)
    {
        if (text.Length != lowerCase.Length) return false;
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (c is >= 'A' and <= 'Z') c = (char)(c | 0x20);
            if (c != lowerCase[i]) return false;
        }

        return true;
    }
}

/// <summary>
/// Path equality as the engine sees it when it looks a file up in a pak: ASCII letters match without case,
/// nothing else is folded.
/// </summary>
internal sealed class AssetPathComparer : IEqualityComparer<string>, IAlternateEqualityComparer<ReadOnlySpan<char>, string>
{
    public static readonly AssetPathComparer Instance = new();

    public bool Equals(string? x, string? y) => x is null || y is null ? ReferenceEquals(x, y) : Equals(x.AsSpan(), y);

    public bool Equals(ReadOnlySpan<char> alternate, string other)
    {
        if (alternate.Length != other.Length) return false;
        for (var i = 0; i < alternate.Length; i++)
        {
            var a = alternate[i];
            var b = other[i];
            if (a == b) continue;
            // Same letter in different case differs in bit 0x20 only.
            if ((a ^ b) != 0x20 || (a | 0x20) is < 'a' or > 'z') return false;
        }

        return true;
    }

    // The framework's randomised hash, so crafted names cannot pile up in one bucket. It folds more characters
    // than Equals does, which is allowed: equal strings still get equal hashes.
    public int GetHashCode([DisallowNull] string obj) => string.GetHashCode(obj, StringComparison.OrdinalIgnoreCase);

    public int GetHashCode(ReadOnlySpan<char> alternate) => string.GetHashCode(alternate, StringComparison.OrdinalIgnoreCase);

    public string Create(ReadOnlySpan<char> alternate) => new(alternate);
}
