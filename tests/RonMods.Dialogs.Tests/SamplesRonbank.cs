using RonMods.Contracts;
using RonMods.Dialogs.Import;

namespace RonMods.Dialogs.Tests;

/// <summary>ronbank itself, and mods that need it.</summary>
internal static class SamplesRonbank
{
    private static PlannedFile File(string name, long size) => new($"Core/{GameFolders.Binaries}/{name}", size, FileKind.BankLoader, InstallTarget.Create(TargetRoot.Game, $"{GameFolders.Binaries}/{name}"));

    private static BundledBankLoader Loader() => new([File("dsound.dll", 313_344), File("ronbank.ini", 1_100)]);

    /// <summary>In the plain file list its files have no target.</summary>
    private static IEnumerable<PlannedFile> Untargeted() => Loader().Files.Select(f => f with { Target = null });

    public static PackageAnalysis LoaderOnly(string version = "0.1.0") =>
        Samples.Analysis("ronbank", version, $"ronbank-loader-{version}.zip", [.. Untargeted(), Samples.Other("fomod/info.xml", FileKind.Document)]) with { BankLoader = Loader(), IsBankLoaderOnly = true };

    /// <summary>A gun that brings its own ronbank.</summary>
    public static PackageAnalysis Gun() => Samples.Analysis("M110", "1.1", "M110-9443-1-1-1797480690.zip",
        [Samples.Pak("pakchunk99-Mods_M110_P.pak", 118), new PlannedFile("ModBanks/M110.bank", 12_000_000, FileKind.FmodBank, InstallTarget.Create(TargetRoot.Game, RonbankPaths.ModBanks + "/M110.bank")), .. Untargeted()]) with { BankLoader = Loader() };

    public static PackageAnalysis Converter() => Samples.Analysis("ronbank", "0.1.0", "ronbank-0.1.0.zip", [Samples.Other("ronbank.exe", FileKind.Executable)],
        issues: [Samples.Issue(IssueSeverity.Blocking, IssueCode.NothingInstallable, "里面的 ronbank.exe 是给 mod 作者用的转换工具，这里用不着。")]);

    public static ModPackage Installed(string? version = "0.1.0") => Samples.Mod("ronbank", version) with { Id = IModStore.BankLoaderId };

    public static ImportViewModel Import(bool known, string? current = null, string version = "0.1.0") =>
        new(LoaderOnly(version), ronbank: new RonbankCheck(known ? version : null), currentBankLoader: current is null ? null : Installed(current));

    public static DeploymentPreview Preview() => new(
    [
        new(DeployAction.Add, InstallTarget.Create(TargetRoot.Game, RonbankPaths.Dll), "ronbank", 313_344, false) { ModId = IModStore.BankLoaderId },
        new(DeployAction.Add, InstallTarget.Create(TargetRoot.Game, RonbankPaths.Settings), "ronbank", 1_100, false) { ModId = IModStore.BankLoaderId },
        new(DeployAction.Add, InstallTarget.Create(TargetRoot.Game, RonbankPaths.ModBanks + "/M110.bank"), "M110", 12_000_000, false),
    ], []) { PlayerFiles = [new(PlayerFileAction.PutBack, "ronbank-loader", "ronbank.ini")] };

    public static FakeManager Manager(RonbankStatus status, bool stored = false)
    {
        var manager = new FakeManager();
        manager.State = manager.State! with
        {
            Ronbank = status,
            StoredPlayerFiles = stored ? [new("ronbank-loader", @"C:\Users\Player\AppData\Local\Mirrorgun\deploy\player-files\ronbank-loader", ["ronbank.ini"], 1_100)] : [],
        };
        return manager;
    }
}
