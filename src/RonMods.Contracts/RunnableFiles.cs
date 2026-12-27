namespace RonMods.Contracts;

/// <summary>
/// Files that Windows runs, installs or follows when somebody opens them. Never among the shaders of a mod. Everything else may be:
/// an effect can include or load files with any ending, and does not work without them.
/// </summary>
public static class RunnableFiles
{
    private static readonly HashSet<string> Extensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".exe", ".dll", ".com", ".scr", ".pif", ".cpl", ".sys", ".drv", ".ocx", ".asi", ".addon", ".addon32", ".addon64",
        ".bat", ".cmd", ".ps1", ".ps1xml", ".psm1", ".psd1", ".vbs", ".vbe", ".vb", ".js", ".jse", ".mjs", ".ws", ".wsf", ".wsc", ".wsh", ".sct", ".hta", ".chm", ".hlp",
        ".msi", ".msp", ".mst", ".msix", ".msixbundle", ".appx", ".appxbundle", ".appinstaller", ".application", ".appref-ms", ".gadget", ".msc", ".settingcontent-ms",
        ".reg", ".inf", ".scf", ".lnk", ".url", ".website", ".library-ms", ".search-ms", ".jar", ".jnlp", ".py", ".pyw", ".pyz", ".pyc", ".rb", ".pl", ".sh", ".lua", ".ahk", ".au3",
        ".iso", ".img", ".vhd", ".vhdx",
    };

    /// <param name="path">A name or a path. Windows ignores dots and spaces at the end.</param>
    public static bool Is(string path) => Extensions.Contains(Path.GetExtension(path.TrimEnd('.', ' ')));
}
