namespace RonMods.Paks;

/// <summary>What the user is told when a pak cannot be listed. Reading never changes the file.</summary>
internal static class PakMessages
{
    private static string NotChecked => Tr("所以没有检查它和其他 Mod 是否冲突。");

    public static string CannotRead => Tr("无法读取这个文件：它可能正被其他程序占用，或者已经被移动、删除。") + NotChecked;
    public static string NotAPak => Tr("这个文件不是虚幻引擎的 pak，或者文件不完整（缺少结尾部分）。") + NotChecked;
    public static string Damaged => Tr("这个 pak 的文件清单已损坏或不完整，无法读取。游戏加载它时可能报错，建议重新下载这个 Mod。");
    public static string HashMismatch => Tr("这个 pak 的文件清单没有通过校验，文件可能已损坏或下载不完整。游戏加载它时可能报错退出，建议重新下载这个 Mod。");
    public static string Encrypted => Tr("这个 pak 的文件清单是加密的，无法查看它包含哪些文件，") + NotChecked;
    public static string FrozenIndex => Tr("这个 pak 的文件清单使用了一种已被弃用的存储方式，无法查看它包含哪些文件，") + NotChecked;
    public static string NoFileNames => Tr("这个 pak 里没有保存文件名，无法查看它包含哪些文件，") + NotChecked;
    public static string TooLarge => Tr("这个 pak 的文件清单太大，超出了本程序的处理范围，") + NotChecked;

    public static string UnknownVersion(int version) =>
        Trf($"这个 pak 使用了本程序还不认识的格式（版本 {version}），无法查看它包含哪些文件，") + NotChecked;
}
