using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using RonMods.Contracts;
using RonMods.Control;
using RonMods.Library;

namespace RonMods.Cli;

internal enum ExecutionMode
{
    Auto,
    Pipe,
    Headless,
}

internal sealed record GlobalOptions(
    bool Json,
    ExecutionMode Mode,
    string? DataRoot,
    string? ProgramDir,
    bool ForceHeadless,
    double? TimeoutSeconds,
    bool ShowHelp,
    bool ShowVersion);

internal sealed record ParsedInvocation(
    GlobalOptions Global,
    string? WireCommand,
    JsonElement? Params,
    bool IsDryRun,
    string? HelpTopic);

internal static class Program
{
    private const int DefaultPipeConnectTimeoutMs = 300;
    private static readonly TimeSpan DefaultPingIoTimeout = TimeSpan.FromSeconds(5);

    public static async Task<int> Main(string[] args)
    {
        try
        {
            Console.OutputEncoding = Encoding.UTF8;
        }
        catch (IOException)
        {
        }

        return await RunAsync(args, Console.Out, Console.Error).ConfigureAwait(false);
    }

    internal static async Task<int> RunAsync(string[] args, TextWriter stdout, TextWriter stderr)
    {
        var wantsJsonEarly = args.Any(a => a.Equals("--json", StringComparison.OrdinalIgnoreCase));
        var requestId = Guid.NewGuid().ToString("N")[..12];

        ParsedInvocation parsed;
        try
        {
            parsed = CliParser.Parse(args);
        }
        catch (CliUsageException ex)
        {
            if (wantsJsonEarly)
            {
                var errResp = new ControlResponse(requestId, false, "cli", null, ex.Message, ex.ErrorKind);
                CliOutput.Render("cli", errResp, asJson: true, stdout, stderr);
            }
            else
            {
                stderr.WriteLine($"Error: {ex.Message}");
                stderr.WriteLine("Run 'mirrorgun-cli --help' for usage.");
            }
            return ex.ExitCode;
        }

        var global = parsed.Global;
        if (global.ShowVersion)
        {
            var version = GetVersion();
            if (global.Json)
                stdout.WriteLine(JsonSerializer.Serialize(new { version }, ControlProtocol.IndentedJson));
            else
                stdout.WriteLine($"mirrorgun-cli {version}");
            return 0;
        }

        if (global.ShowHelp || parsed.WireCommand is null)
        {
            CliHelp.Print(parsed.HelpTopic, stdout);
            return 0;
        }

        var wireCommand = parsed.WireCommand;
        using var cliPaths = CliAppPaths.Create(global.DataRoot, global.ProgramDir);
        var request = new ControlRequest(requestId, wireCommand, parsed.Params);

        TimeSpan? ioTimeout = global.TimeoutSeconds is double sec ? TimeSpan.FromSeconds(sec) : null;
        var connectTimeoutMs = global.TimeoutSeconds is double ts
            ? (int)Math.Clamp(ts * 1000.0, 50.0, DefaultPipeConnectTimeoutMs)
            : DefaultPipeConnectTimeoutMs;

        using var cts = new CancellationTokenSource();
        if (ioTimeout is TimeSpan limit)
            cts.CancelAfter(limit);

        ConsoleCancelEventHandler cancelHandler = (_, e) =>
        {
            e.Cancel = true;
            try { cts.Cancel(); }
            catch (ObjectDisposedException) { }
        };
        Console.CancelKeyPress += cancelHandler;

        try
        {
            // ping specifically tests whether the hot-reload GUI control pipe is live; never falls back to headless.
            if (wireCommand.Equals("ping", StringComparison.OrdinalIgnoreCase))
            {
                var pingResponse = await ControlPipeClient.TrySendAsync(
                    cliPaths.DataRoot,
                    request,
                    connectTimeoutMs,
                    ioTimeout ?? DefaultPingIoTimeout,
                    cts.Token).ConfigureAwait(false);

                if (pingResponse is not null)
                {
                    CliOutput.Render(wireCommand, pingResponse, global.Json, stdout, stderr);
                    return pingResponse.Ok ? 0 : 1;
                }

                var notRunning = BuildPipeNotRunningResponse(requestId, cliPaths, isExplicitPipeMode: false);
                CliOutput.Render(wireCommand, notRunning, global.Json, stdout, stderr);
                return 1;
            }

            if (global.Mode is ExecutionMode.Pipe or ExecutionMode.Auto)
            {
                var pipeResponse = await ControlPipeClient.TrySendAsync(
                    cliPaths.DataRoot,
                    request,
                    connectTimeoutMs,
                    ioTimeout,
                    cts.Token).ConfigureAwait(false);

                if (pipeResponse is not null)
                {
                    CliOutput.Render(wireCommand, pipeResponse, global.Json, stdout, stderr);
                    return pipeResponse.Ok ? 0 : 1;
                }

                if (global.Mode == ExecutionMode.Pipe)
                {
                    var notRunning = BuildPipeNotRunningResponse(requestId, cliPaths, isExplicitPipeMode: true);
                    CliOutput.Render(wireCommand, notRunning, global.Json, stdout, stderr);
                    return 1;
                }
            }

            // Headless execution (either --mode headless or --mode auto fallback when no GUI pipe is listening).
            // ModManager.StartAsync()/ModStore.Load() acquire store.lock and may perform recovery/housekeeping writes,
            // so block all headless commands while an unpatched Mirrorgun GUI is running against the default DataRoot
            // unless explicitly overridden with --force-headless.
            int? unpatchedGuiPid = null;
            string? unpatchedGuiPath = null;
            if (!cliPaths.IsDataRootRedirected && ProcessGuard.TryFindRunningGuiProcess(out var guiPid, out var guiPath))
            {
                unpatchedGuiPid = guiPid;
                unpatchedGuiPath = guiPath;

                if (!global.ForceHeadless)
                {
                    var blocked = ProcessGuard.BuildBlockedResponse(requestId, wireCommand, guiPid, guiPath);
                    CliOutput.Render(wireCommand, blocked, global.Json, stdout, stderr);
                    return 1;
                }
            }

            Language.Use(Environment.GetEnvironmentVariable("RONMODS_LANG")
                ?? ModStore.ReadLanguage(cliPaths.DataRoot)
                ?? Language.FromSystem);

            var (manager, resources) = CliComposition.CreateManager(cliPaths.Paths);
            using (resources)
            {
                await manager.StartAsync(cts.Token).ConfigureAwait(false);
                var dispatcher = new ControlDispatcher(manager, cliPaths.DataRoot, "headless", GetVersion);
                var response = await dispatcher.DispatchAsync(request, cts.Token).ConfigureAwait(false);

                if (response.Ok
                    && wireCommand.Equals("status", StringComparison.OrdinalIgnoreCase)
                    && unpatchedGuiPid is int runningPid)
                {
                    response = AnnotateStatusWithUnpatchedGui(response, runningPid, unpatchedGuiPath);
                }

                CliOutput.Render(wireCommand, response, global.Json, stdout, stderr);
                return response.Ok ? 0 : 1;
            }
        }
        catch (OperationCanceledException)
        {
            var timedOut = global.TimeoutSeconds is not null && cts.IsCancellationRequested;
            var msg = timedOut
                ? $"Operation timed out or was cancelled after {global.TimeoutSeconds}s."
                : "Operation was cancelled.";
            var fail = new ControlResponse(requestId, false, ModeLabel(global.Mode), null, msg, nameof(OperationCanceledException));
            CliOutput.Render(wireCommand, fail, global.Json, stdout, stderr);
            return 1;
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            var fail = new ControlResponse(requestId, false, ModeLabel(global.Mode), null, ex.Message, ex.GetType().Name);
            CliOutput.Render(wireCommand, fail, global.Json, stdout, stderr);
            return 1;
        }
        catch (Exception ex)
        {
            var fail = new ControlResponse(requestId, false, ModeLabel(global.Mode), null, ex.Message, ex.GetType().Name);
            CliOutput.Render(wireCommand, fail, global.Json, stdout, stderr);
            return 1;
        }
        finally
        {
            Console.CancelKeyPress -= cancelHandler;
        }
    }

    internal static string GetVersion() =>
        typeof(Program).Assembly.GetName().Version?.ToString(3) ?? "0.0.0";

    private static string ModeLabel(ExecutionMode mode) => mode switch
    {
        ExecutionMode.Pipe => "pipe",
        ExecutionMode.Headless => "headless",
        _ => "auto",
    };

    internal static ControlResponse BuildPipeNotRunningResponse(string requestId, CliAppPaths cliPaths, bool isExplicitPipeMode)
    {
        int? guiPid = null;
        string? guiPath = null;
        if (!cliPaths.IsDataRootRedirected && ProcessGuard.TryFindRunningGuiProcess(out var pid, out var exePath))
        {
            guiPid = pid;
            guiPath = exePath;
        }

        var pipeName = ControlProtocol.PipeNameFor(cliPaths.DataRoot);
        var message = guiPid is int runningPid
            ? $"Mirrorgun GUI control pipe '{pipeName}' is not running, although Mirrorgun GUI (PID {runningPid}) is running without pipe support. Upgrade to a Mirrorgun version with control pipe support or restart the GUI."
            : isExplicitPipeMode
                ? $"Mirrorgun GUI control pipe '{pipeName}' is not running (--mode pipe does not fall back to headless)."
                : $"Mirrorgun GUI control pipe '{pipeName}' is not running.";

        var data = JsonSerializer.SerializeToElement(
            new
            {
                pipeName,
                dataRoot = cliPaths.DataRoot,
                runningUnpatchedGuiPid = guiPid,
                runningUnpatchedGuiPath = guiPath,
            },
            ControlProtocol.Json);

        return new ControlResponse(requestId, false, "pipe", data, message, "PipeNotRunning");
    }

    private static ControlResponse AnnotateStatusWithUnpatchedGui(ControlResponse response, int pid, string? exePath)
    {
        if (response.Data is not { ValueKind: JsonValueKind.Object } dataObj)
            return response;

        if (JsonNode.Parse(dataObj.GetRawText()) is not JsonObject node)
            return response;

        node["runningUnpatchedGuiPid"] = pid;
        if (!string.IsNullOrWhiteSpace(exePath))
            node["runningUnpatchedGuiPath"] = exePath;

        return response with { Data = JsonSerializer.SerializeToElement(node, ControlProtocol.Json) };
    }
}

internal sealed class CliUsageException(string message, string errorKind = "InvalidArguments", int exitCode = 2) : Exception(message)
{
    public string ErrorKind { get; } = errorKind;
    public int ExitCode { get; } = exitCode;
}

/// <summary>
/// Lightweight, zero-dependency CLI argument parser supporting global options before or after subcommands.
/// </summary>
internal static class CliParser
{
    public static ParsedInvocation Parse(string[] args)
    {
        var json = false;
        var mode = ExecutionMode.Auto;
        string? dataRoot = null;
        string? programDir = null;
        var forceHeadless = false;
        double? timeoutSeconds = null;
        var showHelp = false;
        var showVersion = false;

        var remaining = new List<string>(args.Length);
        var afterDoubleDash = false;

        for (var i = 0; i < args.Length; i++)
        {
            var arg = args[i];
            if (afterDoubleDash)
            {
                remaining.Add(arg);
                continue;
            }

            if (arg == "--")
            {
                afterDoubleDash = true;
                remaining.Add(arg);
                continue;
            }

            var (optName, inlineValue) = SplitOption(arg);
            switch (optName.ToLowerInvariant())
            {
                case "--json":
                    RejectInlineValue(optName, inlineValue);
                    json = true;
                    break;
                case "--force-headless":
                    RejectInlineValue(optName, inlineValue);
                    forceHeadless = true;
                    break;
                case "--help":
                case "-h":
                    RejectInlineValue(optName, inlineValue);
                    showHelp = true;
                    break;
                case "--version":
                    RejectInlineValue(optName, inlineValue);
                    showVersion = true;
                    break;
                case "--mode":
                    mode = ParseExecutionMode(RequireValue(args, ref i, optName, inlineValue));
                    break;
                case "--data-root":
                    dataRoot = RequireValue(args, ref i, optName, inlineValue);
                    break;
                case "--program-dir":
                    programDir = RequireValue(args, ref i, optName, inlineValue);
                    break;
                case "--timeout":
                    timeoutSeconds = ParseTimeout(RequireValue(args, ref i, optName, inlineValue));
                    break;
                default:
                    remaining.Add(arg);
                    break;
            }
        }

        var global = new GlobalOptions(json, mode, dataRoot, programDir, forceHeadless, timeoutSeconds, showHelp, showVersion);
        if (showVersion)
            return new ParsedInvocation(global, null, null, false, null);

        if (remaining.Count == 0)
            return new ParsedInvocation(global with { ShowHelp = true }, null, null, false, null);

        var first = remaining[0];
        if (first.Equals("help", StringComparison.OrdinalIgnoreCase))
        {
            var topic = remaining.Count > 1 ? remaining[1].ToLowerInvariant() : null;
            return new ParsedInvocation(global with { ShowHelp = true }, null, null, false, topic);
        }

        if (showHelp)
            return new ParsedInvocation(global, null, null, false, first.ToLowerInvariant());

        if (first.StartsWith('-'))
            throw new CliUsageException($"Unknown global option '{first}'.");

        var cmd = first.ToLowerInvariant();
        var subArgs = remaining.Skip(1).ToList();

        return cmd switch
        {
            "ping" => ParseNoArgs(global, "ping", subArgs),
            "status" => ParseNoArgs(global, "status", subArgs),
            "profiles" => ParseNoArgs(global, "profiles", subArgs),
            "preview" => ParseNoArgs(global, "preview", subArgs),
            "apply" => ParseNoArgs(global, "apply", subArgs),
            "conflicts" => ParseNoArgs(global, "conflicts", subArgs),
            "health" => ParseNoArgs(global, "health", subArgs),
            "list" => ParseList(global, subArgs),
            "profile" => ParseProfile(global, subArgs),
            "profile-switch" => ParseProfileSwitch(global, subArgs),
            "profile-create" => ParseProfileCreate(global, subArgs),
            "import" => ParseImport(global, subArgs),
            "enable" => ParseToggle(global, "enable", enabled: true, subArgs),
            "disable" => ParseToggle(global, "disable", enabled: false, subArgs),
            "order" => ParseOrder(global, subArgs),
            "order-move" => ParseOrderMove(global, subArgs),
            "order-set" => ParseOrderSet(global, subArgs),
            "config" => ParseConfig(global, subArgs),
            "trust" => ParseTrust(global, subArgs),
            "remove" => ParseRemove(global, subArgs),
            "refresh" => ParseRefresh(global, subArgs),
            "launch" => ParseLaunch(global, subArgs),
            "restore" => ParseRestore(global, subArgs),
            _ => throw new CliUsageException($"Unknown command '{first}'."),
        };
    }

    private static ParsedInvocation ParseNoArgs(GlobalOptions global, string command, List<string> args)
    {
        var nonSentinel = args.Where(a => a != "--").ToList();
        if (nonSentinel.Count > 0)
            throw new CliUsageException($"Command '{command}' does not accept arguments (got '{nonSentinel[0]}').");
        return new ParsedInvocation(global, command, null, false, null);
    }

    private static ParsedInvocation ParseList(GlobalOptions global, List<string> args)
    {
        var enabledOnly = false;
        var pendingOnly = false;
        string? filter = null;

        for (var i = 0; i < args.Count; i++)
        {
            if (args[i] == "--") continue;
            var (opt, inlineVal) = SplitOption(args[i]);
            switch (opt.ToLowerInvariant())
            {
                case "--enabled-only":
                    RejectInlineValue(opt, inlineVal);
                    enabledOnly = true;
                    break;
                case "--pending-only":
                    RejectInlineValue(opt, inlineVal);
                    pendingOnly = true;
                    break;
                case "--filter":
                    filter = RequireValue(args, ref i, opt, inlineVal);
                    break;
                default:
                    throw new CliUsageException($"Unknown option or argument '{args[i]}' for 'list'.");
            }
        }

        return Make(global, "list", new ListParams(enabledOnly, pendingOnly, filter));
    }

    private static ParsedInvocation ParseProfile(GlobalOptions global, List<string> args)
    {
        if (args.Count == 0)
            throw new CliUsageException("'profile' requires a subcommand: 'switch' or 'create'.");

        var sub = args[0].ToLowerInvariant();
        var rest = args.Skip(1).ToList();
        return sub switch
        {
            "switch" => ParseProfileSwitch(global, rest),
            "create" => ParseProfileCreate(global, rest),
            _ => throw new CliUsageException($"Unknown 'profile' subcommand '{args[0]}'. Expected 'switch' or 'create'."),
        };
    }

    private static ParsedInvocation ParseProfileSwitch(GlobalOptions global, List<string> args)
    {
        var apply = false;
        var positionals = new List<string>();
        var literal = false;

        for (var i = 0; i < args.Count; i++)
        {
            if (!literal && args[i] == "--") { literal = true; continue; }
            if (!literal && args[i].StartsWith('-'))
            {
                var (opt, inlineVal) = SplitOption(args[i]);
                if (opt.Equals("--apply", StringComparison.OrdinalIgnoreCase))
                {
                    RejectInlineValue(opt, inlineVal);
                    apply = true;
                    continue;
                }
                throw new CliUsageException($"Unknown option '{args[i]}' for 'profile switch'.");
            }
            positionals.Add(args[i]);
        }

        if (positionals.Count != 1)
            throw new CliUsageException("'profile switch' requires exactly one <name-or-id> argument.");

        return Make(global, "profile-switch", new ProfileSwitchParams(positionals[0], apply));
    }

    private static ParsedInvocation ParseProfileCreate(GlobalOptions global, List<string> args)
    {
        var copy = false;
        var noSwitch = false;
        var positionals = new List<string>();
        var literal = false;

        for (var i = 0; i < args.Count; i++)
        {
            if (!literal && args[i] == "--") { literal = true; continue; }
            if (!literal && args[i].StartsWith('-'))
            {
                var (opt, inlineVal) = SplitOption(args[i]);
                switch (opt.ToLowerInvariant())
                {
                    case "--copy":
                        RejectInlineValue(opt, inlineVal);
                        copy = true;
                        break;
                    case "--no-switch":
                        RejectInlineValue(opt, inlineVal);
                        noSwitch = true;
                        break;
                    default:
                        throw new CliUsageException($"Unknown option '{args[i]}' for 'profile create'.");
                }
                continue;
            }
            positionals.Add(args[i]);
        }

        if (positionals.Count != 1)
            throw new CliUsageException("'profile create' requires exactly one <name> argument.");

        return Make(global, "profile-create", new ProfileCreateParams(positionals[0], CopyCurrent: copy, SwitchTo: !noSwitch));
    }

    private static ParsedInvocation ParseImport(GlobalOptions global, List<string> args)
    {
        var paths = new List<string>();
        string? name = null;
        var asMode = "auto";
        string? replaceMod = null;
        string? patchOf = null;
        var disabled = false;
        var apply = false;
        var dryRun = false;
        var trustDll = false;
        var trustBankLoader = false;
        var trustReShade = false;
        var useBundledLoader = false;
        var confirmDeleteAdded = false;
        Dictionary<string, List<string>>? options = null;
        Dictionary<string, string>? voices = null;
        var literal = false;

        for (var i = 0; i < args.Count; i++)
        {
            if (!literal && args[i] == "--") { literal = true; continue; }
            if (!literal && args[i].StartsWith('-'))
            {
                var (opt, inlineVal) = SplitOption(args[i]);
                switch (opt.ToLowerInvariant())
                {
                    case "--name":
                        name = RequireValue(args, ref i, opt, inlineVal);
                        break;
                    case "--as":
                        asMode = RequireValue(args, ref i, opt, inlineVal).Trim().ToLowerInvariant();
                        if (asMode is not ("auto" or "new" or "update" or "patch"))
                            throw new CliUsageException($"Invalid value '{asMode}' for --as. Expected: auto, new, update, or patch.");
                        break;
                    case "--replace":
                        replaceMod = RequireValue(args, ref i, opt, inlineVal);
                        break;
                    case "--patch-of":
                        patchOf = RequireValue(args, ref i, opt, inlineVal);
                        break;
                    case "--disabled":
                        RejectInlineValue(opt, inlineVal);
                        disabled = true;
                        break;
                    case "--apply":
                        RejectInlineValue(opt, inlineVal);
                        apply = true;
                        break;
                    case "--dry-run":
                        RejectInlineValue(opt, inlineVal);
                        dryRun = true;
                        break;
                    case "--trust-dll":
                        RejectInlineValue(opt, inlineVal);
                        trustDll = true;
                        break;
                    case "--trust-bank-loader":
                        RejectInlineValue(opt, inlineVal);
                        trustBankLoader = true;
                        break;
                    case "--trust-reshade":
                        RejectInlineValue(opt, inlineVal);
                        trustReShade = true;
                        break;
                    case "--use-bundled-loader":
                        RejectInlineValue(opt, inlineVal);
                        useBundledLoader = true;
                        break;
                    case "--confirm-delete-added":
                        RejectInlineValue(opt, inlineVal);
                        confirmDeleteAdded = true;
                        break;
                    case "--option":
                    {
                        var spec = RequireValue(args, ref i, opt, inlineVal);
                        var eq = spec.IndexOf('=');
                        if (eq <= 0)
                            throw new CliUsageException($"Invalid --option '{spec}'. Expected <choiceId>=<opt1,opt2>.");
                        var choiceId = spec[..eq].Trim();
                        var rhs = spec[(eq + 1)..];
                        if (choiceId.Length == 0)
                            throw new CliUsageException($"Invalid --option '{spec}'. choiceId cannot be empty.");
                        options ??= new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
                        if (!options.TryGetValue(choiceId, out var list))
                        {
                            list = [];
                            options[choiceId] = list;
                        }
                        if (rhs.Length > 0)
                        {
                            foreach (var part in rhs.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
                            {
                                if (!list.Contains(part, StringComparer.OrdinalIgnoreCase))
                                    list.Add(part);
                            }
                        }
                        break;
                    }
                    case "--voice":
                    {
                        var spec = RequireValue(args, ref i, opt, inlineVal);
                        var eq = spec.IndexOf('=');
                        if (eq <= 0)
                            throw new CliUsageException($"Invalid --voice '{spec}'. Expected <questionId>=<charFolder>.");
                        var questionId = spec[..eq].Trim();
                        var charFolder = spec[(eq + 1)..].Trim();
                        if (questionId.Length == 0)
                            throw new CliUsageException($"Invalid --voice '{spec}'. questionId cannot be empty.");
                        voices ??= new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                        voices[questionId] = charFolder;
                        break;
                    }
                    default:
                        throw new CliUsageException($"Unknown option '{args[i]}' for 'import'.");
                }
                continue;
            }

            paths.Add(NormalizeImportPath(args[i]));
        }

        if (paths.Count == 0)
            throw new CliUsageException("'import' requires at least one <path> argument.");

        IReadOnlyDictionary<string, IReadOnlyList<string>>? optionMap = options is null
            ? null
            : options.ToDictionary(kv => kv.Key, kv => (IReadOnlyList<string>)kv.Value, StringComparer.OrdinalIgnoreCase);

        var dto = new ImportParams(
            Paths: paths,
            Name: name,
            Mode: asMode,
            ReplaceMod: replaceMod,
            PatchOf: patchOf,
            Disabled: disabled,
            Apply: apply,
            DryRun: dryRun,
            TrustDll: trustDll,
            TrustBankLoader: trustBankLoader,
            TrustReShade: trustReShade,
            UseBundledLoader: useBundledLoader,
            Options: optionMap,
            Voices: voices,
            ConfirmDeleteAdded: confirmDeleteAdded);

        return Make(global, "import", dto, isDryRun: dryRun);
    }

    private static ParsedInvocation ParseToggle(GlobalOptions global, string command, bool enabled, List<string> args)
    {
        var apply = false;
        var mods = new List<string>();
        var literal = false;

        for (var i = 0; i < args.Count; i++)
        {
            if (!literal && args[i] == "--") { literal = true; continue; }
            if (!literal && args[i].StartsWith('-'))
            {
                var (opt, inlineVal) = SplitOption(args[i]);
                if (opt.Equals("--apply", StringComparison.OrdinalIgnoreCase))
                {
                    RejectInlineValue(opt, inlineVal);
                    apply = true;
                    continue;
                }
                throw new CliUsageException($"Unknown option '{args[i]}' for '{command}'.");
            }
            mods.Add(args[i]);
        }

        if (mods.Count == 0)
            throw new CliUsageException($"'{command}' requires at least one <mod> argument.");

        return Make(global, command, new ToggleModsParams(mods, enabled, apply));
    }

    private static ParsedInvocation ParseOrder(GlobalOptions global, List<string> args)
    {
        if (args.Count == 0)
            throw new CliUsageException("'order' requires a subcommand: 'move' or 'set'.");

        var sub = args[0].ToLowerInvariant();
        var rest = args.Skip(1).ToList();
        return sub switch
        {
            "move" => ParseOrderMove(global, rest),
            "set" => ParseOrderSet(global, rest),
            _ => throw new CliUsageException($"Unknown 'order' subcommand '{args[0]}'. Expected 'move' or 'set'."),
        };
    }

    private static ParsedInvocation ParseOrderMove(GlobalOptions global, List<string> args)
    {
        string? higherThan = null;
        string? lowerThan = null;
        var highest = false;
        var lowest = false;
        var apply = false;
        var positionals = new List<string>();
        var literal = false;

        for (var i = 0; i < args.Count; i++)
        {
            if (!literal && args[i] == "--") { literal = true; continue; }
            if (!literal && args[i].StartsWith('-'))
            {
                var (opt, inlineVal) = SplitOption(args[i]);
                switch (opt.ToLowerInvariant())
                {
                    case "--higher-than":
                        higherThan = RequireValue(args, ref i, opt, inlineVal);
                        break;
                    case "--lower-than":
                        lowerThan = RequireValue(args, ref i, opt, inlineVal);
                        break;
                    case "--highest":
                        RejectInlineValue(opt, inlineVal);
                        highest = true;
                        break;
                    case "--lowest":
                        RejectInlineValue(opt, inlineVal);
                        lowest = true;
                        break;
                    case "--apply":
                        RejectInlineValue(opt, inlineVal);
                        apply = true;
                        break;
                    default:
                        throw new CliUsageException($"Unknown option '{args[i]}' for 'order move'.");
                }
                continue;
            }
            positionals.Add(args[i]);
        }

        if (positionals.Count != 1)
            throw new CliUsageException("'order move' requires exactly one <mod> argument.");

        var placements = (highest ? 1 : 0) + (lowest ? 1 : 0) + (higherThan is not null ? 1 : 0) + (lowerThan is not null ? 1 : 0);
        if (placements != 1)
            throw new CliUsageException("'order move' requires exactly one of: --higher-than <target>, --lower-than <target>, --highest, or --lowest.");

        return Make(global, "order-move", new OrderMoveParams(positionals[0], higherThan, lowerThan, highest, lowest, apply));
    }

    private static ParsedInvocation ParseOrderSet(GlobalOptions global, List<string> args)
    {
        var apply = false;
        var mods = new List<string>();
        var literal = false;

        for (var i = 0; i < args.Count; i++)
        {
            if (!literal && args[i] == "--") { literal = true; continue; }
            if (!literal && args[i].StartsWith('-'))
            {
                var (opt, inlineVal) = SplitOption(args[i]);
                if (opt.Equals("--apply", StringComparison.OrdinalIgnoreCase))
                {
                    RejectInlineValue(opt, inlineVal);
                    apply = true;
                    continue;
                }
                throw new CliUsageException($"Unknown option '{args[i]}' for 'order set'.");
            }
            mods.Add(args[i]);
        }

        if (mods.Count == 0)
            throw new CliUsageException("'order set' requires at least one <mod> argument (lowest priority first).");

        return Make(global, "order-set", new OrderSetParams(mods, apply));
    }

    private static ParsedInvocation ParseConfig(GlobalOptions global, List<string> args)
    {
        var apply = false;
        var positionals = new List<string>();
        var literal = false;

        for (var i = 0; i < args.Count; i++)
        {
            if (!literal && args[i] == "--") { literal = true; continue; }
            if (!literal && args[i].StartsWith('-'))
            {
                var (opt, inlineVal) = SplitOption(args[i]);
                if (opt.Equals("--apply", StringComparison.OrdinalIgnoreCase))
                {
                    RejectInlineValue(opt, inlineVal);
                    apply = true;
                    continue;
                }
                throw new CliUsageException($"Unknown option '{args[i]}' for 'config'.");
            }
            positionals.Add(args[i]);
        }

        if (positionals.Count < 3)
            throw new CliUsageException("'config' requires <mod> <choiceId> <opt1> [opt2 ...].");

        var optionIds = positionals.Count == 3 && string.IsNullOrEmpty(positionals[2])
            ? Array.Empty<string>()
            : positionals.Skip(2).ToArray();

        return Make(global, "config", new ConfigParams(positionals[0], positionals[1], optionIds, apply));
    }

    private static ParsedInvocation ParseTrust(GlobalOptions global, List<string> args)
    {
        var enable = false;
        var apply = false;
        var mods = new List<string>();
        var literal = false;

        for (var i = 0; i < args.Count; i++)
        {
            if (!literal && args[i] == "--") { literal = true; continue; }
            if (!literal && args[i].StartsWith('-'))
            {
                var (opt, inlineVal) = SplitOption(args[i]);
                switch (opt.ToLowerInvariant())
                {
                    case "--enable":
                        RejectInlineValue(opt, inlineVal);
                        enable = true;
                        break;
                    case "--apply":
                        RejectInlineValue(opt, inlineVal);
                        apply = true;
                        break;
                    default:
                        throw new CliUsageException($"Unknown option '{args[i]}' for 'trust'.");
                }
                continue;
            }
            mods.Add(args[i]);
        }

        if (mods.Count == 0)
            throw new CliUsageException("'trust' requires at least one <mod> argument.");

        return Make(global, "trust", new TrustModsParams(mods, enable, apply));
    }

    private static ParsedInvocation ParseRemove(GlobalOptions global, List<string> args)
    {
        var confirmDeleteAdded = false;
        var apply = false;
        var positionals = new List<string>();
        var literal = false;

        for (var i = 0; i < args.Count; i++)
        {
            if (!literal && args[i] == "--") { literal = true; continue; }
            if (!literal && args[i].StartsWith('-'))
            {
                var (opt, inlineVal) = SplitOption(args[i]);
                switch (opt.ToLowerInvariant())
                {
                    case "--confirm-delete-added":
                        RejectInlineValue(opt, inlineVal);
                        confirmDeleteAdded = true;
                        break;
                    case "--apply":
                        RejectInlineValue(opt, inlineVal);
                        apply = true;
                        break;
                    default:
                        throw new CliUsageException($"Unknown option '{args[i]}' for 'remove'.");
                }
                continue;
            }
            positionals.Add(args[i]);
        }

        if (positionals.Count != 1)
            throw new CliUsageException("'remove' requires exactly one <mod> argument.");

        return Make(global, "remove", new RemoveModParams(positionals[0], confirmDeleteAdded, apply));
    }

    private static ParsedInvocation ParseRefresh(GlobalOptions global, List<string> args)
    {
        var waitConflicts = false;
        foreach (var arg in args)
        {
            if (arg == "--") continue;
            var (opt, inlineVal) = SplitOption(arg);
            if (opt.Equals("--wait-conflicts", StringComparison.OrdinalIgnoreCase))
            {
                RejectInlineValue(opt, inlineVal);
                waitConflicts = true;
                continue;
            }
            throw new CliUsageException($"Unknown option or argument '{arg}' for 'refresh'.");
        }

        return Make(global, "refresh", new RefreshParams(waitConflicts));
    }

    private static ParsedInvocation ParseLaunch(GlobalOptions global, List<string> args)
    {
        var noApply = false;
        foreach (var arg in args)
        {
            if (arg == "--") continue;
            var (opt, inlineVal) = SplitOption(arg);
            if (opt.Equals("--no-apply", StringComparison.OrdinalIgnoreCase))
            {
                RejectInlineValue(opt, inlineVal);
                noApply = true;
                continue;
            }
            throw new CliUsageException($"Unknown option or argument '{arg}' for 'launch'.");
        }

        return Make(global, "launch", new LaunchParams(noApply));
    }

    private static ParsedInvocation ParseRestore(GlobalOptions global, List<string> args)
    {
        var confirm = false;
        foreach (var arg in args)
        {
            if (arg == "--") continue;
            var (opt, inlineVal) = SplitOption(arg);
            if (opt.Equals("--confirm", StringComparison.OrdinalIgnoreCase))
            {
                RejectInlineValue(opt, inlineVal);
                confirm = true;
                continue;
            }
            throw new CliUsageException($"Unknown option or argument '{arg}' for 'restore'.");
        }

        if (!confirm)
            throw new CliUsageException(
                "Restore removes all managed mods from the game folder. Re-run with --confirm to proceed.",
                errorKind: "ConfirmationRequired",
                exitCode: 1);

        return Make(global, "restore", new RestoreParams(Confirm: true));
    }

    private static ParsedInvocation Make<T>(GlobalOptions global, string command, T payload, bool isDryRun = false) =>
        new(global, command, JsonSerializer.SerializeToElement(payload, ControlProtocol.Json), isDryRun, null);

    private static (string Name, string? Value) SplitOption(string arg)
    {
        if (!arg.StartsWith("--", StringComparison.Ordinal))
            return (arg, null);
        var eq = arg.IndexOf('=');
        return eq > 2 ? (arg[..eq], arg[(eq + 1)..]) : (arg, null);
    }

    private static void RejectInlineValue(string optName, string? inlineValue)
    {
        if (inlineValue is not null)
            throw new CliUsageException($"Flag '{optName}' does not take a value.");
    }

    private static string RequireValue(IReadOnlyList<string> args, ref int index, string optName, string? inlineValue)
    {
        if (inlineValue is not null)
            return inlineValue;
        if (index + 1 >= args.Count)
            throw new CliUsageException($"Option '{optName}' requires a value.");
        return args[++index];
    }

    private static ExecutionMode ParseExecutionMode(string value) => value.Trim().ToLowerInvariant() switch
    {
        "auto" => ExecutionMode.Auto,
        "pipe" => ExecutionMode.Pipe,
        "headless" => ExecutionMode.Headless,
        _ => throw new CliUsageException($"Invalid --mode '{value}'. Expected: auto, pipe, or headless."),
    };

    private const double MaxTimeoutSeconds = 86400;

    private static double ParseTimeout(string value)
    {
        if (!double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var seconds)
            || !double.IsFinite(seconds)
            || seconds <= 0
            || seconds > MaxTimeoutSeconds)
        {
            throw new CliUsageException($"Invalid --timeout '{value}'. Expected a number of seconds in (0, {MaxTimeoutSeconds}].");
        }
        return seconds;
    }

    private static string NormalizeImportPath(string rawPath)
    {
        if (string.IsNullOrWhiteSpace(rawPath))
            throw new CliUsageException("Import path cannot be empty.");
        try
        {
            // Resolve relative to CLI's working directory so GUI pipe receives an unambiguous absolute path.
            return Path.GetFullPath(rawPath.Trim());
        }
        catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException)
        {
            throw new CliUsageException($"Invalid import path '{rawPath}': {e.Message}");
        }
    }
}

internal static class CliHelp
{
    public static void Print(string? topic, TextWriter w)
    {
        if (!string.IsNullOrWhiteSpace(topic))
        {
            var specific = topic.ToLowerInvariant() switch
            {
                "import" =>
                    """
                    Usage: mirrorgun-cli import <path1> [path2 ...] [options]

                    Options:
                      --name <name>                     Override imported mod name
                      --as auto|new|update|patch        Import resolution mode (default: auto)
                      --replace <mod>                   Explicit mod to update (used with --as update)
                      --patch-of <mod>                  Explicit base mod (used with --as patch)
                      --disabled                        Import disabled in active profile
                      --apply                           Apply changes to game folder after import
                      --dry-run                         Inspect archive/options without writing anything
                      --trust-dll                       Explicitly trust native game DLLs
                      --trust-bank-loader               Explicitly trust ronbank archive
                      --trust-reshade                   Explicitly trust ReShade archive
                      --use-bundled-loader              Adopt bundled UE4SS loader if offered
                      --option <choiceId>=<opt1,opt2>   Select variant option(s) (repeatable)
                      --voice <questionId>=<charFolder> Select voice character folder (repeatable)
                      --confirm-delete-added            Confirm deleting user-added files on update
                    """,
                "order" or "order-move" or "order-set" =>
                    """
                    Usage:
                      mirrorgun-cli order move <mod> (--higher-than <target> | --lower-than <target> | --highest | --lowest) [--apply]
                      mirrorgun-cli order set <mod1> <mod2> ... [--apply]

                    Note: Order is lowest priority first (last mod wins conflicts).
                    """,
                "profile" or "profile-switch" or "profile-create" =>
                    """
                    Usage:
                      mirrorgun-cli profile switch <name-or-id> [--apply]
                      mirrorgun-cli profile create <name> [--copy] [--no-switch]
                    """,
                _ => null,
            };

            if (specific is not null)
            {
                w.WriteLine(specific);
                return;
            }
        }

        w.WriteLine(
            """
            mirrorgun-cli - Headless & hot-reload CLI for Mirrorgun (Ready or Not Mod Manager)

            Usage:
              mirrorgun-cli [global-options] <command> [command-options]

            Global Options:
              --json                            Output indented ControlResponse JSON
              --mode auto|pipe|headless         Transport mode (default: auto)
              --data-root <dir>                 Override DataRoot (sets RONMODS_DATA)
              --program-dir <dir>               Override Mirrorgun folder (sets RONMODS_PROGRAM)
              --force-headless                  Allow headless execution even if unpatched GUI runs
              --timeout <sec>                   Operation and pipe I/O timeout in seconds
              -h, --help                        Show help
              --version                         Show CLI version

            Commands:
              ping                              Check whether hot-reload GUI control pipe is live
              status                            Show game, library, profile, tools, and sync state
              list [--enabled-only] [--pending-only] [--filter <text>]
              profiles                          List all profiles
              profile switch <name-or-id> [--apply]
              profile create <name> [--copy] [--no-switch]
              import <path1> [path2 ...] [--name <name>] [--as auto|new|update|patch]
                     [--replace <mod>] [--patch-of <mod>] [--disabled] [--apply] [--dry-run]
                     [--trust-dll] [--trust-bank-loader] [--trust-reshade] [--use-bundled-loader]
                     [--option <choiceId>=<opt1,opt2>]... [--voice <questionId>=<charFolder>]...
                     [--confirm-delete-added]
              enable <mod1> [mod2 ...] [--apply]
              disable <mod1> [mod2 ...] [--apply]
              order move <mod> (--higher-than <target> | --lower-than <target> | --highest | --lowest) [--apply]
              order set <mod1> <mod2> ... [--apply]
              config <mod> <choiceId> <opt1> [opt2 ...] [--apply]
              trust <mod1> [mod2 ...] [--enable] [--apply]
              remove <mod> [--confirm-delete-added] [--apply]
              preview                           Preview pending deployment steps
              apply                             Apply pending changes to the game folder
              refresh [--wait-conflicts]        Re-scan library, game folder, and conflicts
              conflicts                         Show active pak/file conflicts
              health                            Run read-only health check
              launch [--no-apply]               Apply pending changes (unless --no-apply) and launch game
              restore --confirm                 Remove all managed mods and switch to Vanilla profile
            """);
    }
}
