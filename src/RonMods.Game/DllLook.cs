using System.Text;
using RonMods.Contracts;

namespace RonMods.Game;

/// <summary>What the dll in one place beside the game's exe is. The place of ronbank and that of ReShade are used by other tools too.</summary>
internal enum DllFound
{
    None,
    /// <summary>The engine says it is ours.</summary>
    Managed,
    /// <summary>Has the text that is looked for, and is not ours.</summary>
    Marked,
    /// <summary>Something else, or not readable.</summary>
    Other,
}

/// <summary>Reads one dll in the game folder, and only when it is small enough to be the one that is looked for.</summary>
internal static class DllLook
{
    /// <param name="path">Full path in the game folder.</param>
    /// <param name="isManaged">The engine says that what is there, or was there, is ours.</param>
    /// <param name="mark">ASCII text inside every build of it.</param>
    public static DllFound At(string path, bool isManaged, string mark, long maxSize)
    {
        try
        {
            // A folder or a link to nowhere takes the place as well.
            _ = File.GetAttributes(path);
        }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException)
        {
            // Also when it was ours: a virus scanner may have taken it.
            return DllFound.None;
        }
        catch (Exception e) when (PathText.IsExpectedError(e))
        {
            return isManaged ? DllFound.Managed : DllFound.Other;
        }

        if (isManaged) return DllFound.Managed;

        try
        {
            return HasMark(path, mark, maxSize) ? DllFound.Marked : DllFound.Other;
        }
        catch (Exception e) when (PathText.IsExpectedError(e))
        {
            return DllFound.Other;
        }
    }

    private static bool HasMark(string path, string mark, long maxSize)
    {
        // The running game has the file open.
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        if (stream.Length > maxSize) return false;
        var content = new byte[stream.Length];
        var read = stream.ReadAtLeast(content, content.Length, throwOnEndOfStream: false);
        return content.AsSpan(0, read).IndexOf(Encoding.ASCII.GetBytes(mark)) >= 0;
    }
}

internal static class RonbankLook
{
    public static RonbankFound At(string path, bool isManaged) => DllLook.At(path, isManaged, RonbankPaths.ContentMark, RonbankPaths.MaxDllSize) switch
    {
        DllFound.None => RonbankFound.None,
        DllFound.Managed => RonbankFound.Managed,
        DllFound.Marked => RonbankFound.ByHand,
        _ => RonbankFound.OtherTool,
    };
}

internal static class ReShadeLook
{
    /// <summary>More than that is a collection of everything; the names only serve a hint.</summary>
    private const int MaxFiles = 20_000;

    /// <summary>ReShade works under each of these names. The names are those of Windows, so another tool there takes nothing from us but dxgi.dll.</summary>
    private static readonly string[] OtherNames = ["d3d11.dll", "d3d12.dll"];

    /// <param name="full">Full path of a path in the game folder.</param>
    public static ReShadeFound At(Func<string, string> full, bool isManaged)
    {
        DllFound Look(string path, bool managed) => DllLook.At(full(path), managed, ReShadePaths.ContentMark, ReShadePaths.MaxDllSize);

        var place = Look(ReShadePaths.Dll, isManaged);
        if (place == DllFound.Managed) return ReShadeFound.Managed;
        if (place == DllFound.Marked || OtherNames.Any(name => Look(GameFolders.Binaries + "/" + name, false) == DllFound.Marked)) return ReShadeFound.ByHand;
        return place == DllFound.None ? ReShadeFound.None : ReShadeFound.OtherTool;
    }

    private static readonly string[] ShaderEndings = [".fx", ".addonfx", ".fxh", ".h", ".hlsl", ".hlsli"];

    /// <summary>Names of the effects, and of what they include, in the game's shader folder that are not ours.</summary>
    /// <param name="isManaged">Takes a path in the game folder.</param>
    public static IReadOnlySet<string> ForeignShaders(string folder, Func<string, bool> isManaged)
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (!Directory.Exists(folder)) return names;
        foreach (var file in FolderScan.Run(folder, MaxFiles).Files)
            if (ShaderEndings.Any(e => file.Name.EndsWith(e, StringComparison.OrdinalIgnoreCase))
                && !isManaged(ReShadePaths.ShaderRoot + "/" + file.RelativePath)) names.Add(file.Name);
        return names;
    }
}
