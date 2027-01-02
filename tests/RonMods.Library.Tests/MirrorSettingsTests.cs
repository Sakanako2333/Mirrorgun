using RonMods.Contracts;

namespace RonMods.Library.Tests;

public sealed class MirrorSettingsTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "ronmods-lib-mirror", Guid.NewGuid().ToString("N"));
    private string Data => Path.Combine(_root, "data");
    private string Library => Path.Combine(_root, "lib");

    private sealed class Paths(string data, string library) : IAppPaths
    {
        public string DataRoot => data;
        public string DefaultLibraryRoot(string? gameRoot) => library;
        public string GameLocalAppData => Path.Combine(data, "local");
        public string? OnlyInside => Path.GetDirectoryName(data);
    }

    public MirrorSettingsTests() => Directory.CreateDirectory(_root);
    public void Dispose() { try { Directory.Delete(_root, recursive: true); } catch (IOException) { } }

    [Fact]
    public void Mirror_settings_round_trip_and_early_read_matches_saved_values()
    {
        var paths = new Paths(Data, Library);
        using (var store = new ModStore(paths))
        {
            store.Load();
            Assert.Null(store.Settings.GitHubMirrorMode);
            Assert.Null(store.Settings.GitHubMirrorUrl);
            Assert.Equal(GitHubMirrorOptions.Default, ModStore.ReadGitHubMirror(Data));

            store.SaveSettings(store.Settings with
            {
                GitHubMirrorMode = GitHubMirrors.MirrorFirstCode,
                GitHubMirrorUrl = "https://mirror.example.com/",
            });
        }

        Assert.Equal(new GitHubMirrorOptions(GitHubMirrorMode.MirrorFirst, "https://mirror.example.com/"), ModStore.ReadGitHubMirror(Data));

        using (var reloaded = new ModStore(paths))
        {
            reloaded.Load();
            Assert.Equal(GitHubMirrors.MirrorFirstCode, reloaded.Settings.GitHubMirrorMode);
            Assert.Equal("https://mirror.example.com/", reloaded.Settings.GitHubMirrorUrl);

            // Clearing back to default omits fields cleanly.
            reloaded.SaveSettings(reloaded.Settings with { GitHubMirrorMode = null, GitHubMirrorUrl = null });
        }

        var json = File.ReadAllText(Path.Combine(Data, "settings.json"));
        Assert.DoesNotContain("gitHubMirrorMode", json);
        Assert.DoesNotContain("gitHubMirrorUrl", json);
        Assert.Equal(GitHubMirrorOptions.Default, ModStore.ReadGitHubMirror(Data));
    }
}
