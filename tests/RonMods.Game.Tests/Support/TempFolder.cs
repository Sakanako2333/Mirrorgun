namespace RonMods.Game.Tests;

/// <summary>A new folder below the system temp folder. Removed afterwards, including parts that a test locked.</summary>
internal sealed class TempFolder : IDisposable
{
    private readonly List<string> _locked = [];

    public TempFolder()
    {
        Root = Path.Combine(Path.GetTempPath(), "ronmods-game-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Root);
    }

    public string Root { get; }

    /// <summary>Creates the folder and returns its path.</summary>
    public string Folder(params string[] parts)
    {
        var path = Path.Combine([Root, .. parts]);
        Directory.CreateDirectory(path);
        return path;
    }

    /// <summary>Creates a small file (and its folder) and returns its path.</summary>
    public static string Touch(string folder, params string[] parts)
    {
        var path = Path.Combine([folder, .. parts]);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, "test");
        return path;
    }

    /// <summary>True where a folder can be made unreadable for the current user by changing its mode.</summary>
    public static bool CanLock => !OperatingSystem.IsWindows() && Environment.UserName != "root";

    /// <summary>Takes away every permission, the closest match to a Windows folder the user has no access to.</summary>
    public void Lock(string path)
    {
        if (OperatingSystem.IsWindows()) return;
        File.SetUnixFileMode(path, UnixFileMode.None);
        _locked.Add(path);
    }

    public void Dispose()
    {
        if (!OperatingSystem.IsWindows())
        {
            // A folder can only be locked before the folders above it, so unlock in the opposite order.
            foreach (var path in Enumerable.Reverse(_locked))
            {
                if (Directory.Exists(path) || File.Exists(path))
                    File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            }
        }

        Directory.Delete(Root, recursive: true);
    }
}
