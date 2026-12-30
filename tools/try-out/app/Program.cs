using System.Reflection;
using Avalonia;
using RonMods.App;

namespace RonMods.SandboxTool;

/// <summary>Without arguments the window of the sandbox. It starts this same file again with <see cref="Play"/>, and that is Mirrorgun, on the made-up game.</summary>
internal static class Program
{
    public const string Play = "--mirrorgun";
    private static FileStream? _running;

    [STAThread]
    public static int Main(string[] args)
    {
        var folder = Path.GetDirectoryName(Environment.ProcessPath)!;
        var box = new Box(Path.Combine(folder, SandboxStart.FolderName));
        if (args is [Play, ..])
        {
            // Whatever the file is called by now, the real data stays out of it.
            if (SandboxStart.Variables(Path.Combine(folder, SandboxStart.ProgramName)) is not { Count: > 0 } variables) return 1;
            foreach (var (name, value) in variables) Environment.SetEnvironmentVariable(name, value);
            _running = box.NoteRunning();
            RonMods.App.Program.Main(args[1..]);
            _running?.Dispose();
            return 0;
        }
        // For checks without a screen: --prepare <preset>, --compare <file for the result>.
        if (args is ["--prepare", var key])
        {
            using var scenes = Scenes()!;
            box.Reset(Preset.All.Single(p => p.Key == key), scenes);
            return 0;
        }
        if (args is ["--compare", var file])
        {
            var result = Comparison.Of(box);
            File.WriteAllText(file, result.ToString());
            return result.IsFine ? 0 : 2;
        }
        AppBuilder.Configure(() => new RonMods.App.App { CreateMainWindow = () => new SandboxWindow(new SandboxViewModel(box, Scenes, Start)) }).UsePlatformDetect().LogToTrace()
            .StartWithClassicDesktopLifetime(args);
        return 0;
    }

    private static Stream? Scenes() => Assembly.GetExecutingAssembly().GetManifestResourceStream("scenes.zip");

    private static void Start() => System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(Environment.ProcessPath!, [Play]) { UseShellExecute = false })?.Dispose();
}
