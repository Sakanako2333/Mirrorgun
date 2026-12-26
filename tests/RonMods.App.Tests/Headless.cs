using Avalonia;
using Avalonia.Headless;
using Avalonia.Threading;

namespace RonMods.App.Tests;

/// <summary>The real application on the headless platform, drawing real pixels.</summary>
internal static class Headless
{
    public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure(() => new App())
        .UseSkia()
        .UseHarfBuzz()
        .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false });

    private static readonly Lazy<HeadlessUnitTestSession> Session = new(() => HeadlessUnitTestSession.StartNew(typeof(Headless)));

    /// <summary>Runs a test body on the UI thread. All window tests share one session, which runs them one after another.</summary>
    public static Task Run(Func<Task> body) =>
        Session.Value.Dispatch(async () => { await body(); return true; }, TestContext.Current.CancellationToken);

    /// <summary>Lets queued layout, bindings and posted view-model work finish.</summary>
    public static async Task Settle()
    {
        for (var i = 0; i < 5; i++)
        {
            Dispatcher.UIThread.RunJobs();
            await Task.Yield();
        }
        Dispatcher.UIThread.RunJobs();
    }

    public static async Task WaitFor(Func<bool> condition, string what)
    {
        for (var i = 0; i < 400; i++)
        {
            await Settle();
            if (condition()) return;
            await Task.Delay(10);
        }
        throw new TimeoutException($"timed out waiting for: {what}");
    }
}
