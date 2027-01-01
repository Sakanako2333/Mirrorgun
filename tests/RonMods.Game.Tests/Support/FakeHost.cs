using RonMods.Contracts;

namespace RonMods.Game.Tests;

/// <summary>A machine made up by the test: its own variables, registry, process list and mount points.</summary>
internal sealed class FakeHost : HostSystem
{
    private readonly Dictionary<string, string> _registry = new(StringComparer.OrdinalIgnoreCase);

    public bool Windows { get; set; }

    public Dictionary<string, string> Variables { get; } = new(StringComparer.OrdinalIgnoreCase);

    public List<string> Processes { get; } = [];

    public List<string> Mounts { get; } = ["/"];

    /// <summary>URLs that would have been opened.</summary>
    public List<string> Started { get; } = [];

    public Exception? StartFailure { get; set; }

    public string LocalData { get; set; } = string.Empty;

    public string Profile { get; set; } = string.Empty;

    public IReadOnlyList<string> AppData { get; set; } = [];

    public int CodePage { get; set; } = 1252;

    public int RegistryReads { get; private set; }

    /// <summary>The test folders are in the real one.</summary>
    public string Temporary { get; set; } = Path.Combine(Path.GetTempPath(), "not used by any test");

    public override string TempFolder => Temporary;

    public override bool IsWindows => Windows;

    public override string LocalApplicationData => LocalData;

    public override IReadOnlyList<string> ApplicationData => AppData;

    public override string UserProfile => Profile;

    public override int AnsiCodePage => CodePage;

    public void SetRegistry(RegistryRoot root, string subKey, string valueName, string value) =>
        _registry[$"{root}|{subKey}|{valueName}"] = value;

    public override string? GetEnvironmentVariable(string name) => Variables.GetValueOrDefault(name);

    public override string? ReadRegistryString(RegistryRoot root, string subKey, string valueName)
    {
        RegistryReads++;
        return _registry.GetValueOrDefault($"{root}|{subKey}|{valueName}");
    }

    public override IReadOnlyList<string> MountPoints() => Mounts;

    public override IReadOnlyList<string> RunningProcessNames() => Processes;

    protected override void StartWithShell(string url)
    {
        if (StartFailure is not null) throw StartFailure;
        Started.Add(url);
    }
}

internal sealed record FakePaths(string DataRoot, string GameLocalAppData, string? OnlyInside = null) : IAppPaths
{
    public string DefaultLibraryRoot(string? gameRoot) => Path.Combine(DataRoot, "Library");
}
