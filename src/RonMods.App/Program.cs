using Avalonia;
using Avalonia.Controls;
using RonMods.App.Demo;
using RonMods.Contracts;
using RonMods.Game;
using RonMods.Library;
using RonMods.Nexus;
using RonMods.Ui;
using RonMods.Updates;

namespace RonMods.App;

internal static class Program
{
    private static ActivityLog? _log;

    [STAThread]
    public static void Main(string[] args)
    {
        // Before anything asks where the data is.
        if (!SandboxStart.Prepare(Environment.ProcessPath)) return;
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
        {
            CrashLog.Write(new AppPaths().DataRoot, e.ExceptionObject);
            _log?.Write($"意外退出：{e.ExceptionObject}"); // zh only
        };
        // Not fatal, but the only trace of an error in the background that nobody waited for.
        TaskScheduler.UnobservedTaskException += (_, e) => _log?.Write($"后台错误：{e.Exception}"); // zh only
        Language.Use(Environment.GetEnvironmentVariable("RONMODS_LANG") ?? ModStore.ReadLanguage(new AppPaths().DataRoot) ?? Language.FromSystem);
        var demo = args.Contains("--demo");
        var paths = new AppPaths();
        // Before the update looks at this start: most of the time the link goes to another window or program.
        if (!demo && PrepareNexus(args, paths)) return;
        // Only the published program replaces itself, and only after the player pressed the button.
        var swap = !demo && paths.ProgramFolder is { } folder ? new ProgramSwap(paths.DataRoot, folder) : null;
        var start = swap?.OnStart(args) ?? UpdateStart.Nothing;
        _swap = swap;
        if (!demo) _updates = new ProgramUpdates(paths.DataRoot, paths.ProgramFolder, start, () => _manager?.State is { } s ? GitHubMirrors.FromSettings(s.Settings) : ModStore.ReadGitHubMirror(paths.DataRoot));
        BuildAvaloniaApp(demo).StartWithClassicDesktopLifetime(args);
        if (_updates is not { InstallAfterExit: true } || swap is null || swap.Install(_updates.Ready?.Version)) return;
        // It did not work out and the old program is in its place again; the player asked for a restart, so there is one.
        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(swap.Usable) { UseShellExecute = false }); }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException) { _log?.Write($"没能重新打开：{e.Message}"); } // zh only
    }

    /// <summary>True when there is nothing left to do but to leave.</summary>
    private static bool PrepareNexus(string[] args, AppPaths paths)
    {
        if (Environment.ProcessPath is not { } program) return false;
        var links = new NexusLinks(paths.DataRoot, program);
        var logins = NexusFeature.FindLogins();
        if (NexusFeature.HandOver(args, links, logins, paths.DataRoot, LinkInbox.Send)) return true;
        if (logins is null)
        {
            // A test build was here before and left the links with a program that cannot use them.
            try { links.GiveUpOwn(); }
            catch (ManagerException) { }
            return false;
        }
        _nexus = new NexusFeature(logins, links, new LinkInbox(paths.DataRoot));
        _nexus.Inbox.Listen();
        if (NexusFeature.LinkIn(args) is { } link) _nexus.Inbox.Take(link);
        return false;
    }

    private static NexusFeature? _nexus;
    private static ProgramUpdates? _updates;
    private static ProgramSwap? _swap;
    private static IModManager? _manager;

    /// <summary>Also the entry point of the XAML previewer, which must not touch real data: it gets the demo.</summary>
    public static AppBuilder BuildAvaloniaApp() => BuildAvaloniaApp(demo: true);

    private static AppBuilder BuildAvaloniaApp(bool demo) =>
        AppBuilder.Configure(() => new App { CreateMainWindow = () => CreateMainWindow(demo) }).UsePlatformDetect().LogToTrace();

    private static Window CreateMainWindow(bool demo)
    {
        Motion.IsOn = Motion.IsWanted();
        if (demo) return new MainWindow(new DemoManager(), new DemoDialogs(), new DemoPageOpener());
        var paths = new AppPaths();
        ThemeChoice.Show(ModStore.ReadTheme(paths.DataRoot));
        _log = ActivityLog.Open(paths.DataRoot);
        var manager = _manager = Composition.CreateManager(paths, _nexus?.Logins);
        var window = new MainWindow(manager, new Dialogs.Dialogs(), null, _log, _updates, _nexus, ModStore.ReadWindow(paths.DataRoot), paths);
        window.Opened += (_, _) => _swap?.SayHello();
        return window;
    }
}
