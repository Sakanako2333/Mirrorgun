namespace RonMods.App.Tests;

internal static class Program
{
    public static int Main(string[] args)
    {
        if (args.Length >= 2 && args[0] == "--motion") return MotionRun.Run(args[1]);
        if (args.Length >= 2 && args[0] == "--gallery") return Gallery.Run(args[1], args.Length > 2 ? args[2] : null);
        if (args is ["--look"]) return LookRun.RunAsync().GetAwaiter().GetResult();
        if (args is ["--real", var downloads, var pictures]) return RealRun.Run(downloads, pictures);
        if (args.Any(a => a is "--server" or "--internal-msbuild-node"))
            return Xunit.MicrosoftTestingPlatform.TestPlatformTestFramework.RunAsync(args, SelfRegisteredExtensions.AddSelfRegisteredExtensions).GetAwaiter().GetResult();
        return Xunit.Runner.InProc.SystemConsole.ConsoleRunner.Run(args).GetAwaiter().GetResult();
    }
}
