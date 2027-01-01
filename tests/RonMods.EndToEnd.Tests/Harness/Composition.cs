using System.Reflection;

namespace RonMods.EndToEnd.Tests;

/// <summary>A class from the table in docs/开发约定.md is missing or does not have the agreed shape.</summary>
internal sealed class CompositionException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>One row of the conventions table: project, class, constructor parameters, and the contract it implements.</summary>
internal sealed record ConventionRow(string Assembly, string ClassName, Type Contract, params Type[] Parameters);

/// <summary>The object graph of one running app.</summary>
internal sealed record Composed(
    IAppPaths Paths,
    GuardedGameLocator Locator,
    IEnvironmentInspector Inspector,
    IArchiveService Archives,
    IPackageAnalyzer Analyzer,
    IPakReader PakReader,
    IPakPriority Priority,
    IConflictDetector Conflicts,
    ILoadOrderPlanner Planner,
    IModStore Store,
    IDeploymentEngineFactory Engines,
    IGroupStore Groups,
    IModPackService Packs,
    FakeNexus Nexus,
    IModManager Manager) : IAsyncDisposable
{
    /// <summary>Lets go of everything a closed app would let go of (open files, locks), newest object first.</summary>
    public async ValueTask DisposeAsync()
    {
        foreach (var part in new object[] { Manager, Packs, Groups, Engines, Store, Planner, Conflicts, Priority, PakReader, Analyzer, Archives, Inspector, Locator.Real, Paths })
        {
            if (part is IAsyncDisposable asyncDisposable) await asyncDisposable.DisposeAsync();
            else if (part is IDisposable disposable) disposable.Dispose();
        }
    }
}

/// <summary>
/// Builds the app from the real classes, exactly as the table in docs/开发约定.md lists them. The classes are looked up
/// by name at run time: their namespaces are not part of the agreement, and a module that is missing or has drifted
/// from the table then shows up as a clear failure of the scenarios that need it instead of a build that does not start.
/// </summary>
internal static class Composition
{
    public static IReadOnlyList<ConventionRow> Table { get; } =
    [
        new("RonMods.Game", "AppPaths", typeof(IAppPaths)),
        new("RonMods.Game", "GameLocator", typeof(IGameLocator), typeof(IAppPaths)),
        new("RonMods.Game", "EnvironmentInspector", typeof(IEnvironmentInspector)),
        new("RonMods.Archives", "ArchiveService", typeof(IArchiveService)),
        new("RonMods.Analysis", "PackageAnalyzer", typeof(IPackageAnalyzer)),
        new("RonMods.Paks", "PakReader", typeof(IPakReader)),
        new("RonMods.Paks", "PakPriority", typeof(IPakPriority)),
        new("RonMods.Paks", "ConflictDetector", typeof(IConflictDetector), typeof(IPakPriority)),
        new("RonMods.Paks", "LoadOrderPlanner", typeof(ILoadOrderPlanner), typeof(IPakPriority)),
        new("RonMods.Deployment", "DeploymentEngineFactory", typeof(IDeploymentEngineFactory), typeof(string)),
        new("RonMods.Library", "ModStore", typeof(IModStore), typeof(IAppPaths)),
        new("RonMods.Groups", "GroupStore", typeof(IGroupStore), typeof(IAppPaths)),
        new("RonMods.Groups", "ModPackService", typeof(IModPackService)),
        new("RonMods.Game", "StockFileWatch", typeof(IStockFileWatch), typeof(IAppPaths)),
        new("RonMods.Nexus", "NexusClient", typeof(INexusClient), typeof(IAppPaths)),
        new("RonMods.Manager", "ModManager", typeof(IModManager),
            typeof(IGameLocator), typeof(IEnvironmentInspector), typeof(IArchiveService), typeof(IPackageAnalyzer), typeof(IPakReader),
            typeof(IPakPriority), typeof(IConflictDetector), typeof(ILoadOrderPlanner), typeof(IModStore), typeof(IDeploymentEngineFactory),
            typeof(IGroupStore), typeof(IModPackService), typeof(INexusClient), typeof(IStockFileWatch)),
    ];

    /// <summary>Where the deployment engine keeps its journal: below the app's data folder, never inside the library.</summary>
    public static string StateFolder(IAppPaths paths) => Path.Combine(paths.DataRoot, "deploy");

    /// <param name="paths">
    /// Null uses the real AppPaths, which reads the RONMODS_* variables of the process; that is only right in a process
    /// started for one sandbox. Scenarios that share the test process pass the sandbox's paths instead.
    /// </param>
    public static Composed Compose(GameSandbox sandbox, IAppPaths? paths)
    {
#if E2E_CONTRACTS_ONLY
        Assert.Skip("Built with E2eContractsOnly=true: the real modules are not referenced, so no scenario can run.");
#endif
        paths ??= New<IAppPaths>("RonMods.Game", "AppPaths");
        var locator = new GuardedGameLocator(New<IGameLocator>("RonMods.Game", "GameLocator", paths), sandbox);
        var inspector = New<IEnvironmentInspector>("RonMods.Game", "EnvironmentInspector", paths);
        var archives = New<IArchiveService>("RonMods.Archives", "ArchiveService");
        var analyzer = New<IPackageAnalyzer>("RonMods.Analysis", "PackageAnalyzer");
        var pakReader = New<IPakReader>("RonMods.Paks", "PakReader");
        var priority = New<IPakPriority>("RonMods.Paks", "PakPriority");
        var conflicts = New<IConflictDetector>("RonMods.Paks", "ConflictDetector", priority);
        var planner = New<ILoadOrderPlanner>("RonMods.Paks", "LoadOrderPlanner", priority);
        var engines = New<IDeploymentEngineFactory>("RonMods.Deployment", "DeploymentEngineFactory", StateFolder(paths));
        var store = New<IModStore>("RonMods.Library", "ModStore", paths);
        var groups = New<IGroupStore>("RonMods.Groups", "GroupStore", paths);
        var packs = New<IModPackService>("RonMods.Groups", "ModPackService");
        // The real client is only checked for its shape (see Table): scenarios never use the network.
        var nexus = new FakeNexus(paths.DataRoot);
        var manager = New<IModManager>("RonMods.Manager", "ModManager",
            locator, inspector, archives, analyzer, pakReader, priority, conflicts, planner, store, engines, groups, packs, nexus, New<IStockFileWatch>("RonMods.Game", "StockFileWatch", paths),
            // Neither goes online before somebody asks for a download, which no scenario does.
            New<IUe4ssDownload>("RonMods.Nexus", "Ue4ssDownload"), New<IRonbankDownload>("RonMods.Nexus", "RonbankDownload"), New<IGameLogs>("RonMods.Game", "GameLogReader", Path.Combine(paths.DataRoot, "logs", "game")),
            Environment.GetEnvironmentVariable("RONMODS_SHADERS") is null ? new OfflineShaders(New<IReShadeSetup>("RonMods.Nexus", "ReShadeSetup")) : New<IReShadeSetup>("RonMods.Nexus", "ReShadeSetup"));
        return new Composed(paths, locator, inspector, archives, analyzer, pakReader, priority, conflicts, planner, store, engines, groups, packs, nexus, manager);
    }

    /// <summary>Creates <paramref name="className"/> from <paramref name="assemblyName"/> the way "new X(args)" would.</summary>
    public static T New<T>(string assemblyName, string className, params object[] arguments) where T : class
    {
        var type = FindType(assemblyName, className);
        if (!typeof(T).IsAssignableFrom(type))
            throw new CompositionException($"{type.FullName} ({assemblyName}) does not implement {typeof(T).Name}.");
        var constructor = FindConstructor(type, [.. arguments.Select(a => a.GetType())], exact: false)
            ?? throw new CompositionException(
                $"{type.FullName} has no public constructor that accepts ({string.Join(", ", arguments.Select(a => a.GetType().Name))}). " +
                $"It has: {Describe(type)}.");
        var values = constructor.GetParameters().Select((p, i) => i < arguments.Length ? arguments[i] : p.DefaultValue).ToArray();
        try
        {
            return (T)constructor.Invoke(values);
        }
        catch (TargetInvocationException e) when (e.InnerException is not null)
        {
            throw new CompositionException($"new {className}(...) threw {e.InnerException.GetType().Name}: {e.InnerException.Message}", e.InnerException);
        }
    }

    /// <summary>Null when the row is fulfilled, otherwise what is wrong with it.</summary>
    public static string? Check(ConventionRow row)
    {
        Type type;
        try
        {
            type = FindType(row.Assembly, row.ClassName);
        }
        catch (CompositionException e)
        {
            return e.Message;
        }
        if (!row.Contract.IsAssignableFrom(type)) return $"{type.FullName} does not implement {row.Contract.Name}.";
        return FindConstructor(type, row.Parameters, exact: true) is null
            ? $"{type.FullName} should have the public constructor ({string.Join(", ", row.Parameters.Select(p => p.Name))}); it has: {Describe(type)}."
            : null;
    }

    private static Type FindType(string assemblyName, string className)
    {
        Assembly assembly;
        try
        {
            assembly = Assembly.Load(new AssemblyName(assemblyName));
        }
        catch (Exception e) when (e is FileNotFoundException or FileLoadException or BadImageFormatException)
        {
            throw new CompositionException($"Module {assemblyName} could not be loaded: {e.Message}", e);
        }
        var types = assembly.GetExportedTypes().Where(t => t.Name == className && t is { IsClass: true, IsAbstract: false }).ToList();
        return types.Count switch
        {
            1 => types[0],
            0 => throw new CompositionException(
                $"{assemblyName} has no public class named {className}. Public types: {string.Join(", ", assembly.GetExportedTypes().Select(t => t.FullName).DefaultIfEmpty("(none)"))}."),
            _ => throw new CompositionException($"{assemblyName} has several public classes named {className}: {string.Join(", ", types.Select(t => t.FullName))}."),
        };
    }

    /// <summary>
    /// The public constructor "new X(arguments)" would bind to. Further parameters are fine as long as they are
    /// optional. With <paramref name="exact"/> the declared parameter types must be the agreed ones, not merely compatible.
    /// </summary>
    private static ConstructorInfo? FindConstructor(Type type, Type[] argumentTypes, bool exact) =>
        type.GetConstructors()
            .Where(c =>
            {
                var parameters = c.GetParameters();
                if (parameters.Length < argumentTypes.Length) return false;
                for (var i = 0; i < parameters.Length; i++)
                {
                    if (i >= argumentTypes.Length)
                    {
                        if (!parameters[i].HasDefaultValue) return false;
                    }
                    else if (exact ? parameters[i].ParameterType != argumentTypes[i] : !parameters[i].ParameterType.IsAssignableFrom(argumentTypes[i]))
                    {
                        return false;
                    }
                }
                return true;
            })
            .OrderBy(c => c.GetParameters().Length)
            .FirstOrDefault();

    private static string Describe(Type type)
    {
        var constructors = type.GetConstructors();
        return constructors.Length == 0
            ? "no public constructor"
            : string.Join(" | ", constructors.Select(c => $"({string.Join(", ", c.GetParameters().Select(p => p.ParameterType.Name + " " + p.Name))})"));
    }
}

/// <summary>The sandbox's folders as the app's folders, for scenarios that share one process.</summary>
internal sealed class SandboxPaths(GameSandbox sandbox, string? program = null, string? onlyInside = null) : IAppPaths
{
    public string? OnlyInside => onlyInside;
    public string? ProgramFolder => program;
    public string LegacyLibraryRoot(string? gameRoot) => sandbox.LibraryRoot;
    public string DataRoot => sandbox.DataRoot;
    public string GameLocalAppData => sandbox.LocalAppData;
    public string DefaultLibraryRoot(string? gameRoot) => program is null ? sandbox.LibraryRoot : Path.Combine(program, "Library");
}

/// <summary>
/// The real locator behind two safety catches: an installation outside the sandbox is treated as "not found" (so a
/// run on a PC with the real game can never touch it), and <see cref="Launch"/> is only counted (tests must not start Steam).
/// </summary>
internal sealed class GuardedGameLocator(IGameLocator real, GameSandbox sandbox) : IGameLocator
{
    private int _launches;
    private int _verifications;

    public IGameLocator Real => real;
    public int Launches => _launches;
    public int Verifications => _verifications;

    /// <summary>Game folders Steam knows, first existing one wins; empty asks the real locator, which finds nothing on a test machine.</summary>
    public IReadOnlyList<string> SteamKnows { get; set; } = [];

    /// <summary>Set to pretend the game is (not) running; null asks the real locator.</summary>
    public bool? GameRunning { get; set; }

    public GameInstall? Detect() => InsideSandbox(SteamKnows.Count > 0 ? SteamKnows.Select(real.FromFolder).FirstOrDefault(g => g is not null) : real.Detect());
    public GameInstall? FromFolder(string folder) => InsideSandbox(real.FromFolder(folder));
    public bool IsGameRunning() => GameRunning ?? real.IsGameRunning();
    public void Launch() => Interlocked.Increment(ref _launches);
    public void VerifyFiles() => Interlocked.Increment(ref _verifications);
    public IReadOnlySet<string>? OriginalFiles(GameInstall game) => real.OriginalFiles(game);
    public bool IsKnownToSteam(GameInstall game) => real.IsKnownToSteam(game);
    public string TempFolder { get; } = Directory.CreateDirectory(Path.Combine(sandbox.Root, "Temp")).FullName;

    private GameInstall? InsideSandbox(GameInstall? install) =>
        install is not null && sandbox.Contains(TestRun.Canonical(install.RootPath)) && sandbox.Contains(TestRun.Canonical(install.LocalAppDataPath)) ? install : null;
}
