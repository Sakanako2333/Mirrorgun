using RonMods.Contracts;

namespace RonMods.Deployment.Tests;

/// <summary>A sandbox with ronbank in the library and a sound mod that needs it. What the player wrote begins with "PLAYER".</summary>
internal sealed class RonbankBox : IDisposable
{
    public ScriptBox Scripts { get; } = new();
    public Sandbox Box => Scripts.Box;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public RonbankBox() => Sandbox.Outside(Box.G(GameFolders.Binaries + "/ReadyOrNot-Win64-Shipping.exe"), "the game");

    public string Dll => Box.G(RonbankPaths.Dll);
    public string Ini => Box.G(RonbankPaths.Settings);
    public string Log => Box.G(RonbankPaths.Log);
    public string Store => Scripts.Stored("ronbank-loader");
    public string StoredIni => Path.Combine(Store, "ronbank.ini");
    public string StoredLog => Path.Combine(Store, "_日志", "ronbank.log");

    /// <summary>Same content on every call, without touching the library files again.</summary>
    public DesiredFile[] Loader(string version = "1", bool settings = true)
    {
        DesiredFile File(string target, string content)
        {
            var source = Path.Combine(Box.Library, "ronbank", version, Path.GetFileName(target));
            if (!System.IO.File.Exists(source)) Sandbox.Outside(source, content);
            return new DesiredFile(IModStore.BankLoaderId, "ronbank", source, InstallTarget.Create(TargetRoot.Game, target), FileKind.BankLoader, new FileInfo(source).Length);
        }
        var dll = File(RonbankPaths.Dll, DllText(version));
        return settings ? [dll, File(RonbankPaths.Settings, $"[ronbank] {version}")] : [dll];
    }

    public static string DllText(string version = "1") => $"MOD {RonbankPaths.ContentMark} {version}";

    public DesiredFile Sound(string mod = "Gun") => Fixed(mod, "gun.bank", FileKind.FmodBank, $"{RonbankPaths.ModBanks}/{mod}.bank");

    public DesiredFile Pak() => Fixed("P", "x.pak", FileKind.Pak, $"{GameFolders.ManagedPaks}/0001-P/x.pak");

    private DesiredFile Fixed(string mod, string file, FileKind kind, string target) => Box.Want(mod, file, kind, target);

    public Task<DeploymentResult> Apply(params DesiredFile[] files) => Box.Engine().ApplyAsync(files, null, Ct);
    public Task<DeploymentResult> Restore() => Box.Engine().RestoreAllAsync(null, Ct);
    public Task<DeploymentResult> Remove() => Box.Engine().RemoveModAsync(IModStore.BankLoaderId, null, Ct);

    /// <summary>Takes ronbank out in one of the three possible ways. The sound mod stays, except after a restore.</summary>
    public Task<DeploymentResult> Leave(string how) => how switch { "apply" => Apply(Sound()), "remove" => Remove(), _ => Restore() };

    public void Dispose() => Scripts.Dispose();
}
