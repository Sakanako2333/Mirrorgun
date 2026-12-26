using System.Diagnostics;

namespace RonMods.EndToEnd.Tests;

/// <summary>
/// A second instance of the app in a process of its own, so that it can be killed like a crash or a power cut would.
/// It starts the app on a sandbox, says READY, waits for a line on its input, runs one operation and says DONE.
/// </summary>
internal sealed class ChildProcess : IAsyncDisposable
{
    public const string Switch = "--e2e-child";
    private readonly Process _process;
    private readonly Task<string> _errors;

    private ChildProcess(Process process)
    {
        _process = process;
        _errors = process.StandardError.ReadToEndAsync();
    }

    public static async Task<int> RunChildAsync(string[] args)
    {
        try
        {
            var sandbox = GameSandbox.Open(args[2]);
            // Null: the real AppPaths with the RONMODS_* variables, as when the user tries the app on a sandbox.
            await using var app = Composition.Compose(sandbox, paths: null);
            var state = await app.Manager.StartAsync(CancellationToken.None);
            if (state.Game is null) throw new InvalidOperationException("The child process did not find the sandbox game.");
            Console.WriteLine("READY");
            Console.ReadLine();
            Console.WriteLine("GO");
            if (args[1] == "restore") await app.Manager.RestoreAllAsync(null, CancellationToken.None);
            else if (args[1].StartsWith("remove:", StringComparison.Ordinal)) await app.Manager.RemoveModAsync(Guid.Parse(args[1]["remove:".Length..]), CancellationToken.None);
            else await app.Manager.ApplyAsync(null, CancellationToken.None);
            Console.WriteLine("DONE");
            return 0;
        }
        catch (Exception e)
        {
            Console.WriteLine($"FAILED {e.GetType().Name}: {e.Message.ReplaceLineEndings(" ")}");
            Console.Error.WriteLine(e);
            return 3;
        }
    }

    /// <param name="operation">"apply", "restore" or "remove:&lt;mod id&gt;".</param>
    /// <summary>Returns when the child has started the app and waits for <see cref="Go"/>.</summary>
    public static async Task<ChildProcess> StartAsync(GameSandbox sandbox, string operation)
    {
        var child = Launch(sandbox, operation);
        var line = await World.Within(child._process.StandardOutput.ReadLineAsync(World.Ct).AsTask(), "starting the child process");
        if (line != "READY") Assert.Fail($"The second process could not start the app: {line}{Environment.NewLine}{await child._errors}");
        return child;
    }

    /// <summary>Does not wait: the child is still starting, which includes recovering an interrupted run.</summary>
    public static ChildProcess Launch(GameSandbox sandbox, string operation)
    {
        var executable = Environment.ProcessPath!;
        var info = new ProcessStartInfo(executable) { RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        if (Path.GetFileNameWithoutExtension(executable).Equals("dotnet", StringComparison.OrdinalIgnoreCase)) info.ArgumentList.Add(typeof(ChildProcess).Assembly.Location);
        foreach (var argument in new[] { Switch, operation, sandbox.Root }) info.ArgumentList.Add(argument);
        foreach (var (name, value) in sandbox.EnvironmentVariables) info.Environment[name] = value;
        return new ChildProcess(Process.Start(info)!);
    }

    public void Go()
    {
        _process.StandardInput.WriteLine("go");
        _process.StandardInput.Flush();
    }

    public bool HasExited => _process.HasExited;

    /// <summary>The last line: DONE, or FAILED with the reason.</summary>
    public async Task<string> ResultAsync()
    {
        var output = await World.Within(_process.StandardOutput.ReadToEndAsync(World.Ct), "the child process", 90);
        await World.Within(_process.WaitForExitAsync(World.Ct), "the child process", 30);
        return output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).LastOrDefault() ?? "";
    }

    /// <summary>SIGKILL / TerminateProcess: no handler, no finally block, no flush.</summary>
    public async Task KillAsync()
    {
        if (!_process.HasExited) _process.Kill();
        await _process.WaitForExitAsync(World.Ct);
    }

    public async ValueTask DisposeAsync()
    {
        if (!_process.HasExited)
        {
            _process.Kill();
            await _process.WaitForExitAsync(CancellationToken.None);
        }
        _process.Dispose();
    }
}
