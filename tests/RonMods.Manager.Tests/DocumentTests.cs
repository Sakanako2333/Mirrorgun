using System.Text;
using RonMods.Contracts;

namespace RonMods.Manager.Tests;

public class DocumentTests : TestBase
{
    private const string Chinese = "把文件放进游戏文件夹就可以了。没有生效的话，请重新看一遍这份说明。";
    private const string English = "Copy the files to the folder of the game and you are done.";

    private async Task<ModPackage> Import(string archive, Guid? replace = null)
    {
        await using var session = await M.BeginImportAsync([archive], Ct);
        return await M.CommitImportAsync(session, ImportChoices.Defaults(session.Analysis), replace, null, Ct);
    }

    private static string[] Installed(ModPackage mod) => [.. mod.InstallFiles.Select(f => f.LibraryPath).Order(StringComparer.Ordinal)];

    [Fact]
    public async Task Documents_come_into_the_library_and_change_nothing_about_what_is_installed()
    {
        await Start();
        var mod = await Import(W.Archive("A.zip", ("m/a.pak", "X/a"), ("Mods/Foo/Scripts/main.lua", "x"), ("Mods/Foo/settings.txt", "speed=1"), ("m/readme.txt", English), ("m/说明.txt", Chinese), ("m/LICENSE.txt", "MIT")));
        Assert.Equal(["Mods/Foo/Scripts/main.lua", "Mods/Foo/settings.txt", "m/a.pak"], Installed(mod).Where(p => !p.EndsWith("enabled.txt")));
        Assert.False(mod.Files.Single(f => f.LibraryPath == "m/LICENSE.txt").Selected);
        Assert.All(mod.Files.Where(f => f.Kind == FileKind.Document && f.Selected), f => Assert.Null(f.Target));

        var documents = await M.ReadDocumentsAsync(mod.Id, Ct);
        Assert.Equal([("m/说明.txt", Chinese, "zh"), ("m/readme.txt", English, "en")], documents.Select(d => (d.Path, d.Text, d.Language!)));

        await Apply();
        Assert.DoesNotContain(W.State.Preview.Skipped, s => s.ModId == mod.Id);
        Assert.Equal(0, W.State.PendingChanges);
    }

    [Fact]
    public async Task Everything_in_the_archive_is_in_the_library_at_its_own_place()
    {
        await Start();
        (string, string)[] files = [("m/a.pak", "X/a"), ("m/LICENSE.txt", "MIT"), ("tool/setup.exe", "MZ"), ("x/unknown.xyz", "?"), ("speed.txt", "1.35")];
        await using var session = await M.BeginImportAsync([W.Archive("A.zip", files)], Ct);
        var mod = await M.CommitImportAsync(session, ImportChoices.Defaults(session.Analysis), null, null, Ct);
        Assert.True(session.KeptEverything);
        Assert.Equal(["m/a.pak"], Installed(mod));
        foreach (var (path, content) in files) Assert.Equal(content, File.ReadAllText(W.Store.GetSourcePath(mod, mod.Files.Single(f => f.LibraryPath == path))));
    }

    [Fact]
    public async Task Without_enough_space_for_all_of_it_nothing_is_imported()
    {
        await Start();
        var archive = W.Archive("A.zip", ("a.pak", "X/a"), ("big.xyz", "?"));
        W.Archives.NoSpace = true;
        Assert.Contains("空间", (await Assert.ThrowsAsync<ManagerException>(() => Import(archive))).Message);
        Assert.Empty(W.Store.Mods);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task The_player_is_not_told_to_delete_theirs_when_a_file_is_missing(bool damaged)
    {
        await Start();
        var archive = W.Archive("A.zip", ("a.pak", "X/a"), ("b.xyz", "b"), ("readme.txt", English), ("x.xyz", "?"), ("y.xyz", "y"));
        if (damaged) W.Archives.Damaged = "x.xyz"; else W.Archives.Quarantined = "x.xyz";
        await using var session = await M.BeginImportAsync([archive], Ct);
        var mod = await M.CommitImportAsync(session, ImportChoices.Defaults(session.Analysis), null, null, Ct);
        Assert.Equal(["a.pak"], Installed(mod));
        Assert.False(session.KeptEverything);
        // Only the bad one is missing, and that is said.
        string Path(string name) => W.Store.GetSourcePath(mod, mod.Files.Single(f => f.LibraryPath == name));
        Assert.Equal(("b", "y", false), (File.ReadAllText(Path("b.xyz")), File.ReadAllText(Path("y.xyz")), File.Exists(Path("x.xyz"))));
        Assert.Equal("readme.txt", Assert.Single(await M.ReadDocumentsAsync(mod.Id, Ct)).Path);
        Assert.Contains(W.State.Notices, n => n.Contains("x.xyz", StringComparison.Ordinal) && !n.Contains("y.xyz", StringComparison.Ordinal));
    }

    [Fact]
    public async Task What_a_limit_hides_is_listed_and_its_file_can_be_opened()
    {
        await Start();
        var huge = string.Concat(Enumerable.Repeat(English + "\n", (int)ModDocuments.MaxSize / English.Length + 1));
        var many = Enumerable.Range(0, 52).Select(i => ($"t/{i:00}.txt", English));
        // Numbers are nothing to read, however many of them there are.
        var mod = await Import(W.Archive("A.zip", [("a.pak", "X/a"), ("huge.txt", huge), ("long.md", new string('x', 130_000)), ("t/z.txt", "1.35"), ("huge data.txt", string.Concat(Enumerable.Repeat("a=1\n", 300_000))), .. many]));
        Assert.Equal(["a.pak"], Installed(mod));

        var documents = await M.ReadDocumentsAsync(mod.Id, Ct);
        Assert.Equal(ModDocuments.MaxCount, documents.Count(d => d.Limit == DocumentLimit.None));
        Assert.Equal([("huge.txt", DocumentLimit.TooLarge), ("t/49.txt", DocumentLimit.TooMany), ("t/50.txt", DocumentLimit.TooMany), ("t/51.txt", DocumentLimit.TooMany)], documents.Skip(ModDocuments.MaxCount).Select(d => (d.Path, d.Limit)));
        var cut = Assert.Single(documents, d => d.Shortened);
        Assert.Equal(("long.md", 120_000), (cut.Path, cut.Text.Length));

        foreach (var path in new[] { "huge.txt", "t/51.txt", "long.md" })
            Assert.Equal(Path.GetFullPath(W.Store.GetSourcePath(mod, mod.Files.Single(f => f.LibraryPath == path))), await M.FindDocumentAsync(mod.Id, path));
    }

    [Fact]
    public async Task Only_a_document_of_the_mod_itself_can_be_opened()
    {
        await Start();
        var mod = await Import(W.Archive("A.zip", ("a.pak", "X/a"), ("readme.txt", English), ("d/guide.txt", English), ("setup.bat", "x"), ("LICENSE.txt", "MIT")));
        foreach (var path in new[] { "a.pak", "setup.bat", "LICENSE.txt", "../../library.json", "d/../readme.txt", "nothing.txt", "" }) Assert.Null(await M.FindDocumentAsync(mod.Id, path));
        Assert.Null(await M.FindDocumentAsync(Guid.NewGuid(), "readme.txt"));
        var readme = W.Store.GetSourcePath(mod, mod.Files.Single(f => f.LibraryPath == "readme.txt"));
        Assert.Equal(readme, await M.FindDocumentAsync(mod.Id, "readme.txt"));
        File.Delete(readme);
        Assert.Null(await M.FindDocumentAsync(mod.Id, "readme.txt"));

        // Creating links needs a right that a player on Windows does not have.
        if (OperatingSystem.IsWindows()) return;
        var outside = Directory.CreateDirectory(Path.Combine(Path.GetDirectoryName(W.Store.LibraryRoot)!, "outside")).FullName;
        File.WriteAllText(Path.Combine(outside, "guide.txt"), "secret");
        File.CreateSymbolicLink(readme, Path.Combine(outside, "guide.txt"));
        var folder = Path.GetDirectoryName(W.Store.GetSourcePath(mod, mod.Files.Single(f => f.LibraryPath == "d/guide.txt")))!;
        Directory.Delete(folder, true);
        Directory.CreateSymbolicLink(folder, outside);
        foreach (var path in new[] { "readme.txt", "d/guide.txt" }) Assert.Null(await M.FindDocumentAsync(mod.Id, path));
        Assert.Empty(await M.ReadDocumentsAsync(mod.Id, Ct));
    }

    [Fact]
    public async Task A_document_that_cannot_be_unpacked_does_not_keep_the_mod_out()
    {
        await Start();
        var archive = W.Archive("A.zip", ("a.pak", "X/a"), ("readme.txt", English));
        W.Archives.Damaged = "readme.txt";
        var mod = await Import(archive);
        Assert.Equal(["a.pak"], Installed(mod));
        Assert.True(File.Exists(W.Store.GetSourcePath(mod, mod.Files.Single(f => f.Kind == FileKind.Pak))));
        Assert.False(mod.Files.Single(f => f.LibraryPath == "readme.txt").Selected);
        Assert.Empty(await M.ReadDocumentsAsync(mod.Id, Ct));
    }

    [Fact]
    public async Task A_document_that_a_virus_scanner_takes_away_does_not_either()
    {
        await Start();
        var archive = W.Archive("A.zip", ("a.pak", "X/a"), ("readme.txt", English));
        W.Archives.Quarantined = "readme.txt";
        var mod = await Import(archive);
        Assert.Equal(["a.pak"], mod.Files.Where(f => f.Selected).Select(f => f.LibraryPath));
    }

    [Fact]
    public async Task An_archive_out_of_which_nothing_comes_is_an_error()
    {
        await Start();
        var archive = W.Archive("A.zip", ("a.pak", "X/a"));
        W.Archives.Damaged = "a.pak";
        await Assert.ThrowsAsync<ManagerException>(() => Import(archive));
        Assert.Empty(W.Store.Mods);
    }

    [Fact]
    public async Task Settings_outside_a_script_folder_are_left_out_openly_and_not_shown_as_a_guide()
    {
        await Start();
        var mod = await Import(W.Archive("A.zip", ("a.pak", "X/a"), ("speed.txt", "1.35"), ("tips.txt", English)));
        Assert.Equal(["tips.txt"], (await M.ReadDocumentsAsync(mod.Id, Ct)).Select(d => d.Path));
        var speed = mod.Files.Single(f => f.LibraryPath == "speed.txt");
        Assert.False(speed.Selected);
        // Out of use, but not thrown away.
        Assert.Equal("1.35", File.ReadAllText(W.Store.GetSourcePath(mod, speed)));
    }

    [Fact]
    public async Task An_update_brings_the_new_documents()
    {
        await Start();
        var mod = await Import(W.Archive("A.zip", ("a.pak", "X/a"), ("readme.txt", English)));
        await Import(W.Archive("A2.zip", ("a.pak", "X/a2"), ("readme.txt", English + " New.")), mod.Id);
        Assert.Equal(English + " New.", Assert.Single(await M.ReadDocumentsAsync(mod.Id, Ct)).Text);
    }

    [Fact]
    public async Task Whatever_is_missing_is_left_out_without_an_error()
    {
        await Start();
        var mod = await Import(W.Archive("A.zip", ("a.pak", "X/a"), ("readme.txt", English), ("notes.md", ModDocuments.OwnGuideTitle + "\nbla")));
        // Our own guide of an exported zip says how to install by hand.
        Assert.Equal(["readme.txt"], (await M.ReadDocumentsAsync(mod.Id, Ct)).Select(d => d.Path));
        File.Delete(W.Store.GetSourcePath(mod, mod.Files.Single(f => f.LibraryPath == "readme.txt")));
        Assert.Empty(await M.ReadDocumentsAsync(mod.Id, Ct));
        Assert.Empty(await M.ReadDocumentsAsync(Guid.NewGuid(), Ct));
    }

    public static TheoryData<int, string> Encodings => new()
    {
        { 65001, Chinese }, { 1200, Chinese }, { 1201, Chinese }, { 936, Chinese }, { 950, "請把檔案放進遊戲資料夾，然後重新啟動遊戲。沒有生效的話，請再看一次說明。" },
        { 932, "ファイルをゲームのフォルダにコピーしてください。動かない場合はもう一度読んでください。" },
        { 1251, "Скопируйте файлы в папку игры и запустите её. Если мод не работает, прочитайте это ещё раз." },
        { 1252, "Copia los archivos en la carpeta del juego. Más información en la página, ¡gracias señor!" },
        { 1252, "Kopiere die Dateien in den Ordner für das Spiel. Größe: 5 MB. Schöne Grüße!" },
        { 1252, "It\u2019s easy \u2013 copy the \u201Cpak\u201D file." },
    };

    [Theory]
    [MemberData(nameof(Encodings))]
    public void Texts_are_read_in_the_encoding_they_were_saved_in(int codePage, string text)
    {
        var encoding = CodePagesEncodingProvider.Instance.GetEncoding(codePage) ?? Encoding.GetEncoding(codePage);
        Assert.Equal(text, DocumentText.Decode([.. encoding.GetPreamble(), .. encoding.GetBytes(text)]));
    }

    [Fact]
    public void Marks_that_would_disturb_the_window_are_removed() =>
        Assert.Equal("a\nb\n\tc", DocumentText.Decode("a\r\nb\u202E\0\r\tc\n\n"u8));
}
