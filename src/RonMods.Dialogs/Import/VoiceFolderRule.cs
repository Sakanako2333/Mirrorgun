using RonMods.Contracts;

namespace RonMods.Dialogs.Import;

/// <summary>Decides whether a typed text can be the character folder below VO_MOD.</summary>
internal static class VoiceFolderRule
{
    /// <returns>Null when <paramref name="folder"/> is usable; otherwise what is wrong, for the player.</returns>
    public static string? Check(string? text, IReadOnlyList<string> suggestions, out string folder)
    {
        folder = string.Empty;
        var name = (text ?? string.Empty).Trim();
        if (name.Length == 0) return Tr("请填写角色文件夹的名称。");
        if (name.Contains('/') || name.Contains('\\')) return Tr("只能填一个文件夹的名称，不能带 / 或 \\。");
        if (name is "." or "..") return Tr("文件夹名称不能是 . 或 ..。");
        if (name.Any(c => c < 32 || "<>:\"|?*".Contains(c))) return Tr("文件夹名称不能包含这些字符：< > : \" | ? *");
        if (name.EndsWith('.')) return Tr("文件夹名称不能以点结尾。");

        // SafePath has the last word; what is left after the checks above are names Windows reserves (CON, NUL, COM1 ...).
        if (!SafePath.TryNormalize(name, out var normalized, out _) || !string.Equals(normalized, name, StringComparison.Ordinal))
            return Trf($"“{name}”不能用作文件夹名称，Windows 不允许这个名称。");

        // Same folder, different capitals: keep the spelling the game uses.
        folder = suggestions.FirstOrDefault(s => string.Equals(s, name, StringComparison.OrdinalIgnoreCase)) ?? name;
        return null;
    }
}
