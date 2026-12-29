namespace RonMods.Contracts;

public enum BundledScriptState
{
    /// <summary>Another content than the one that comes with UE4SS: the author changed it.</summary>
    Changed,
    /// <summary>Another content too, but it lies beside a UE4SS nobody knows, so it may just as well be the one of that build.</summary>
    Unclear,
}

/// <summary>
/// Scripts that come with UE4SS (Keybinds, UEHelpers, ...) in the archive of a mod. All script mods share them, so no mod may bring its own; what
/// is said here is which of them the author had changed. An archive with an ordinary UE4SS in it has them all, and about those nothing is said.
/// </summary>
public static class BundledScripts
{
    private const int MaxNames = 4;

    // Size and CRC-32 as they were in the downloads of 15 to 94 mods, beside the UE4SS.dll of 4.0.0 or 3.0.1.
    private static readonly HashSet<(string Place, long Size, uint Crc)> Official = [.. new (string, long, uint)[]
    {
        ("ActorDumperMod/Scripts/main.lua", 613, 0x4991dea0),
        ("BPML_GenericFunctions/Scripts/main.lua", 2950, 0xac1de4c7),
        ("BPML_GenericFunctions/Scripts/main.lua", 2948, 0x3462e00d),
        ("BPModLoaderMod/Scripts/main.lua", 11256, 0x16f32c40),
        ("BPModLoaderMod/Scripts/main.lua", 10363, 0x977d5f69),
        ("CheatManagerEnablerMod/Scripts/main.lua", 1439, 0x8ecaabf5),
        ("CheatManagerEnablerMod/Scripts/main.lua", 1219, 0x63af2d12),
        ("ConsoleCommandsMod/Scripts/dump_object.lua", 13093, 0x3356bbe3),
        ("ConsoleCommandsMod/Scripts/main.lua", 297, 0x4ae5f74d),
        ("ConsoleCommandsMod/Scripts/main.lua", 270, 0x1148a44a),
        ("ConsoleCommandsMod/Scripts/set.lua", 2056, 0x7f7cbf3a),
        ("ConsoleCommandsMod/Scripts/summon_unloaded_assets.lua", 489, 0x2032bf5b),
        ("ConsoleEnablerMod/Scripts/main.lua", 4596, 0xcfadf830),
        ("ConsoleEnablerMod/Scripts/main.lua", 2069, 0x93d058a5),
        ("jsbLuaProfilerMod/Scripts/main.lua", 579, 0x9f966d7a),
        ("Keybinds/Scripts/main.lua", 4190, 0x7c3717dd),
        ("Keybinds/Scripts/main.lua", 4025, 0xa62b0881),
        ("LineTraceMod/Scripts/main.lua", 2721, 0xc13786bc),
        ("LineTraceMod/Scripts/main.lua", 2537, 0xb1230f4b),
        ("shared/jsbProfiler/jsbProfi.lua", 14548, 0x4169e2eb),
        ("shared/jsbProfiler/jsbProfi.lua", 14548, 0xfc49dcee),
        ("shared/UEHelpers/UEHelpers.lua", 10237, 0x6b6460c3),
        ("shared/UEHelpers/UEHelpers.lua", 4084, 0x158235fd),
        ("SplitScreenMod/Scripts/main.lua", 4380, 0x53cc6f36),
        ("SplitScreenMod/Scripts/main.lua", 4164, 0x977a1e39),
    }.Select(f => (f.Item1.ToLowerInvariant(), f.Item2, f.Item3))];

    /// <summary>"Keybinds/Scripts/main.lua" for a file of one of these scripts, below Mods in either layout. Null for every other file, and for what UE4SS writes there itself.</summary>
    public static string? PlaceOf(InstallTarget target)
    {
        if (!Ue4ssPaths.Fits(FileKind.Ue4ssCore, target) || !target.RelativePath.EndsWith(".lua", StringComparison.OrdinalIgnoreCase)) return null;
        var root = Ue4ssPaths.ModsRoot(Ue4ssLayout.New) + "/";
        var path = Ue4ssPaths.ToLayout(target, Ue4ssLayout.New).RelativePath;
        if (!path.StartsWith(root, StringComparison.OrdinalIgnoreCase)) return null;
        var place = path[root.Length..];
        return place.Equals("shared/Types.lua", StringComparison.OrdinalIgnoreCase) ? null : place;
    }

    public static bool IsOfficial(string place, long size, uint crc) => Official.Contains((place.ToLowerInvariant(), size, crc));

    public static uint Crc32(ReadOnlySpan<byte> data)
    {
        var crc = uint.MaxValue;
        foreach (var b in data)
        {
            crc ^= b;
            for (var i = 0; i < 8; i++) crc = (crc >> 1) ^ (0xEDB88320 & (0u - (crc & 1)));
        }
        return ~crc;
    }

    /// <summary>The words about it, in the import window and in the details; null when there is nothing to say.</summary>
    /// <param name="scripts">Paths in the archive.</param>
    public static string? Describe(IEnumerable<(string Path, BundledScriptState? State)> scripts)
    {
        var all = scripts.Where(s => s.State is not null).ToList();
        var changed = all.Where(s => s.State == BundledScriptState.Changed).Select(s => Shown(s.Path)).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase).ToList();
        if (changed.Count > 0)
        {
            var names = string.Join(Tr("、"), changed.Take(MaxNames)) + (changed.Count > MaxNames ? Trf($" 等 {changed.Count} 个文件") : string.Empty);
            return Trf($"这个 mod 带了改过的 UE4SS 自带脚本：{names}。这些脚本所有脚本 mod 共用，所以没有装它带的，用的还是 UE4SS 原来的。mod 靠它们实现的功能可能没有效果；需要的话请按作者的说明手动安装。");
        }
        return all.Count == 0 ? null : Tr("压缩包里 UE4SS 自带的脚本和官方的不完全一样，分不清是作者改过，还是另一个版本的 UE4SS。这些脚本所有脚本 mod 共用，所以没有装它带的，用的还是 UE4SS 原来的。");
    }

    /// <summary>From the Mods folder on.</summary>
    private static string Shown(string path)
    {
        var at = path.LastIndexOf("/Mods/", StringComparison.OrdinalIgnoreCase);
        return at >= 0 ? path[(at + 6)..] : path;
    }
}
