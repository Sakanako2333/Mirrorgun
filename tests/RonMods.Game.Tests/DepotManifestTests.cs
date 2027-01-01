using System.IO.Compression;
using RonMods.Contracts;
using RonMods.EndToEnd.Tests;

namespace RonMods.Game.Tests;

/// <summary>What is not in this list is deleted by a full reset. So it is all of it or nothing.</summary>
public sealed class DepotManifestTests : IDisposable
{
    private readonly TempFolder _temp = new();
    private readonly FakeHost _host = new() { Windows = true };
    private static readonly string[] Files = ["ReadyOrNot.exe", "ReadyOrNot/Content/Paks/pakchunk0-Windows.pak", "ReadyOrNot/Content/FMOD/Desktop/Weapons.bank"];

    public void Dispose() => _temp.Dispose();

    private string Library => Path.Combine(_temp.Root, "Library");
    private string Root => Path.Combine(Library, "steamapps", "common", "Ready Or Not");

    /// <summary>4: installed, and nothing left to do.</summary>
    private string State { get; set; } = "4";

    private GameLocator Locator(params (uint Depot, ulong Version)[] depots)
    {
        Directory.CreateDirectory(Path.Combine(Root, "ReadyOrNot", "Content", "Paks"));
        File.WriteAllText(Path.Combine(Library, "steamapps", "appmanifest_1144200.acf"), "\"AppState\"\n{\n\"installdir\" \"Ready Or Not\"\n\"buildid\" \"7\"\n\"StateFlags\" \"" + State + "\"\n\"InstalledDepots\"\n{\n"
            + string.Concat(depots.Select(d => $"\"{d.Depot}\"\n{{\n\"manifest\" \"{d.Version}\"\n\"size\" \"1\"\n}}\n")) + "}\n}\n");
        return new GameLocator(new FakePaths(_temp.Root, _temp.Root), _host);
    }

    private string Write(uint depot, ulong version, byte[] data, string? cache = null)
    {
        var path = Path.Combine(cache ?? Path.Combine(Library, "depotcache"), $"{depot}_{version}.manifest");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, data);
        return path;
    }

    private static byte[] List(uint depot, ulong version, params string[] files) => DepotLists.Build(depot, version, files.Select(f => (f, 5_000_000_000L)));
    private IReadOnlySet<string>? Read(GameLocator locator) => locator.OriginalFiles(new GameInstall(Root, _temp.Root, "7", null));

    [Fact]
    public void The_lists_of_all_parts_are_one()
    {
        var locator = Locator((1144201, 11), (1144202, 22));
        Write(1144201, 11, List(1144201, 11, Files));
        // One part cannot be read: then its files would look like somebody else's.
        Assert.Null(Read(locator));
        Write(1144202, 22, List(1144202, 22, "ReadyOrNot/Content/DLC/语音.bank"));
        var all = Read(locator)!;
        Assert.Equal(4, all.Count);
        Assert.Contains("readyornot/content/fmod/desktop/WEAPONS.bank", all);
        Assert.Contains("ReadyOrNot/Content/DLC/语音.bank", all);
        // No folders among them.
        Assert.DoesNotContain("ReadyOrNot/Content/Paks", all);
        Assert.True(locator.IsKnownToSteam(new GameInstall(Root, _temp.Root, "7", null)));
        Assert.False(locator.IsKnownToSteam(new GameInstall(_temp.Root, _temp.Root, null, null)));
    }

    [Fact]
    public void It_is_found_beside_the_program_of_Steam_and_may_be_packed()
    {
        var steam = Path.Combine(_temp.Root, "Steam");
        _host.SetRegistry(RegistryRoot.CurrentUser, @"Software\Valve\Steam", "SteamPath", steam);
        var locator = Locator((1144201, 11));
        using var packed = new MemoryStream();
        using (var zip = new ZipArchive(packed, ZipArchiveMode.Create, true))
        using (var entry = zip.CreateEntry("z").Open()) entry.Write(List(1144201, 11, Files));
        Write(1144201, 11, packed.ToArray(), Path.Combine(steam, "depotcache"));
        Assert.Equal(3, Read(locator)?.Count);
    }

    [Theory]
    [InlineData("other version")]
    [InlineData("older inside")]
    [InlineData("no end")]
    [InlineData("other depot")]
    [InlineData("encrypted")]
    [InlineData("cut off")]
    [InlineData("garbage")]
    [InlineData("other game")]
    [InlineData("bad path")]
    [InlineData("empty")]
    public void Anything_strange_is_no_list(string what)
    {
        var good = List(1144201, 11, Files);
        Write(1144201, what == "other version" ? 12u : 11u, what switch
        {
            "other depot" => List(5, 11, Files),
            // The name of the file says 11.
            "older inside" => List(1144201, 10, Files),
            "no end" => DepotLists.Build(1144201, 11, Files.Select(f => (f, 1L)), ends: false),
            "encrypted" => DepotLists.Build(1144201, 11, Files.Select(f => (f, 1L)), encrypted: true),
            "cut off" => good[..(good.Length / 2)],
            "garbage" => [.. good.Select((b, i) => (byte)(b ^ i))],
            "other game" => List(1144201, 11, "game.exe", "data.pak"),
            "bad path" => List(1144201, 11, [.. Files, "../outside.txt"]),
            "empty" => [],
            _ => good,
        });
        Assert.Null(Read(Locator((1144201, 11))));
        Assert.Null(Read(Locator()));
    }

    /// <summary>While Steam is updating, some files are of the old version and some of the new one. And half a file names only some of the parts.</summary>
    [Fact]
    public void In_the_middle_of_an_update_there_is_no_list()
    {
        Write(1144201, 11, List(1144201, 11, Files));
        Assert.NotNull(Read(Locator((1144201, 11))));
        // An update that has not begun changes nothing yet.
        State = "6";
        Assert.NotNull(Read(Locator((1144201, 11))));
        State = "1026";
        Assert.Null(Read(Locator((1144201, 11))));
        State = "4";
        var locator = Locator((1144201, 11), (1144202, 22));
        var file = Path.Combine(Library, "steamapps", "appmanifest_1144200.acf");
        var text = File.ReadAllText(file);
        File.WriteAllText(file, text[..text.IndexOf("\"1144202\"", StringComparison.Ordinal)]);
        Assert.Null(Read(locator));
    }

    [Fact]
    public void A_sandboxed_run_never_reads_depotcache_from_the_hosts_steam_folder()
    {
        var steam = _temp.Folder("Steam");
        _host.SetRegistry(RegistryRoot.CurrentUser, @"Software\Valve\Steam", "SteamPath", steam);
        Write(1144201, 11, List(1144201, 11, Files), Path.Combine(steam, "depotcache"));

        // Ensure Library + game manifest exist under _temp.Root/Library, while OnlyInside is scoped to Library.
        Locator((1144201, 11));
        var sandboxed = new GameLocator(new FakePaths(Library, Library, OnlyInside: Library), _host);

        Assert.Null(Read(sandboxed));
        Assert.Equal(0, _host.RegistryReads);

        // Once the manifest is inside the sandbox library's own depotcache, it is read without touching host Steam.
        Write(1144201, 11, List(1144201, 11, Files), Path.Combine(Library, "depotcache"));
        Assert.Equal(3, Read(sandboxed)?.Count);
        Assert.Equal(0, _host.RegistryReads);

        // A game outside OnlyInside is refused before reading its manifest.
        var narrow = new GameLocator(new FakePaths(_temp.Folder("other"), _temp.Folder("other"), OnlyInside: _temp.Folder("other")), _host);
        Assert.Null(Read(narrow));
        Assert.False(narrow.IsKnownToSteam(new GameInstall(Root, _temp.Root, "7", null)));
        Assert.Equal(0, _host.RegistryReads);

        // When OnlyInside is the game folder itself, ManifestFor/IsKnownToSteam must not climb above it to read steamapps.
        var gameOnly = new GameLocator(new FakePaths(Root, Root, OnlyInside: Root), _host);
        Assert.False(gameOnly.IsKnownToSteam(new GameInstall(Root, _temp.Root, "7", null)));
        Assert.Null(Read(gameOnly));

        // A trailing separator on game.RootPath and a drive-root OnlyInside still work.
        var driveRoot = Path.GetPathRoot(Library)!;
        var atDrive = new GameLocator(new FakePaths(Library, Library, OnlyInside: driveRoot), _host);
        Assert.Equal(3, atDrive.OriginalFiles(new GameInstall(Root + Path.DirectorySeparatorChar, _temp.Root, "7", null))?.Count);
        Assert.Equal(0, _host.RegistryReads);
    }
}
