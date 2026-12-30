namespace RonMods.App;

/// <summary>
/// A build to try things with is called Mirrorgun-sandbox.exe and works only on the folder "sandbox" beside it: a fake game, with data and a
/// library of its own. Without that folder it does not start. A test build once wrote into the records of a player's real
/// library, and the released version made a mess of them.
/// </summary>
internal static class SandboxStart
{
    public const string ProgramName = "Mirrorgun-sandbox.exe", FolderName = "sandbox", MarkerName = ".ronmods-sandbox";

    /// <summary>What has to be set for this program, or null when it must not start. Empty for every other program.</summary>
    public static IReadOnlyDictionary<string, string>? Variables(string? program)
    {
        if (!string.Equals(Path.GetFileName(program), ProgramName, StringComparison.OrdinalIgnoreCase)) return new Dictionary<string, string>();
        var root = Path.Combine(Path.GetDirectoryName(program)!, FolderName);
        if (!File.Exists(Path.Combine(root, MarkerName))) return null;
        return new Dictionary<string, string>
        {
            ["RONMODS_SANDBOX"] = root,
            ["RONMODS_GAME"] = Path.Combine(root, "SteamLibrary", "steamapps", "common", "Ready Or Not"),
            ["RONMODS_LOCALAPPDATA"] = Path.Combine(root, "LocalAppData", "ReadyOrNot"),
            ["RONMODS_DATA"] = Path.Combine(root, "LocalAppData", "Mirrorgun"),
            ["RONMODS_VORTEXDATA"] = Path.Combine(root, "AppData", "Vortex"),
            ["RONMODS_LIBRARY"] = Path.Combine(root, "ModLibrary"),
        };
    }

    public static bool Prepare(string? program)
    {
        if (Variables(program) is not { } variables) return false;
        foreach (var (name, value) in variables) Environment.SetEnvironmentVariable(name, value);
        return true;
    }
}
