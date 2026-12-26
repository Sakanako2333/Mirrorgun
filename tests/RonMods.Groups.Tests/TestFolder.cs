using RonMods.Contracts;

namespace RonMods.Groups.Tests;

public sealed class TestFolder : IAppPaths, IDisposable
{
    public string Root { get; } = Directory.CreateTempSubdirectory("ronmods-groups-").FullName;
    public string DataRoot => Path.Combine(Root, "data");
    public string GameLocalAppData => Path.Combine(Root, "local");
    public string DefaultLibraryRoot(string? gameRoot) => Path.Combine(Root, "library");
    public string At(string name) => Path.Combine(Root, name);
    public void Dispose() => Directory.Delete(Root, recursive: true);
}
