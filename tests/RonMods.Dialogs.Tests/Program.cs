namespace RonMods.Dialogs.Tests;

internal static class Program
{
    public static int Main(string[] args)
    {
        if (args.Length >= 2 && args[0] == "--gallery") return Gallery.Run(args[1], args.Length > 2 ? args[2] : null);
        if (args.Length >= 2 && args[0] == "--keys") return DevTools.Keys(args[1]);
        if (args.Any(a => a is "--server" or "--internal-msbuild-node"))
            return Xunit.MicrosoftTestingPlatform.TestPlatformTestFramework.RunAsync(args, SelfRegisteredExtensions.AddSelfRegisteredExtensions).GetAwaiter().GetResult();
        return Xunit.Runner.InProc.SystemConsole.ConsoleRunner.Run(args).GetAwaiter().GetResult();
    }
}
