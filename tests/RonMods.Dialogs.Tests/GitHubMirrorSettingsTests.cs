using RonMods.Contracts;
using RonMods.Dialogs.Settings;
using RonMods.Dialogs.Shell;

namespace RonMods.Dialogs.Tests;

public sealed class GitHubMirrorSettingsTests
{
    private sealed class Host : ISettingsHost
    {
        public bool CanOpenPages => true;
        public Task<string?> PickFolderAsync(string title, string? startFolder) => Task.FromResult<string?>(null);
        public Task<bool> OpenFolderAsync(string folder) => Task.FromResult(true);
        public Task<bool> ConfirmAsync(string title, string message, string confirmText) => Task.FromResult(false);
        public Task<bool> OpenPageAsync(Uri page) => Task.FromResult(true);
        public Task ShowFullResetAsync() => Task.CompletedTask;
    }

    [Fact]
    public void Switching_mirror_mode_persists_and_toggles_custom_mirror_visibility()
    {
        var manager = new FakeManager();
        var model = new SettingsViewModel(manager, new Host());

        Assert.Null(model.SelectedGitHubMirrorMode!.Code);
        Assert.True(model.ShowCustomMirror);

        model.SelectedGitHubMirrorMode = model.GitHubMirrorModes.Single(m => m.Code == GitHubMirrors.DirectOnlyCode);
        Assert.Equal(GitHubMirrors.DirectOnlyCode, manager.State!.Settings.GitHubMirrorMode);
        Assert.False(model.ShowCustomMirror);

        model.SelectedGitHubMirrorMode = model.GitHubMirrorModes.Single(m => m.Code == GitHubMirrors.MirrorFirstCode);
        Assert.Equal(GitHubMirrors.MirrorFirstCode, manager.State!.Settings.GitHubMirrorMode);
        Assert.True(model.ShowCustomMirror);

        var reloaded = new SettingsViewModel(manager, new Host());
        Assert.Equal(GitHubMirrors.MirrorFirstCode, reloaded.SelectedGitHubMirrorMode!.Code);
    }

    [Fact]
    public async Task Custom_mirror_validation_rejects_unsafe_urls_and_normalizes_valid_ones()
    {
        var manager = new FakeManager();
        var model = new SettingsViewModel(manager, new Host());

        model.CustomMirrorUrl = "http://insecure.example.com";
        await model.SaveCustomMirrorCommand.ExecuteAsync(null);
        Assert.Equal(Tone.Danger, model.GitHubMirrorMessage.Tone);
        Assert.Contains("https://", model.GitHubMirrorMessage.Text);
        Assert.Null(manager.State!.Settings.GitHubMirrorUrl);

        model.CustomMirrorUrl = "https://github.com/";
        await model.SaveCustomMirrorCommand.ExecuteAsync(null);
        Assert.Equal(Tone.Danger, model.GitHubMirrorMessage.Tone);
        Assert.Null(manager.State!.Settings.GitHubMirrorUrl);

        model.CustomMirrorUrl = "  https://my-proxy.example.com/gh  ";
        await model.SaveCustomMirrorCommand.ExecuteAsync(null);
        Assert.Equal(Tone.Success, model.GitHubMirrorMessage.Tone);
        Assert.Equal("https://my-proxy.example.com/gh/", model.CustomMirrorUrl);
        Assert.Equal("https://my-proxy.example.com/gh/", manager.State!.Settings.GitHubMirrorUrl);

        model.CustomMirrorUrl = "   ";
        await model.SaveCustomMirrorCommand.ExecuteAsync(null);
        Assert.Equal(Tone.Success, model.GitHubMirrorMessage.Tone);
        Assert.Equal(string.Empty, model.CustomMirrorUrl);
        Assert.Null(manager.State!.Settings.GitHubMirrorUrl);
    }
}
