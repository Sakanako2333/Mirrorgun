namespace RonMods.App;

/// <summary>Keeps the last unexpected error in DataRoot/crash.txt, so that a player can pass it on.</summary>
internal static class CrashLog
{
    public static void Write(string folder, object error)
    {
        try
        {
            Directory.CreateDirectory(folder);
            // The text may contain paths below the user's profile; the user name in them is nobody's business.
            var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            var text = error.ToString() ?? string.Empty;
            if (home.Length > 0) text = text.Replace(home, "%USERPROFILE%", StringComparison.OrdinalIgnoreCase);
            File.WriteAllText(Path.Combine(folder, "crash.txt"), $"{DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss}  {typeof(CrashLog).Assembly.GetName().Version}\n{text}\n");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}
