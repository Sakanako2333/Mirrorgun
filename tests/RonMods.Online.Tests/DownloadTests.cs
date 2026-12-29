using RonMods.Contracts;
using RonMods.Nexus;

namespace RonMods.Online.Tests;

/// <summary>What the program offers to download is still there and still the file it was made for. The classes check the hashes themselves.</summary>
public sealed class DownloadTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("mirrorgun-online-").FullName;
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    [Fact(DisplayName = "UE4SS 还能下载，内容没变")]
    public async Task Ue4ss()
    {
        var download = new Ue4ssDownload();
        Assert.True(File.Exists(await download.FetchAsync(await download.FindAsync(Ct), _folder, null, Ct)));
    }

    [Fact(DisplayName = "ronbank 还能下载，内容没变")]
    public async Task Ronbank()
    {
        var download = new RonbankDownload();
        Assert.True(File.Exists(await download.FetchAsync(await download.FindAsync(Ct), _folder, null, Ct)));
    }

    [Fact(DisplayName = "ReShade 还能下载，内容没变")]
    public async Task ReShade() => Assert.True(File.Exists(await new ReShadeSetup().FetchAsync(_folder, null, Ct)));

    [Fact(DisplayName = "ReShade 的标准着色器还能下载，内容没变")]
    public async Task Standard() => Assert.True(Directory.Exists(await new ReShadeSetup().FetchStandardAsync(_folder, null, Ct)));

    /// <summary>All of them before it fails, so that one run tells everything that is gone.</summary>
    [Fact(DisplayName = "着色器包都还能下载，内容没变")]
    public async Task Shaders()
    {
        var problems = new System.Collections.Concurrent.ConcurrentBag<string>();
        await Parallel.ForEachAsync(ReShadePackages.All, new ParallelOptions { MaxDegreeOfParallelism = 8, CancellationToken = Ct }, async (package, ct) =>
        {
            try { await new ReShadeSetup().FetchPackageAsync(package, Directory.CreateDirectory(Path.Combine(_folder, package.Id)).FullName, null, ct); }
            catch (ManagerException e) { problems.Add($"{package.Id}: {e.Message}"); }
        });
        Assert.NotEmpty(ReShadePackages.All);
        Assert.True(problems.IsEmpty, $"{problems.Count} of {ReShadePackages.All.Count} shader packages:\n" + string.Join("\n", problems.Order()));
    }
}
