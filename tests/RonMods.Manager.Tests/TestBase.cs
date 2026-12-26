using RonMods.Contracts;

namespace RonMods.Manager.Tests;

public abstract class TestBase : IDisposable
{
    protected World W { get; private set; } = new();
    protected static CancellationToken Ct => TestContext.Current.CancellationToken;
    protected ModManager M => W.Manager;

    protected void WithoutGame()
    {
        W.Dispose();
        W = new World(withGame: false);
    }

    protected Task<ManagerState> Start() => M.StartAsync(Ct);
    protected Task Apply() => M.ApplyAsync(null, Ct);

    protected static InstallTarget Target(string relative) => InstallTarget.Create(TargetRoot.Game, relative);
    protected static string PakTarget(int number, ModPackage mod, string file) => $"{GameFolders.ManagedPaks}/{number:0000}-{mod.FolderName}/{file}";

    public void Dispose()
    {
        W.Dispose();
        GC.SuppressFinalize(this);
    }
}
