using System.Text;
using RonMods.Contracts;

namespace RonMods.Game;

/// <summary>Finds out what the dsound.dll beside the game's exe is. Reads that one file, and only when it is small.</summary>
internal static class RonbankLook
{
    private static readonly byte[] Mark = Encoding.ASCII.GetBytes(RonbankPaths.ContentMark);

    /// <param name="path">Full path of <see cref="RonbankPaths.Dll"/> in the game folder.</param>
    /// <param name="isManaged">The engine says that what is there, or was there, is ours.</param>
    public static RonbankFound At(string path, bool isManaged)
    {
        try
        {
            // A folder or a link to nowhere takes the place as well.
            _ = File.GetAttributes(path);
        }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException)
        {
            // Also when it was ours: a virus scanner may have taken it.
            return RonbankFound.None;
        }
        catch (Exception e) when (PathText.IsExpectedError(e))
        {
            return isManaged ? RonbankFound.Managed : RonbankFound.OtherTool;
        }

        if (isManaged) return RonbankFound.Managed;

        try
        {
            return HasMark(path) ? RonbankFound.ByHand : RonbankFound.OtherTool;
        }
        catch (Exception e) when (PathText.IsExpectedError(e))
        {
            return RonbankFound.OtherTool;
        }
    }

    private static bool HasMark(string path)
    {
        // The running game has the file open.
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        if (stream.Length > RonbankPaths.MaxDllSize) return false;
        var content = new byte[stream.Length];
        var read = stream.ReadAtLeast(content, content.Length, throwOnEndOfStream: false);
        return content.AsSpan(0, read).IndexOf(Mark) >= 0;
    }
}
