using Avalonia;
using Avalonia.Controls;
using RonMods.App.Demo;
using RonMods.Contracts;
using RonMods.Game;
using RonMods.Library;
using RonMods.Updates;

namespace RonMods.App;

internal static class Program
{
    private static ActivityLog? _log;

    [STAThread]
    public static void Main(string[] args)
    {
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
        // Only the published program replaces itself, and only after the player pressed the button.
        var swap = !demo && paths.ProgramFolder is { } folder ? new ProgramSwap(paths.DataRoot, folder) : null;
        var start = swap?.OnStart(args) ?? UpdateStart.Nothing;
        _swap = swap;
        if (!demo) _updates = new ProgramUpdates(paths.DataRoot, paths.ProgramFolder, start);
        BuildAvaloniaApp(demo).StartWithClassicDesktopLifetime(args);
        if (_updates is not { InstallAfterExit: true } || swap is null || swap.Install(_updates.Ready?.Version)) return;
        // It did not work out and the old program is in its place again; the player asked for a restart, so there is one.
        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(swap.Usable) { UseShellExecute = false }); }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException) { _log?.Write($"没能重新打开：{e.Message}"); } // zh only
    }

    private static ProgramUpdates? _updates;
    private static ProgramSwap? _swap;

    /// <summary>Also the entry point of the XAML previewer, which must not touch real data: it gets the demo.</summary>
    public static AppBuilder BuildAvaloniaApp() => BuildAvaloniaApp(demo: true);

    private static AppBuilder BuildAvaloniaApp(bool demo) =>
        AppBuilder.Configure(() => new App { CreateMainWindow = () => CreateMainWindow(demo) }).UsePlatformDetect().LogToTrace();

    private static Window CreateMainWindow(bool demo)
    {
        if (demo) return new MainWindow(new DemoManager(), new DemoDialogs(), new DemoPageOpener());
        var paths = new AppPaths();
        ThemeChoice.Show(ModStore.ReadTheme(paths.DataRoot));
        _log = ActivityLog.Open(paths.DataRoot);
        var window = new MainWindow(Composition.CreateManager(paths), new Dialogs.Dialogs(), null, _log, _updates, VortexClient.Local(), new GameLocator(paths).Launch);
        window.Opened += (_, _) => _swap?.SayHello();
        return window;
    }
}
