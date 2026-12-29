using RonMods.Contracts;
using RonMods.Dialogs.About;

namespace RonMods.Dialogs.Tests;

public class AboutTests
{
    internal static AboutInfo Info(bool updates = true) =>
        new("0.7.0", new Uri("https://github.com/Sakanako2333/Mirrorgun/releases"), new Uri("https://github.com/Sakanako2333/Mirrorgun"), updates);

    [Fact]
    public async Task About_opens_the_release_page_and_says_when_it_could_not()
    {
        var opened = new List<Uri>();
        var works = false;
        var model = new AboutViewModel(Info(), page => { opened.Add(page); return Task.FromResult(works); });
        Assert.Empty(opened);
        await model.OpenReleasesCommand.ExecuteAsync(null);
        Assert.Equal(Info().ReleasePage, Assert.Single(opened));
        Assert.True(model.HasProblem);
        works = true;
        await model.OpenReleasesCommand.ExecuteAsync(null);
        Assert.False(model.HasProblem);

        bool? check = null;
        model.CloseRequested += c => check = c;
        model.CheckUpdatesCommand.Execute(null);
        Assert.True(check);
        model.CloseCommand.Execute(null);
        Assert.False(check);
    }
}
