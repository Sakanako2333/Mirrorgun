using System.Buffers;

namespace RonMods.Paks;

/// <summary>
/// Turns "mount point + name inside the pak" into the path the engine would look the file up by, written relative
/// to the game root. The engine addresses everything from Binaries/Win64, so a usable path starts with exactly
/// three "..": "../../../ReadyOrNot/Content/X.uasset" becomes "ReadyOrNot/Content/X.uasset". The same asset gets
/// the same result whether the pak is mounted at "../../../" or deep inside the content folder.
/// </summary>
internal static class PakPath
{
    /// <summary>Levels between the executable's folder and the game root.</summary>
    private const int RootDepth = 3;

    /// <summary>
    /// Resolves separators, ".", ".." and doubled slashes, then removes the three leading ".." that lead to the
    /// game root. Any other number of leading ".." is kept: the engine would never find such a file under a
    /// normal path, so it must not look the same as a correctly mounted one.
    /// </summary>
    public static string Normalize(ReadOnlySpan<char> raw)
    {
        char[]? rented = null;
        Span<char> buffer = raw.Length <= 512 ? stackalloc char[512] : (rented = ArrayPool<char>.Shared.Rent(raw.Length));
        try
        {
            var length = 0;
            var ups = 0;
            var position = 0;
            while (position < raw.Length)
            {
                var end = raw[position..].IndexOfAny('/', '\\');
                end = end < 0 ? raw.Length : position + end;
                var segment = raw[position..end];
                position = end + 1;

                if (segment.IsEmpty || segment is ".") continue;
                if (segment is "..")
                {
                    if (length == 0)
                    {
                        ups++;
                    }
                    else
                    {
                        var parent = buffer[..length].LastIndexOf('/');
                        length = parent < 0 ? 0 : parent;
                    }

                    continue;
                }

                if (length > 0) buffer[length++] = '/';
                segment.CopyTo(buffer[length..]);
                length += segment.Length;
            }

            if (ups >= RootDepth) ups -= RootDepth;
            if (ups == 0) return new string(buffer[..length]);

            var result = new System.Text.StringBuilder(ups * 3 + length);
            for (var i = 0; i < ups; i++) result.Append(i == ups - 1 && length == 0 ? ".." : "../");
            result.Append(buffer[..length]);
            return result.ToString();
        }
        finally
        {
            if (rented is not null) ArrayPool<char>.Shared.Return(rented);
        }
    }

    /// <summary>Normalised folder ending in '/', or empty for the game root. Clean names can simply be appended.</summary>
    public static string NormalizeFolder(ReadOnlySpan<char> raw)
    {
        var folder = Normalize(raw);
        return folder.Length == 0 ? folder : folder + "/";
    }

    /// <summary>True when appending the name to a normalised folder needs no further work.</summary>
    public static bool IsClean(ReadOnlySpan<char> name)
    {
        if (name.IsEmpty) return false;
        var segmentStart = 0;
        for (var i = 0; i <= name.Length; i++)
        {
            if (i == name.Length || name[i] == '/')
            {
                var segmentLength = i - segmentStart;
                if (segmentLength == 0) return false;
                if (name[segmentStart] == '.' && (segmentLength == 1 || (segmentLength == 2 && name[segmentStart + 1] == '.'))) return false;
                segmentStart = i + 1;
            }
            else if (name[i] == '\\')
            {
                return false;
            }
        }

        return true;
    }
}
