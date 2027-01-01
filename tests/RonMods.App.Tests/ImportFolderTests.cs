using System.IO.Compression;
using RonMods.App.ViewModels;
using RonMods.Contracts;
using RonMods.EndToEnd.Tests;
using RonMods.Library;
using RonMods.Ui;

namespace RonMods.App.Tests;

/// <summary>A folder of downloads is not one mod. With the real program.</summary>
public sealed class ImportFolderTests : IDisposable
{
    private sealed class Paths(GameSandbox sandbox) : IAppPaths
    {
        public string DataRoot => sandbox.DataRoot;
        public string GameLocalAppData => sandbox.LocalAppData;
        public string OnlyInside => sandbox.Root;
        public string DefaultLibraryRoot(string? gameRoot) => sandbox.LibraryRoot;
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private readonly DirectoryInfo _temp = Directory.CreateTempSubdirectory();
    private readonly GameSandbox _sandbox;
    private readonly FakeShell _shell = new();
    private ModStore? _store;

    public ImportFolderTests() => _sandbox = GameSandbox.Create(Path.Combine(OperatingSystem.IsMacOS() ? "/private" + _temp.FullName : _temp.FullName, "sandbox"), new SandboxOptions { WriteArchives = false });

    public void Dispose()
    {
        _store?.Dispose();
        FileTools.DeleteTree(_temp.FullName);
    }

    private string Folder => Path.Combine(_temp.FullName, "downloads");

    private void File_(string path, string content = "x")
    {
        var full = Path.Combine(Folder, path.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllText(full, content);
    }

    private void Zip(string path, string file)
    {
        var full = Path.Combine(Folder, path.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        using var zip = ZipFile.Open(full, ZipArchiveMode.Create);
        using var writer = new StreamWriter(zip.CreateEntry(file).Open());
        writer.Write(file);
    }

    private IModManager _manager = null!;

    private async Task<MainViewModel> OpenAsync()
    {
        var paths = new Paths(_sandbox);
        using (var store = new ModStore(paths))
        {
            store.Load();
            store.SaveSettings(store.Settings with { GameRoot = _sandbox.GameRoot });
        }
        _manager = Composition.CreateManager(paths, store: _store = new ModStore(paths));
        var model = new MainViewModel(_manager, _shell);
        await model.StartAsync();
        return model;
    }

    private FolderParts? Look() => ImportFolder.Look(Folder, Ct);
    private static string Shown(FolderPart part) => $"{part.Kind} {part.Name.Replace(Path.DirectorySeparatorChar, '/')} {part.Files}{(part.IsSuggested ? "" : " -")}";

    [Fact]
    public void Archives_folders_and_loose_files_are_parts_of_their_own()
    {
        Zip("b.zip", "b_P.pak");
        Zip("Guns/a.ZIP", "a_P.pak");
        File_("Guns/c_P.pak");
        File_("Guns/readme.txt");
        File_("Unpacked/x_P.pak");
        File_("Unpacked/docs/readme.txt");
        File_("screenshots/1.png");
        File_("desktop.ini");
        Directory.CreateDirectory(Path.Combine(Folder, "empty"));
        var found = Look()!;
        Assert.Equal(["Archive Guns/a.ZIP 1", "Archive b.zip 1", "Folder Unpacked 2", "Folder screenshots 1 -", "Loose Guns/c_P.pak 1", "Loose Guns/readme.txt 1 -"], found.Parts.Select(Shown).Order(StringComparer.Ordinal));
        Assert.Empty(found.Unread);
        // Nothing is listed twice.
        Assert.Equal(found.Parts.Count, found.Parts.SelectMany(p => p.Paths).Distinct().Count());
    }

    [Fact]
    public void A_set_of_volumes_is_one_archive_and_a_file_that_belongs_to_paks_stays_with_them()
    {
        foreach (var name in new[] { "Big.part1.rar", "Big.part2.rar", "Big.part10.rar", "Old.rar", "Old.r00", "Old.r01", "Seven.7z.001", "Seven.7z.002", "map_P.pak", "map.sav" }) File_(name);
        Assert.Equal(["Big.part1.rar", "Old.rar", "Seven.7z.001"], Look()!.Parts.Where(p => p.Kind == FolderPartKind.Archive).Select(p => p.Name).Order(StringComparer.Ordinal));
        Assert.Equal(2, Assert.Single(Look()!.Parts, p => p.Kind == FolderPartKind.Loose).Files);
    }

    [Fact]
    public void Without_an_archive_there_is_nothing_to_ask_and_links_are_not_followed()
    {
        File_("x_P.pak");
        File_("docs/readme.txt");
        Assert.Null(Look());
        if (OperatingSystem.IsWindows()) return; // needs a right that not every account has
        var elsewhere = Path.Combine(_temp.FullName, "elsewhere");
        Directory.CreateDirectory(elsewhere);
        File.WriteAllText(Path.Combine(elsewhere, "a.zip"), "x");
        Directory.CreateSymbolicLink(Path.Combine(Folder, "link"), elsewhere);
        Directory.CreateSymbolicLink(Path.Combine(Folder, "round"), Folder);
        Assert.Null(Look());
        Zip("b.zip", "b_P.pak");
        Assert.Equal(["link", "round"], Look()!.Unread);
    }

    [Fact(DisplayName = "坏了的话：拖一个装着几个压缩包的文件夹，只进来一个没用的 Mod")]
    public Task Each_becomes_a_mod_without_a_window_for_every_one() => Headless.Run(async () =>
    {
        foreach (var name in new[] { "Alpha", "Beta", "Gamma" }) Zip(name + ".zip", name + "_P.pak");
        File_("Delta_P.pak");
        File_("notes.txt");
        using var model = await OpenAsync();
        var windows = 0;
        _shell.Import = s => { windows++; return new ImportDecision(ImportChoices.Defaults(s.Analysis), null); };
        await model.ImportPathsAsync([Folder]);
        Assert.Single(_shell.FolderWindows);
        Assert.Equal(["Alpha", "Beta", "Delta_P", "Gamma"], model.State!.Mods.Select(m => m.Mod.Name).Order(StringComparer.Ordinal));
        Assert.Equal(0, windows);
        Assert.Empty(_shell.Errors);
        // Not all of the folder is in the library.
        Assert.DoesNotContain("可以删掉", model.ResultText);
    });

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task All_of_it_can_be_one_and_cancelling_imports_nothing(bool one) => Headless.Run(async () =>
    {
        File_("Main_P.pak");
        Zip("optional.zip", "extra_P.pak");
        using var model = await OpenAsync();
        _shell.Import = s => new ImportDecision(ImportChoices.Defaults(s.Analysis), null);
        _shell.Folder = _ => one ? new(true, []) : null;
        await model.ImportPathsAsync([Folder]);
        Assert.Equal(one ? 1 : 0, model.State!.Mods.Count);
        if (one) Assert.Contains(model.State.Mods[0].Mod.Files, f => f.LibraryPath == "optional.zip");
    });

    [Fact]
    public Task A_damaged_archive_does_not_stop_the_others() => Headless.Run(async () =>
    {
        Zip("Alpha.zip", "Alpha_P.pak");
        File_("Broken.zip", "this is no archive");
        Zip("Gamma.zip", "Gamma_P.pak");
        using var model = await OpenAsync();
        _shell.Import = s => new ImportDecision(ImportChoices.Defaults(s.Analysis), null);
        await model.ImportPathsAsync([Folder]);
        Assert.Equal(["Alpha", "Gamma"], model.State!.Mods.Select(m => m.Mod.Name).Order(StringComparer.Ordinal));
        Assert.Contains("Broken.zip", Assert.Single(_shell.Errors).Message);
    });

    [Fact(DisplayName = "坏了的话：占用的空间算错，或者漏了停用的 Mod 和备份")]
    public Task The_space_is_what_lies_on_the_disk() => Headless.Run(async () =>
    {
        Zip("Alpha.zip", "Alpha_P.pak");
        Zip("Beta.zip", "Beta_P.pak");
        using var model = await OpenAsync();
        await model.ImportPathsAsync([Folder]);
        var (alpha, beta) = (model.State!.Mods.Single(m => m.Mod.Name == "Alpha").Mod, model.State.Mods.Single(m => m.Mod.Name == "Beta").Mod);
        await _manager.SetEnabledAsync([alpha.Id, beta.Id], false);
        await _manager.SetEnabledAsync([alpha.Id], true);
        await _manager.ApplyAsync(null, Ct);
        var use = await _manager.MeasureSpaceAsync(Ct);
        static long On(string folder) => new DirectoryInfo(folder).EnumerateFiles("*", SearchOption.AllDirectories).Sum(f => f.Length);
        var root = model.State.LibraryRoot;
        Assert.All(use.Mods, m => Assert.Equal(On(Path.Combine(root, "mods", model.State.Mods.Single(s => s.Mod.Id == m.Id).Mod.FolderName)), m.Library));
        Assert.Equal("Alpha_P.pak".Length, use.Mods.Single(m => m.Id == alpha.Id).Game);
        Assert.Equal(0, use.Mods.Single(m => m.Id == beta.Id).Game);
        Assert.Equal(On(root), use.InLibrary + use.Originals + use.Kept + use.Other);
        Assert.False(use.IsIncomplete);
        Assert.NotEmpty(use.Drives);
    });
}
