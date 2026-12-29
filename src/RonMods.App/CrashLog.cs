namespace RonMods.App;

/// <summary>Keeps the last unexpected error in DataRoot/crash.txt, so that a player can pass it on.</summary>
internal static class CrashLog
{
    public const string FileName = "crash.txt";

    public static void Write(string folder, object error)
    {
        try
        {
            Directory.CreateDirectory(folder);
            // The player passes it on like the log.
            var text = ActivityLog.Hide(error.ToString() ?? string.Empty);
            File.WriteAllText(Path.Combine(folder, FileName), $"{DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss}  {typeof(CrashLog).Assembly.GetName().Version}\n{text}\n");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}
