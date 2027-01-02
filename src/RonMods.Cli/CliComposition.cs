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

namespace RonMods.Cli;

/// <summary>
/// Headless composition root mirroring RonMods.App.Composition without Avalonia, UI, or Nexus login dependencies.
/// </summary>
internal static class CliComposition
{
    public static (IModManager Manager, IDisposable Resources) CreateManager(
        IAppPaths paths,
        IModStore? store = null,
        Action<string>? openWithShell = null,
        IGameLocator? gameLocator = null)
    {
        ArgumentNullException.ThrowIfNull(paths);

        var priority = new PakPriority();
        ModStore? ownedStore = store is null ? new ModStore(paths) : null;
        var activeStore = store ?? ownedStore!;
        GitHubMirrorOptions MirrorOptions() => GitHubMirrors.FromSettings(activeStore.Settings);

        var manager = new ModManager(
            gameLocator ?? new GameLocator(paths) { ShellOpen = openWithShell },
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
            nexusDownloads: null);

        return (manager, (IDisposable?)ownedStore ?? NoOpDisposable.Instance);
    }

    private sealed class NoOpDisposable : IDisposable
    {
        public static readonly NoOpDisposable Instance = new();
        public void Dispose() { }
    }
}
