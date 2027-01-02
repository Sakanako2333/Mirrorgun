using RonMods.Analysis;
using RonMods.Archives;
using RonMods.Contracts;
using RonMods.Deployment;
using RonMods.Game;
using RonMods.Groups;
using RonMods.Library;
using RonMods.Manager;
using RonMods.Nexus;
using RonMods.Paks;

namespace RonMods.App;

/// <summary>The one place that knows the concrete modules.</summary>
internal static class Composition
{
    /// <param name="openWithShell">For tests: instead of asking Steam. Null = as ever.</param>
    /// <param name="logins">Null = nothing is downloaded from Nexus.</param>
    public static IModManager CreateManager(IAppPaths paths, INexusLogins? logins = null, IModStore? store = null, Action<string>? openWithShell = null)
    {
        var priority = new PakPriority();
        var activeStore = store ?? new ModStore(paths);
        GitHubMirrorOptions MirrorOptions() => GitHubMirrors.FromSettings(activeStore.Settings);
        return new ModManager(
            new GameLocator(paths) { ShellOpen = openWithShell },
            new EnvironmentInspector(paths),
            new ArchiveService(),
            new PackageAnalyzer(),
            new PakReader(),
            priority,
            new ConflictDetector(priority),
            new LoadOrderPlanner(priority),
            activeStore,
            new DeploymentEngineFactory(Path.Combine(paths.DataRoot, "deploy")),
            new GroupStore(paths),
            new ModPackService(),
            new NexusClient(paths),
            new StockFileWatch(paths),
            new Ue4ssDownload(MirrorOptions),
            ronbankDownload: new RonbankDownload(MirrorOptions),
            reShadeSetup: new ReShadeSetup(MirrorOptions),
            logs: new GameLogReader(Path.Combine(paths.DataRoot, "logs", "game")),
            nexusDownloads: logins is null ? null : new NexusDownloads(logins));
    }
}
