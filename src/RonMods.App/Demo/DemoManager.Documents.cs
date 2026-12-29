using RonMods.Contracts;

namespace RonMods.App.Demo;

public sealed partial class DemoManager
{
    public Task<IReadOnlyList<ModDocument>> ReadDocumentsAsync(Guid modId, CancellationToken ct)
    {
        if (!_mods.TryGetValue(modId, out var mod)) return Task.FromResult<IReadOnlyList<ModDocument>>([]);
        var found = ModDocuments.Of(mod).Select(f => (Path: f.LibraryPath, Text: TextOf(f.LibraryPath)));
        return Task.FromResult(ModDocuments.Sort(found.Select(f => new ModDocument(f.Path, f.Text, ModDocuments.LanguageOf(f.Path, f.Text))), Language.IsEnglish ? Language.EnglishCode : Language.Chinese));
    }

    public Task<string?> FindDocumentAsync(Guid modId, string path) => Task.FromResult(_mods.ContainsKey(modId) ? path : null);

    private static string TextOf(string path) => path switch
    {
        "CHANGELOG.md" => "# Changelog\n\n## 1.0.1\n- Fixed a door in the basement that could not be opened\n- Suspects no longer spawn inside the woodpile\n\n## 1.0.0\n- First release",
        "README_EN.txt" or "README.md" => """
            ==============================
             FOREST HOUSE
            ==============================

            A small house in the woods, for one to five players.

            INSTALLATION
            1. Copy the pak to ReadyOrNot\Content\Paks\~mods
            2. Copy the .sav file to %LOCALAPPDATA%\ReadyOrNot\Saved\SaveGames
            If you skip the second step, the map takes several minutes to load the first time.

            HOW TO PLAY
            Open the map with the "Modded" filter of the mission table. All the players need this mod.

            KNOWN PROBLEMS
            - The generator in the garden has no sound.
            - The officers may stop at the fence. Order them to fall in and they will find the gate.
            """,
        _ => string.Join('\n',
            "==============================",
            " Forest House 林间别墅", // zh only
            "==============================",
            "",
            "树林里的一栋小别墅，1 到 5 人都能玩。", // zh only
            "",
            "【安装】", // zh only
            @"1. 把 pak 放进 ReadyOrNot\Content\Paks\~mods", // zh only
            @"2. 把 .sav 文件放进 %LOCALAPPDATA%\ReadyOrNot\Saved\SaveGames", // zh only
            "不放第二个文件也能玩，只是第一次进图要等几分钟。", // zh only
            "",
            "【怎么玩】", // zh only
            "在任务桌上把筛选换成 Modded，就能看到这张地图。联机时所有人都要装。", // zh only
            "",
            "【已知问题】", // zh only
            "- 花园里的发电机没有声音。", // zh only
            "- 队友可能会停在栅栏前。命令他们跟随，就会自己找到门。"), // zh only
    };
}
