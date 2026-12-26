using RonMods.Contracts;

namespace RonMods.Paks;

/// <summary>
/// The two things Unreal Engine derives from a pak's path when it mounts the paks it finds at startup
/// (FPakPlatformFile::MountAllPakFiles, GetPakOrderFromPakFilePath and Mount). Sources and open questions:
/// docs/pak优先级.md.
/// </summary>
internal static class UnrealPakOrder
{
    private const string ProjectName = "ReadyOrNot";
    private const string ProjectMainPakPrefix = GameFolders.Paks + "/" + ProjectName + "-";
    private const string ProjectContent = ProjectName + "/Content/";
    private const string EngineContent = "Engine/Content/";
    private const string ProjectSaved = ProjectName + "/Saved/";
    private const string PatchSuffix = "_P.pak";

    /// <summary>The path as the engine holds it, minus the constant "../../../" in front.</summary>
    public static string EnginePath(string gameRelativePath) => gameRelativePath.Replace('\\', '/').TrimStart('/');

    /// <summary>
    /// The read order a pak gets: a small number for the folder it is in, plus 100 for every patch level. A higher
    /// read order always wins. The arithmetic is the engine's unsigned 32-bit arithmetic, overflow included.
    /// </summary>
    public static uint ReadOrder(string enginePath)
    {
        uint order = FolderOrder(enginePath);
        if (!EndsWithIgnoreAsciiCase(enginePath, PatchSuffix)) return order;

        uint patchLevel = 1;
        var numberEnd = enginePath.LastIndexOf('_');
        // The engine looks for the previous '_' in the whole path, folders included, and starts one character
        // further left than the '_' of "_P".
        if (numberEnd >= 2)
        {
            var numberStart = enginePath.LastIndexOf('_', numberEnd - 2);
            if (numberStart >= 0)
            {
                var number = enginePath.AsSpan(numberStart + 1, numberEnd - numberStart - 1);
                if (IsNumeric(number))
                {
                    var parsed = ParseInt(number);
                    if (parsed >= 1) patchLevel = (uint)parsed + 1;
                }
            }
        }

        return unchecked(order + 100u * patchLevel);
    }

    /// <summary>
    /// FString ordering: ASCII letters compare without case, everything else by UTF-16 code unit. Found paks are
    /// sorted with it in descending order before mounting, so among paks with the same read order the one with the
    /// GREATER path is mounted first, stays in front and wins.
    /// </summary>
    public static int ComparePaths(ReadOnlySpan<char> left, ReadOnlySpan<char> right)
    {
        var common = Math.Min(left.Length, right.Length);
        for (var i = 0; i < common; i++)
        {
            var a = left[i];
            var b = right[i];
            if (a == b) continue;
            if (a < 128 && b < 128)
            {
                var difference = ToLowerAscii(a) - ToLowerAscii(b);
                if (difference != 0) return difference;
            }
            else
            {
                return a - b;
            }
        }

        return left.Length - right.Length;
    }

    private static uint FolderOrder(string enginePath)
    {
        if (StartsWithIgnoreAsciiCase(enginePath, ProjectMainPakPrefix)) return 4;
        if (StartsWithIgnoreAsciiCase(enginePath, ProjectContent)) return 3;
        if (StartsWithIgnoreAsciiCase(enginePath, EngineContent)) return 2;
        if (StartsWithIgnoreAsciiCase(enginePath, ProjectSaved)) return 1;
        return 0;
    }

    /// <summary>FString::IsNumeric: optional sign, digits, at most one dot.</summary>
    private static bool IsNumeric(ReadOnlySpan<char> text)
    {
        if (text.IsEmpty) return false;
        if (text[0] is '-' or '+') text = text[1..];
        var seenDot = false;
        foreach (var c in text)
        {
            if (c == '.')
            {
                if (seenDot) return false;
                seenDot = true;
            }
            else if (!char.IsAsciiDigit(c))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>C atoi as the Windows runtime does it: stops at the first non-digit and saturates on overflow.</summary>
    private static int ParseInt(ReadOnlySpan<char> text)
    {
        var negative = false;
        if (text.Length > 0 && text[0] is '-' or '+')
        {
            negative = text[0] == '-';
            text = text[1..];
        }

        long value = 0;
        foreach (var c in text)
        {
            if (!char.IsAsciiDigit(c)) break;
            value = value * 10 + (c - '0');
            if (value > int.MaxValue) return negative ? int.MinValue : int.MaxValue;
        }

        return (int)(negative ? -value : value);
    }

    private static bool StartsWithIgnoreAsciiCase(string text, string prefix) =>
        text.Length >= prefix.Length && EqualsIgnoreAsciiCase(text.AsSpan(0, prefix.Length), prefix);

    private static bool EndsWithIgnoreAsciiCase(string text, string suffix) =>
        text.Length >= suffix.Length && EqualsIgnoreAsciiCase(text.AsSpan(text.Length - suffix.Length), suffix);

    private static bool EqualsIgnoreAsciiCase(ReadOnlySpan<char> left, ReadOnlySpan<char> right)
    {
        if (left.Length != right.Length) return false;
        for (var i = 0; i < left.Length; i++)
        {
            if (left[i] != right[i] && (left[i] >= 128 || right[i] >= 128 || ToLowerAscii(left[i]) != ToLowerAscii(right[i]))) return false;
        }

        return true;
    }

    private static char ToLowerAscii(char c) => c is >= 'A' and <= 'Z' ? (char)(c + 32) : c;
}
