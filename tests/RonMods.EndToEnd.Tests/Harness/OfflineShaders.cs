namespace RonMods.EndToEnd.Tests;

/// <summary>Takes installers apart like the real one. Shader packages have the right names and sizes, but come from nowhere.</summary>
internal sealed class OfflineShaders(IReShadeSetup real) : IReShadeSetup
{
    public string? Unpack(string setup, string folder) => real.Unpack(setup, folder);

    public Task<string> FetchAsync(string folder, IProgress<OperationProgress>? progress, CancellationToken ct) => throw new ManagerException("No scenario goes online.");
    /// <summary>None of them: the manager compares them with the real ones.</summary>
    public Task<string> FetchStandardAsync(string folder, IProgress<OperationProgress>? progress, CancellationToken ct) => Task.FromResult(Directory.CreateDirectory(Path.Combine(folder, "standard")).FullName);

    public Task<string> FetchPackageAsync(ReShadePackage package, string folder, IProgress<OperationProgress>? progress, CancellationToken ct)
    {
        var result = Path.Combine(folder, package.Id);
        foreach (var file in package.Files)
            FileTools.Write(Path.Combine(result, file.Path.Replace('/', Path.DirectorySeparatorChar)), System.Text.Encoding.ASCII.GetBytes((package.Id + "/" + file.Path + " ").PadRight((int)file.Size, '.')[..(int)file.Size]));
        return Task.FromResult(result);
    }
}
